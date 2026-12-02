using System.Collections.Concurrent;
using System.Net;
using System.Net.Sockets;
using System.Text.Json;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Headless;
using Avalonia.Interactivity;
using Avalonia.Threading;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Http;
using Microsoft.Extensions.Logging;
using NPEduConsole.App;

internal static partial class Program
{
    private static int CheckBrowserLoginRecovery(bool discovery)
    {
        AppBuilder.Configure<ConsoleApplication>().UseHeadless(new AvaloniaHeadlessPlatformOptions()).SetupWithoutStarting();
        using var done = new CancellationTokenSource(TimeSpan.FromSeconds(32));
        int code = 1;
        Dispatcher.UIThread.Post(async () =>
        {
            try
            {
                await ExerciseBrowserLoginRecoveryAsync(discovery, done.Token);
                code = 0;
            }
            catch (Exception error) { Console.Error.WriteLine(error); }
            finally { await done.CancelAsync(); }
        });
        Dispatcher.UIThread.MainLoop(done.Token);
        return code;
    }

    private static async Task ExerciseBrowserLoginRecoveryAsync(bool discovery, CancellationToken ct)
    {
        var reservation = new TcpListener(IPAddress.Loopback, 0);
        reservation.Start();
        var origin = $"http://127.0.0.1:{((IPEndPoint)reservation.LocalEndpoint).Port}/";
        reservation.Stop();
        var builder = WebApplication.CreateSlimBuilder();
        builder.Logging.ClearProviders();
        builder.WebHost.UseUrls(origin);
        await using var kv = builder.Build();
        const string path = "/accounts/oauth/desktop";
        var polls = new ConcurrentQueue<(string Id, string? Verifier)>();
        var cancelRequests = new ConcurrentQueue<string>();
        var releases = new ConcurrentQueue<string>();
        var allowLateClaim = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        const string fixtureToken = "fixture.account.token";
        int providers = 0, discoveryMode = 0, begins = 0, acknowledgements = 0, browserLaunches = 0;
        static IResult Envelope(object data) => Results.Json(new { success = true, data });
        kv.MapGet(path + "/providers", () =>
        {
            Interlocked.Increment(ref providers);
            return Volatile.Read(ref discoveryMode) switch
            {
                1 => Envelope(Array.Empty<object>()),
                2 => Results.NotFound(),
                _ => Envelope(new[] { new { id = "fixture", name = "隔离浏览器账号" } })
            };
        });
        kv.MapPost(path + "/begin", () =>
        {
            int number = Interlocked.Increment(ref begins);
            return Envelope(new { requestId = new string((char)('a' + number - 1), 43), expiresInSeconds = number is 3 or 6 ? 1 : 30 });
        });
        kv.MapPost(path + "/{id}/claim", async (string id, HttpContext context) =>
        {
            using var data = await JsonDocument.ParseAsync(context.Request.Body, cancellationToken: context.RequestAborted);
            polls.Enqueue((id, data.RootElement.GetProperty("verifier").GetString()));
            int attempt = polls.Count(row => row.Id == id);
            if (id[0] == 'a' && attempt is 1 or 3 || id[0] == 'f') return Envelope(new { state = "PENDING" });
            if (id[0] == 'a' && attempt == 2 || id[0] == 'c') return Results.StatusCode(503);
            if (id[0] == 'b') return Results.Json(new { code = "OAUTH_DESKTOP_DECLINED" }, statusCode: 409);
            if (id[0] == 'd')
            {
                await allowLateClaim.Task.WaitAsync(context.RequestAborted);
                return Envelope(new { state = "COMPLETE", access_token = fixtureToken });
            }
            if (id[0] == 'e') return Envelope(new { state = "Unexpected" });
            return Envelope(new { state = "COMPLETE", access_token = fixtureToken });
        });
        kv.MapPost(path + "/{id}/acknowledge", () =>
        {
            Interlocked.Increment(ref acknowledgements);
            return Envelope(new { confirmed = true });
        });
        kv.MapPost(path + "/{id}/cancel", (string id) => { cancelRequests.Enqueue(id); return Results.NoContent(); });
        kv.MapPost("/accounts/logout", (HttpContext context) =>
        {
            releases.Enqueue(context.Request.Headers.Authorization.ToString());
            return Results.NoContent();
        });
        kv.MapGet("/api/v2/me/schools", () => Envelope(new[] { new { role = "OWNER", school = new
        {
            id = "oauth-school", name = "隔离学校", terms = Array.Empty<object>()
        }}}));
        kv.MapGet("/accounts/profile", () => Envelope(new { name = "隔离管理账号", email = (string?)null }));

        var window = new MainWindow { Width = 840, Height = discovery ? 480 : 600 };
        window.DesktopBrowserLauncher = _ => { browserLaunches++; return true; };
        window.Show();
        var server = Find<TextBox>(window, "ServerAddress");
        var browser = Find<DesktopOAuthLoginView>(window, "BrowserLogin");
        var retry = Find<Button>(browser, "DesktopOAuthRefresh");
        var login = Find<Button>(browser, "DesktopOAuthLogin");
        var cancel = Find<Button>(browser, "DesktopOAuthCancel");
        var reopen = Find<Button>(browser, "DesktopOAuthReopen");
        var pending = Find<TextBlock>(browser, "DesktopOAuthPendingText");
        var notice = Find<TextBlock>(browser, "DesktopOAuthNotice");
        var feedback = Find<TextBlock>(window, "LoginMessage");
        try
        {
            if (discovery)
            {
                server.Text = origin;
                await Until(() => notice.Text?.Contains("无法读取") == true, "a refused socket finishes discovery");
                Check(browser.IsEffectivelyVisible && retry.IsEffectivelyVisible && retry.IsEffectivelyEnabled &&
                    !login.IsEffectivelyVisible && providers == 0, "refused socket must leave a reachable same-address retry");
                var loginViewport = Find<ScrollViewer>(window, "LoginView");
                await Until(() => retry.Bounds.Height > 0 && retry.TranslatePoint(new Point(0, retry.Bounds.Height), loginViewport)
                    is { } bottom && bottom.Y <= loginViewport.Bounds.Height, "the complete retry button fits at 840×480 without scrolling");
                await kv.StartAsync(ct);
                Click(retry);
                await Until(() => login.IsEffectivelyVisible, "same address discovers its provider after recovery");
                Check(server.Text == origin && providers == 1 && !retry.IsEffectivelyVisible, "recovery must not require changing the address");

                foreach (int mode in new[] { 1, 2 })
                {
                    Volatile.Write(ref discoveryMode, mode);
                    server.Text = origin + " ";
                    await Until(() => providers == mode + 1 && !login.IsEffectivelyVisible &&
                        !retry.IsEffectivelyVisible && notice.Text?.Contains("正在") != true, "the server has no browser provider");
                    Check(!retry.IsEffectivelyVisible, "an explicitly unavailable provider is not a connectivity outage");
                    server.Text = "not a server URL";
                    await Until(() => !browser.IsEffectivelyVisible, "an invalid address cannot launch browser discovery");
                }
                Console.WriteLine("PASS discovery recovers from a refused socket on the same address; explicit unsupported and malformed targets stay distinct.");
                return;
            }

            await kv.StartAsync(ct);
            server.Text = origin;
            await Until(() => login.IsEffectivelyVisible && login.IsEffectivelyEnabled, "fixture provider becomes available");
            Click(login);
            await Until(() => polls.Count >= 2, "original browser confirmation enters a transient failure");
            await Until(() => Find<Control>(browser, "DesktopOAuthPending").IsEffectivelyVisible &&
                cancel.IsEffectivelyVisible && reopen.IsEffectivelyVisible && pending.Text?.Contains("aaaaaaaa") == true &&
                browser.FindControl<TextBlock>("DesktopOAuthConnectionNotice")?.IsEffectivelyVisible == true,
                "temporary 503 must keep the original code, cancel and reopen controls reachable");
            Check(acknowledgements == 0 && browserLaunches == 1 && cancelRequests.IsEmpty, "read failure must not restart or cancel the flow");
            await Until(() => polls.Count >= 3 && !Find<TextBlock>(browser, "DesktopOAuthConnectionNotice").IsEffectivelyVisible &&
                pending.Text?.Contains("aaaaaaaa") == true && cancel.IsEffectivelyVisible, "connection returns to ordinary confirmation with the same code");
            await Until(() => !Find<Control>(window, "LoginView").IsEffectivelyVisible ||
                Find<Control>(window, "LoginFeedback").IsEffectivelyVisible, "isolated browser sign-in resumes");
            Check(!Find<Control>(window, "LoginView").IsEffectivelyVisible,
                $"browser sign-in failed after {polls.Count} polls and {acknowledgements} acknowledgements: {feedback.Text}");
            Check(polls.Count == 4 && polls.Select(row => row.Id).Distinct().Count() == 1 &&
                polls.Select(row => row.Verifier).Distinct().Count() == 1 && begins == 1 && acknowledgements == 1,
                "only the original browser request may finish and be acknowledged once");
            Console.WriteLine("PASS real app waits through a transient 503 with its original confirmation code, then signs in.");

            var terminalWindow = new MainWindow { Width = 840, Height = 600, DesktopBrowserLauncher = _ => true };
            terminalWindow.Show();
            try
            {
                Find<TextBox>(terminalWindow, "ServerAddress").Text = origin;
                var terminalBrowser = Find<DesktopOAuthLoginView>(terminalWindow, "BrowserLogin");
                var terminalLogin = Find<Button>(terminalBrowser, "DesktopOAuthLogin");
                var terminalCancel = Find<Button>(terminalBrowser, "DesktopOAuthCancel");
                var terminalFeedback = Find<TextBlock>(terminalWindow, "LoginMessage");
                await Until(() => terminalLogin.IsEffectivelyVisible && terminalLogin.IsEffectivelyEnabled, "terminal fixture provider");
                Click(terminalLogin);
                await Until(() => terminalFeedback.Text?.Contains("认证未完成") == true && terminalLogin.IsEffectivelyVisible &&
                    cancelRequests.Any(id => id[0] == 'b'), "explicit refusal terminates the original flow");
                Click(terminalLogin);
                await Until(() => terminalFeedback.Text?.Contains("过期") == true && terminalLogin.IsEffectivelyVisible &&
                    cancelRequests.Any(id => id[0] == 'c'), "the original expires during an outage");
                Check(polls.Count(row => row.Id[0] == 'b') == 1, "a declined request must not be polled again");
                int outagePolls = polls.Count(row => row.Id[0] == 'c');
                Check(outagePolls == 1, $"an expiring request in an outage must be polled once, got {outagePolls}");
                Click(terminalLogin);
                await Until(() => polls.Any(row => row.Id[0] == 'd') && terminalCancel.IsEffectivelyVisible, "hold a claim in flight");
                Click(terminalCancel);
                await Until(() => cancelRequests.Any(id => id[0] == 'd'), "local cancel aborts the exact original");
                allowLateClaim.TrySetResult();
                await Until(() => releases.Contains("Bearer " + fixtureToken), "late token is abandoned after cancellation");
                Check(acknowledgements == 1 && Find<Control>(terminalWindow, "LoginView").IsEffectivelyVisible,
                    "late authorization cannot sign in or acknowledge after cancellation");
                Click(terminalLogin);
                await Until(() => terminalFeedback.Text?.Contains("不兼容") == true && terminalLogin.IsEffectivelyVisible &&
                    cancelRequests.Any(id => id[0] == 'e'), "malformed success is terminal");
                Check(polls.Count(row => row.Id[0] == 'e') == 1, "a malformed response is not a transport failure");
                Click(terminalLogin);
                await Until(() => terminalFeedback.Text?.Contains("过期") == true && terminalLogin.IsEffectivelyVisible &&
                    cancelRequests.Any(id => id[0] == 'f'), "the original expires while waiting for browser confirmation");
                int pendingPolls = polls.Count(row => row.Id[0] == 'f');
                Check(pendingPolls == 1, $"an expiring pending request must be polled once, got {pendingPolls}");
                Console.WriteLine("PASS explicit refusal, expiry during an outage or pending confirmation, malformed response and late completion after cancellation all stay terminal.");
            }
            finally { terminalWindow.Close(); }
        }
        finally
        {
            allowLateClaim.TrySetResult();
            window.Close();
        }

        static void Click(Button button) => button.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
        async Task Until(Func<bool> ready, string condition)
        {
            for (int tick = 0; tick < 280; tick++)
            {
                if (ready()) return;
                await Task.Delay(25, ct);
            }
            throw new InvalidOperationException(condition);
        }
    }
}
