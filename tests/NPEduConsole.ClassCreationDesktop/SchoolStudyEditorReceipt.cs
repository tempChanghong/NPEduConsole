using System.Collections.Concurrent;
using System.Reflection;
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
    private sealed record StudyEditorReceiptAccess(string Origin, string SchoolId, string SchoolCode, string Password);

    private static int CheckSchoolStudyEditorReceipt(string? fixturePath = null)
    {
        AppBuilder.Configure<ConsoleApplication>().UseHeadless(new AvaloniaHeadlessPlatformOptions()).SetupWithoutStarting();
        using var stop = new CancellationTokenSource(TimeSpan.FromSeconds(24));
        int exit = 1;
        Dispatcher.UIThread.Post(async () =>
        {
            try
            {
                var access = fixturePath is null ? null : JsonSerializer.Deserialize<StudyEditorReceiptAccess>(
                    await File.ReadAllTextAsync(fixturePath, stop.Token), JsonSerializerOptions.Web)
                    ?? throw new InvalidDataException("Expected an isolated KV fixture.");
                await VerifySchoolStudyEditorReceiptAsync(access, stop.Token);
                exit = 0;
            }
            catch (Exception error) { Console.Error.WriteLine(error); }
            finally { await stop.CancelAsync(); }
        });
        Dispatcher.UIThread.MainLoop(stop.Token);
        return exit;
    }

    private static async Task VerifySchoolStudyEditorReceiptAsync(StudyEditorReceiptAccess? access, CancellationToken token)
    {
        string schoolId = access?.SchoolId ?? "study-editor-fixture";
        const string termId = "active-term", gradeId = "grade";
        string path = "/api/v2/npep/schools/" + schoolId + "/study-settings";
        var origin = access is null ? null : new Uri(access.Origin);
        if (origin is not null) Check(IsLoopback(origin.AbsoluteUri), "study receipt tests require a loopback KV");
        using var transport = new HttpClient(new HttpClientHandler {AllowAutoRedirect = false, UseCookies = false, UseProxy = false});
        var school = new School(schoolId, "隔离学校");
        var catalog = new SchoolStudyCatalog(termId, [new(termId, "隔离学期")], [new(gradeId, "年级")],
            [new("first-class", "一班", gradeId), new("second-class", "二班", gradeId)], []);
        string proof = new('a', 64);
        var writes = new ConcurrentDictionary<Guid, SchoolStudyReview>();
        var lookups = new ConcurrentQueue<Guid>();
        int readReceipts = 0, previewCount = 0, postCount = 0;
        var builder = WebApplication.CreateSlimBuilder();
        builder.Logging.ClearProviders();
        builder.WebHost.UseUrls("http://127.0.0.1:0");
        await using var server = builder.Build();
        server.MapPost("/accounts/local/login", async (HttpContext context) => origin is not null ? await ForwardAsync(context) :
            Results.Json(new {success = true, data = new {access_token = "fixture.account.token"}}));
        server.MapGet("/api/v2/me/schools", async (HttpContext context) => origin is not null ? await ForwardAsync(context) :
            Results.Json(new {success = true, data = new[] {new {role = "OWNER", school = new {id = schoolId, name = school.Name, terms = Array.Empty<object>()}}}}));
        server.MapGet(path, async (HttpContext context) => origin is not null ? await ForwardAsync(context) : Reply(context, catalog));
        server.MapGet(path + "/calendar", async (HttpContext context) =>
        {
            if (origin is not null) return await ForwardAsync(context);
            var first = DateOnly.Parse(context.Request.Query["from"].ToString(), System.Globalization.CultureInfo.InvariantCulture);
            int days = int.Parse(context.Request.Query["days"].ToString(), System.Globalization.CultureInfo.InvariantCulture);
            var dates = Enumerable.Range(0, days).Select(i => new SchoolStudyDay(first.AddDays(i),
                new(1, null, []), new(1, null, []))).ToArray();
            return Reply(context, new SchoolStudyCalendar(termId, gradeId, first, days,
                catalog.Classes.Select(row => new SchoolStudyCalendarRoom(row.Id, row.Name, "None", "Inherit", 0, false, dates)).ToArray()));
        });
        server.MapPost(path + "/preview", async (HttpContext context) =>
        {
            Interlocked.Increment(ref previewCount);
            return origin is not null ? await ForwardAsync(context) :
                Reply(context, await ReadReviewAsync(context, false));
        });
        server.MapPost(path, async (HttpContext context) =>
        {
            var requestId = Guid.Parse(context.Request.Headers["X-Request-Id"].ToString());
            SchoolStudyReview receipt;
            if (origin is not null)
            {
                var response = await UpstreamAsync(context);
                if (response.Status != 200) return Results.Content(response.Body, "application/json", statusCode: response.Status);
                using var envelope = JsonDocument.Parse(response.Body);
                receipt = envelope.RootElement.GetProperty("data").Deserialize<SchoolStudyReview>(JsonSerializerOptions.Web)!;
            }
            else receipt = await ReadReviewAsync(context, true);
            Interlocked.Increment(ref postCount);
            Check(writes.TryAdd(requestId, receipt), "the original school write was repeated");
            return Results.StatusCode(503);
        });
        server.MapGet(path + "/requests/{id:guid}", async (HttpContext context, Guid id) =>
        {
            lookups.Enqueue(id);
            Check(writes.TryGetValue(id, out var receipt), "lookup used a different request number");
            if (Volatile.Read(ref readReceipts) != 1) return Results.StatusCode(503);
            return origin is not null ? await ForwardAsync(context) : Reply(context, receipt!);
        });
        await server.StartAsync(token);
        using var client = new ConsoleClient(server.Urls.Single());
        var schools = await client.LoginAsync(access?.SchoolCode ?? "TEST", access is null ? "owner" : "admin", access?.Password ?? "isolated", token);
        school = schools.Single(row => row.Id == schoolId);
        var currentCatalog = await client.ReadSchoolStudyAsync(schoolId, token);
        var classes = currentCatalog.Classes;
        Check(classes.Length >= 2, "expected two independent test scopes");
        await CheckDirectionAsync(classes[0].Id, monitoring: false);
        await CheckDirectionAsync(classes[1].Id, monitoring: true);

        async Task CheckDirectionAsync(string classId, bool monitoring)
        {
            string kind = monitoring ? "监测策略" : "自习排期";
            var workspace = new SchoolStudyView(client, school, classId);
            var shell = new MainWindow();
            Find<Grid>(shell, "LoginShell").IsVisible = false;
            Find<Grid>(shell, "Workspace").IsVisible = true;
            shell.Show();
            var page = (Task<bool>)typeof(MainWindow).GetMethod("PushAcademicPage", BindingFlags.Instance | BindingFlags.NonPublic)!
                .Invoke(shell, [workspace, (Func<bool>)(() => true), (Action)workspace.End])!;
            SchoolStudyEditView? Child() => typeof(SchoolStudyView).GetField("_child", BindingFlags.Instance | BindingFlags.NonPublic)!
                .GetValue(workspace) as SchoolStudyEditView;
            async Task<SchoolStudyEditView> OpenAsync(bool editMonitoring)
            {
                var entry = Find<Button>(workspace, editMonitoring ? "StudyClassMonitoring" : "StudyEditClassButton");
                await AwaitAsync(() => entry.IsEnabled, "the school workspace did not load the class");
                Click(entry);
                await AwaitAsync(() => Child() is { IsVisible: true }, "the selected school editor did not open");
                return Child()!;
            }
            var original = await OpenAsync(monitoring);
            Find<ComboBox>(original, "StudyPolicyMode").SelectedIndex = 1;
            if (monitoring) Find<TextBox>(original, "MonitorHighSeconds").Text = "6";
            else
            {
                Find<TextBox>(original, "StudyRuleStart").Text = "19:00";
                Find<TextBox>(original, "StudyRuleEnd").Text = "20:00";
                Find<WrapPanel>(original, "StudyRuleDays").Children.OfType<CheckBox>().First().IsChecked = true;
                Click(Find<Button>(original, "StudyApplyRule"));
            }
            Volatile.Write(ref readReceipts, 0);
            int existing = writes.Count, priorReads = lookups.Count, priorPreviews = previewCount;
            Click(Find<Button>(original, "StudyEditPreview"));
            await AwaitAsync(() => previewCount == priorPreviews + 1 && Find<Button>(original, "StudyEditClose").IsEnabled,
                "the preview did not settle");
            Check(Find<Button>(original, "StudyEditSave").IsEnabled, "ready for original save: " + Status(original));
            Click(Find<Button>(original, "StudyEditSave"));
            await AwaitAsync(() => writes.Count == existing + 1 && lookups.Count == priorReads + 1 &&
                Find<Button>(original, "StudyEditClose").IsEnabled, "missing write reply and first lookup settled");
            var id = writes.Single(row => row.Value.TargetId == classId).Key;
            Check(!original.Published && lookups.Last() == id, "the initial missing reply is not a confirmed save");
            original.Close();

            Volatile.Write(ref readReceipts, 1);
            var foreign = await OpenAsync(!monitoring);
            Check(Status(foreign).Contains(kind) && Status(foreign).Contains(id.ToString("D")) &&
                !Find<Button>(foreign, "StudyEditPreview").IsEnabled && !Find<Button>(foreign, "StudyEditSave").IsEnabled,
                "a different editor must name and retain the original business and request instead of processing it as its own");
            Click(Find<Button>(foreign, "StudyReadSave"));
            await AwaitAsync(() => Child() is { IsVisible: true } next && next != foreign, "go to original editor rather than treating the other kind as saved");
            Check(!foreign.Published, "the other editor handled an original receipt");
            var restored = Child()!;
            await AwaitAsync(() => restored.Published, "original editor recovers confirmation");
            string savedKind = monitoring ? "监测策略" : "排期";
            Check(Status(restored).Contains("学校已保存" + savedKind) && Status(restored).Contains(id.ToString("D")) &&
                lookups.Skip(priorReads).SequenceEqual([id, id]) && postCount == existing + 1 && previewCount == priorPreviews + 1,
                "reopen resolved only the original typed receipt and sent no second POST");
            restored.Close();
            var reopenedOther = await OpenAsync(!monitoring);
            Check(!Find<Button>(reopenedOther, "StudyReadSave").IsVisible && !reopenedOther.Published,
                "confirmed original releases the common write gate without labeling the other workflow as saved");
            reopenedOther.Close();
            await AwaitAsync(() => Child() is null, "other editor returned to the calendar");
            typeof(MainWindow).GetMethod("ReturnFromAcademicPage", BindingFlags.Instance | BindingFlags.NonPublic)!
                .Invoke(shell, [workspace]);
            Check(await page.WaitAsync(token), "the calendar closed through the single-window stack");
            shell.Close();
            Console.WriteLine("PASS C03: " + kind + " retains the original ID and can be confirmed only by the matching editor.");
        }

        static string Status(Control window) => Find<TextBlock>(window, "StudyEditStatus").Text ?? "";

        async Task<SchoolStudyReview> ReadReviewAsync(HttpContext context, bool saved)
        {
            using var doc = await JsonDocument.ParseAsync(context.Request.Body, cancellationToken: context.RequestAborted);
            var body = doc.RootElement;
            string target = body.GetProperty("targetId").GetString()!;
            var policy = body.GetProperty("policy").Clone();
            var before = new StudyImpactPolicy("CLASS");
            var impact = new StudyImpactRow(target, "隔离班", 1, true, before, before, proof, false, false, false, [], [], [], []);
            DateOnly? previewDate = saved ? null : body.GetProperty("previewDate").Deserialize<DateOnly>();
            return new(termId, "CLASS", target, body.GetProperty("expectedRevision").GetInt32(), policy,
                1, 1, [impact], proof, previewDate, saved ? 1 : null);
        }

        static IResult Reply(HttpContext context, object data) => Results.Json(new
        {
            requestId = context.Request.Headers["X-Request-Id"].ToString(),
            protocolVersion = "0.10", serverTime = DateTimeOffset.UtcNow, data
        });

        async Task<(int Status, string Body)> UpstreamAsync(HttpContext context)
        {
            var request = context.Request;
            using var message = new HttpRequestMessage(new HttpMethod(request.Method),
                new Uri(origin!, request.Path.ToString().TrimStart('/') + request.QueryString));
            foreach (string name in new[] {"Authorization", "X-NPEP-Version", "X-Request-Id"})
                if (request.Headers.TryGetValue(name, out var value)) message.Headers.TryAddWithoutValidation(name, value.ToString());
            if (HttpMethods.IsPost(request.Method))
            {
                message.Content = new StreamContent(request.Body);
                message.Content.Headers.TryAddWithoutValidation("Content-Type", request.ContentType);
            }
            using var reply = await transport.SendAsync(message, context.RequestAborted);
            return ((int)reply.StatusCode, await reply.Content.ReadAsStringAsync(context.RequestAborted));
        }

        async Task<IResult> ForwardAsync(HttpContext context)
        {
            var reply = await UpstreamAsync(context);
            return Results.Content(reply.Body, "application/json", statusCode: reply.Status);
        }

        async Task AwaitAsync(Func<bool> condition, string action)
        {
            for (int attempt = 0; attempt < 160; attempt++)
            {
                if (condition()) return;
                await Task.Delay(25, token);
            }
            throw new InvalidOperationException(action);
        }
    }
}
