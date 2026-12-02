using System.Collections.Concurrent;
using System.Text.Json;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Headless;
using Avalonia.Threading;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Http;
using Microsoft.Extensions.Logging;
using NPEduConsole.App;
using NPEduConsole.Core;

internal static partial class Program
{
    private enum ReplacementReply { Unavailable, Missing, Accepted, Mismatched, OldGateway }
    private sealed record ReplacementRow(Guid PairingId, string DeviceName, string AppVersion, DateTimeOffset ExpiresAt,
        Guid ExpectedDeviceId, string CurrentDeviceName, long ExpectedBindingRevision, string State);

    private static int CheckScreenReplacementRecovery()
    {
        AppBuilder.Configure<ConsoleApplication>().UseHeadless(new AvaloniaHeadlessPlatformOptions()).SetupWithoutStarting();
        using var deadline = new CancellationTokenSource(TimeSpan.FromSeconds(28));
        int result = 1;
        Dispatcher.UIThread.Post(async () =>
        {
            try
            {
                await ExerciseScreenReplacementRecoveryAsync(deadline.Token);
                result = 0;
            }
            catch (Exception error) { Console.Error.WriteLine(error); }
            finally { await deadline.CancelAsync(); }
        });
        Dispatcher.UIThread.MainLoop(deadline.Token);
        return result;
    }

    private static async Task ExerciseScreenReplacementRecoveryAsync(CancellationToken token)
    {
        const string school = "replacement-school", a = "screen-a", b = "screen-b";
        const string path = "/api/v2/npep/schools/" + school + "/screen-bindings/{binding}/replacements";
        string profile = Path.Combine(Path.GetTempPath(), "npconsole-replacement-recovery-" + Guid.NewGuid().ToString("N"));
        var pairing = new ReplacementRow(Guid.NewGuid(), "隔离新一体机", "1.1.15", DateTimeOffset.UtcNow.AddHours(1),
            Guid.NewGuid(), "隔离旧一体机", 3, "PENDING");
        var next = pairing with { PairingId = Guid.NewGuid() };
        var otherScreen = pairing with { PairingId = Guid.NewGuid(), ExpectedDeviceId = Guid.NewGuid() };
        var replacements = pairing with { ExpectedDeviceId = Guid.NewGuid(), ExpectedBindingRevision = 4 };
        var available = pairing;
        int receiptReply = (int)ReplacementReply.Unavailable, failWrite = 1;
        var requests = new ConcurrentQueue<(string Call, string Screen, Guid Id)>();
        var writes = new ConcurrentQueue<(Guid Id, string Payload)>();
        var builder = WebApplication.CreateSlimBuilder();
        builder.Logging.ClearProviders();
        builder.WebHost.UseUrls("http://127.0.0.1:0");
        await using var service = builder.Build();
        service.MapPost("/accounts/local/login", async (HttpContext context) =>
        {
            using var payload = await JsonDocument.ParseAsync(context.Request.Body, cancellationToken: context.RequestAborted);
            string user = payload.RootElement.GetProperty("username").GetString()!;
            return Results.Json(new { success = true, data = new { access_token = user + ".fixture.token" } });
        });
        service.MapGet("/accounts/profile", (HttpContext context) =>
            Results.Json(new { success = true, data = new { id = context.Request.Headers.Authorization.ToString().Contains("owner-a") ? "account-a" : "account-b" } }));
        service.MapGet("/api/v2/me/schools", () => Results.Json(new
        {
            success = true,
            data = new[] { new { role = "ADMIN", school = new { id = school, name = "隔离学校", terms = Array.Empty<object>() } } }
        }));
        service.MapGet(path, (HttpContext context, string binding) =>
        {
            requests.Enqueue(("list", binding, Guid.Empty));
            return Data(context, new { items = new[] { binding == a ? Volatile.Read(ref available) : otherScreen }, latestHandover = (object?)null });
        });
        service.MapGet(path + "/{applicant:guid}/receipts/{id:guid}", (HttpContext context, string binding, Guid applicant, Guid id) =>
        {
            requests.Enqueue(("receipt", binding, id));
            var say = (ReplacementReply)Volatile.Read(ref receiptReply);
            if (say == ReplacementReply.OldGateway) return Results.NotFound();
            if (say == ReplacementReply.Unavailable) return Results.StatusCode(503);
            var original = applicant == pairing.PairingId ? pairing : next;
            return Data(context, new
            {
                state = say == ReplacementReply.Missing ? "MISSING" : "ACCEPTED",
                schoolId = school,
                bindingId = say == ReplacementReply.Mismatched ? b : binding,
                pairingId = applicant,
                requestId = id,
                expectedDeviceId = original.ExpectedDeviceId,
                expectedBindingRevision = original.ExpectedBindingRevision,
                decision = say == ReplacementReply.Missing ? null : "APPROVED"
            });
        });
        service.MapPost(path + "/{applicant:guid}/approve", async (HttpContext context, string binding, Guid applicant) =>
        {
            using var reader = new StreamReader(context.Request.Body);
            string payload = await reader.ReadToEndAsync(context.RequestAborted);
            using var json = JsonDocument.Parse(payload);
            var id = json.RootElement.GetProperty("requestId").GetGuid();
            Check(context.Request.Headers["X-Request-Id"].ToString() == id.ToString("D"), "body and original header disagree");
            var original = applicant == pairing.PairingId ? pairing : next;
            Check(binding == a && original.PairingId == applicant &&
                json.RootElement.GetProperty("expectedDeviceId").GetGuid() == original.ExpectedDeviceId &&
                json.RootElement.GetProperty("expectedBindingRevision").GetInt64() == original.ExpectedBindingRevision,
                "write escaped the original pairing and binding");
            string file = Directory.GetFiles(Path.Combine(profile, "device-operation-recovery"), "*.json").Single();
            Check((await File.ReadAllTextAsync(file, context.RequestAborted)).Contains(id.ToString("D")),
                "a request hit the network before its original number was stored");
            requests.Enqueue(("write", binding, id));
            writes.Enqueue((id, payload));
            return Volatile.Read(ref failWrite) == 1 ? Results.StatusCode(503) : Data(context, original with { State = "APPROVED" });
        });
        await service.StartAsync(token);

        var views = new List<(ScreenReplacementView View, ConsoleClient Client)>();
        async Task<ScreenReplacementView> OpenAsync(string account, string binding)
        {
            var client = new ConsoleClient(service.Urls.Single());
            var view = new ScreenReplacementView();
            views.Add((view, client));
            await client.LoginAsync("FIXTURE", account, "fixture-only", token);
            await view.OpenAsync(client, school, binding, binding, new DeviceOperationJournal(profile));
            return view;
        }
        static string OriginalNumber(ScreenReplacementView view) => Find<TextBlock>(view, "ReplacementOriginalNumber").Text ?? "";
        static string ReviewFeedback(ScreenReplacementView view) => Find<TextBlock>(view, "ReplacementFeedback").Text ?? "";
        static bool NewReviewAllowed(ScreenReplacementView view) => Find<StackPanel>(view, "ReplacementItems").IsEnabled;
        static bool RetryAllowed(ScreenReplacementView view) => Find<Button>(view, "RetryReplacementButton").IsVisible;
        static async Task RefreshOriginalAsync(ScreenReplacementView view, Func<bool> requestWasRead)
        {
            var refresh = Find<Button>(view, "RefreshReplacementButton");
            Click(refresh);
            await Until(() => requestWasRead() && refresh.IsEnabled, "original replacement lookup did not settle");
        }
        static void Approve(ScreenReplacementView view)
        {
            var card = Find<StackPanel>(view, "ReplacementItems").Children.OfType<Border>().Single();
            var actions = ((StackPanel)card.Child!).Children.OfType<WrapPanel>().Single();
            Click(actions.Children.OfType<Button>().Single(button => Equals(button.Content, "批准")));
            Click(Find<Button>(view, "ConfirmReplacementButton"));
        }
        try
        {
            var first = await OpenAsync("owner-a", a);
            Approve(first);
            await Until(() => writes.Count == 1 && Find<Button>(first, "RefreshReplacementButton").IsEnabled,
                "first lost replacement review did not settle");
            Guid originalId = writes.Single().Id;
            Check(!NewReviewAllowed(first) && !RetryAllowed(first) && OriginalNumber(first).Contains(originalId.ToString("D")),
                "lost review did not preserve the original number and block fresh submission");
            first.Reset();

            Volatile.Write(ref receiptReply, (int)ReplacementReply.OldGateway);
            int beforeOpen = requests.Count;
            var reopened = await OpenAsync("owner-a", a);
            Check(requests.Skip(beforeOpen).SequenceEqual([("receipt", a, originalId), ("list", a, Guid.Empty)]) &&
                OriginalNumber(reopened).Contains(originalId.ToString("D")) && !NewReviewAllowed(reopened) &&
                !RetryAllowed(reopened) && writes.Count == 1,
                "fresh view and login did not inspect the original before the current list, or accepted a generic 404");
            Volatile.Write(ref receiptReply, (int)ReplacementReply.Mismatched);
            int previous = requests.Count;
            await RefreshOriginalAsync(reopened, () => requests.Count >= previous + 2);
            Check(!RetryAllowed(reopened) && !NewReviewAllowed(reopened) && OriginalNumber(reopened).Contains(originalId.ToString("D")),
                "mismatched binding in a 200 response replaced the original receipt");
            reopened.Reset();

            beforeOpen = requests.Count;
            var switchedScreen = await OpenAsync("owner-a", b);
            var switchedAccount = await OpenAsync("owner-b", a);
            Check(OriginalNumber(switchedAccount).Length == 0 && OriginalNumber(switchedScreen).Length == 0 &&
                requests.Skip(beforeOpen).SequenceEqual([("list", b, Guid.Empty), ("list", a, Guid.Empty)]),
                "another screen or authenticated account could see the original request");
            Console.WriteLine("PASS lost original is stored before POST, recovered in a new login/view, and isolated by account and screen.");

            Volatile.Write(ref receiptReply, (int)ReplacementReply.Accepted);
            Volatile.Write(ref available, replacements);
            beforeOpen = requests.Count;
            var verified = await OpenAsync("owner-a", a);
            Check(requests.Skip(beforeOpen).SequenceEqual([("receipt", a, originalId), ("list", a, Guid.Empty)]) &&
                OriginalNumber(verified).Contains(originalId.ToString("D")) && ReviewFeedback(verified).Contains("已记录这次批准") &&
                NewReviewAllowed(verified) && !RetryAllowed(verified) && writes.Count == 1,
                "an authoritative original review did not remain independent from the changed binding and current list");

            Volatile.Write(ref available, next);
            Volatile.Write(ref receiptReply, (int)ReplacementReply.Missing);
            previous = requests.Count;
            await RefreshOriginalAsync(verified, () => requests.Count > previous);
            Approve(verified);
            await Until(() => writes.Count == 2 && RetryAllowed(verified), "same original should be eligible only after fresh MISSING and current applicant");
            Guid secondId = writes.Last().Id;
            Volatile.Write(ref available, next with { ExpectedBindingRevision = next.ExpectedBindingRevision + 1 });
            int readBeforeRetry = requests.Count;
            Click(Find<Button>(verified, "RetryReplacementButton"));
            await Until(() => requests.Count >= readBeforeRetry + 2 && Find<Button>(verified, "RefreshReplacementButton").IsEnabled,
                "explicit retry did not recheck the original before writing");
            Check(writes.Count == 2 && !RetryAllowed(verified) && !NewReviewAllowed(verified) &&
                OriginalNumber(verified).Contains(secondId.ToString("D")), "changed binding allowed a repeat write or dropped the original");
            Volatile.Write(ref available, next);
            previous = requests.Count;
            await RefreshOriginalAsync(verified, () => requests.Count >= previous + 2);
            Volatile.Write(ref failWrite, 0);
            Click(Find<Button>(verified, "RetryReplacementButton"));
            await Until(() => writes.Count == 3 && NewReviewAllowed(verified), "explicit same-ID retry did not complete");
            Check(writes.Skip(1).Distinct().Single().Id == secondId && !RetryAllowed(verified),
                "manual retry changed the original payload or left another retry available");
            Console.WriteLine("PASS exact proof, generic 404, wrong scope, rebind and explicit same-ID retry remain distinct.");
        }
        finally
        {
            foreach (var (view, client) in views) { view.Reset(); client.Dispose(); }
            string journalDirectory = Path.Combine(profile, "device-operation-recovery");
            if (Directory.Exists(journalDirectory))
            {
                foreach (string file in Directory.EnumerateFiles(journalDirectory)) File.Delete(file);
                Directory.Delete(journalDirectory);
            }
            if (Directory.Exists(profile)) Directory.Delete(profile);
        }

        static IResult Data(HttpContext context, object value) => Results.Json(new
        {
            protocolVersion = "0.16",
            requestId = context.Request.Headers["X-Request-Id"].ToString(),
            serverTime = DateTimeOffset.UtcNow,
            success = true,
            data = value
        });
    }

}
