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
    private enum StudyDisplayCatalogReply { Offline, OlderRevision, Current, ChangedTerm, Forbidden }

    private static int CheckStudyDisplayRefreshRecovery()
    {
        AppBuilder.Configure<ConsoleApplication>().UseHeadless(new AvaloniaHeadlessPlatformOptions()).SetupWithoutStarting();
        using var deadline = new CancellationTokenSource(TimeSpan.FromSeconds(20));
        int result = 1;
        Dispatcher.UIThread.Post(async () =>
        {
            try
            {
                await ExerciseStudyDisplayRefreshRecoveryAsync(deadline.Token);
                result = 0;
            }
            catch (Exception error) { Console.Error.WriteLine(error); }
            finally { await deadline.CancelAsync(); }
        });
        Dispatcher.UIThread.MainLoop(deadline.Token);
        return result;
    }

    private static async Task ExerciseStudyDisplayRefreshRecoveryAsync(CancellationToken token)
    {
        const string schoolId = "display-recovery-school", termId = "term", gradeId = "grade", classId = "class", newTermId = "new-term";
        const string path = "/api/v2/npep/schools/" + schoolId + "/study-settings";
        string fingerprint = new('a', 64);
        var date = new DateOnly(2026, 12, 2);
        var school = new School(schoolId, "隔离学校");
        var catalog = new SchoolStudyCatalog(termId, [new(termId, "隔离学期")], [new(gradeId, "隔离年级")],
            [new(classId, "隔离班", gradeId)], []);
        var initialPolicy = new SchoolStudyPolicy("CLASS", classId, 1,
            ConsoleClient.BuildSchoolStudyEdit(schoolId, catalog, "CLASS", classId, "Override", null, null).Policy);
        catalog = catalog with { Settings = [initialPolicy] };
        var currentPolicy = initialPolicy;
        var reviews = new ConcurrentDictionary<Guid, SchoolStudyReview>();
        var posted = new ConcurrentQueue<Guid>();
        var receiptReads = new ConcurrentQueue<Guid>();
        var previewRevisions = new ConcurrentQueue<int>();
        int catalogReads = 0, directory = (int)StudyDisplayCatalogReply.Offline, dropSave = 0, receiptOffline = 0;
        var builder = WebApplication.CreateSlimBuilder();
        builder.Logging.ClearProviders();
        builder.WebHost.UseUrls("http://127.0.0.1:0");
        await using var service = builder.Build();
        service.MapPost("/accounts/local/login", () => Results.Json(new { success = true, data = new { access_token = "fixture.account.token" } }));
        service.MapGet("/api/v2/me/schools", () => Results.Json(new
        {
            success = true,
            data = new[] { new { role = "OWNER", school = new { id = schoolId, name = school.Name, terms = Array.Empty<object>() } } }
        }));
        service.MapGet(path, (HttpContext context) =>
        {
            Interlocked.Increment(ref catalogReads);
            return (StudyDisplayCatalogReply)Volatile.Read(ref directory) switch
            {
                StudyDisplayCatalogReply.OlderRevision => Data(context, catalog),
                StudyDisplayCatalogReply.Current => Data(context, catalog with { Settings = [Volatile.Read(ref currentPolicy)] }),
                StudyDisplayCatalogReply.ChangedTerm => Data(context, catalog with { TermId = newTermId, Terms = [new(newTermId, "新学期")] }),
                StudyDisplayCatalogReply.Forbidden => Results.StatusCode(403),
                _ => Results.StatusCode(503)
            };
        });
        service.MapGet(path + "/display", (HttpContext context) => Data(context, Display(Volatile.Read(ref currentPolicy).Policy)));
        service.MapGet("/api/v2/npep/schools/" + schoolId + "/seating", (HttpContext context) =>
            Data(context, new SchoolStudySeating(new(0, null, null, null, null, false, "None", null), [], [], [])));
        service.MapPost(path + "/preview", async (HttpContext context) =>
        {
            using var body = await JsonDocument.ParseAsync(context.Request.Body, cancellationToken: context.RequestAborted);
            var review = ReadReview(body.RootElement, save: false);
            previewRevisions.Enqueue(review.BaseRevision);
            return Data(context, review);
        });
        service.MapPost(path, async (HttpContext context) =>
        {
            using var body = await JsonDocument.ParseAsync(context.Request.Body, cancellationToken: context.RequestAborted);
            var root = body.RootElement;
            var id = root.GetProperty("requestId").GetGuid();
            Check(id == Guid.Parse(context.Request.Headers["X-Request-Id"].ToString()), "display write number differs from its request");
            var review = ReadReview(root, save: true);
            posted.Enqueue(id);
            Check(reviews.TryAdd(id, review), "a confirmed display operation was written twice");
            Volatile.Write(ref currentPolicy, new("CLASS", classId, review.Revision!.Value, review.Policy));
            return Volatile.Read(ref dropSave) == 1 ? Results.StatusCode(503) : Data(context, review);
        });
        service.MapGet(path + "/requests/{id:guid}", (HttpContext context, Guid id) =>
        {
            receiptReads.Enqueue(id);
            return Volatile.Read(ref receiptOffline) == 1 ? Results.StatusCode(503) : Data(context, reviews[id]);
        });
        await service.StartAsync(token);
        using var client = new ConsoleClient(service.Urls.Single());
        await client.LoginAsync("FIXTURE", "admin", "fixture-only", token);

        SchoolStudyDisplayWindow NewWindow(SchoolStudyCatalog basis) =>
            (SchoolStudyDisplayWindow)Activator.CreateInstance(typeof(SchoolStudyDisplayWindow),
                BindingFlags.Instance | BindingFlags.NonPublic, null, [client, school, basis, classId, date, false], null)!;
        var window = NewWindow(catalog);
        Button Action(string name) => Find<Button>(window, "Display" + name);
        TextBlock? Receipt() => window.FindControl<TextBlock>("DisplaySavedReceipt");
        string Notice() => Find<TextBlock>(window, "DisplayNotice").Text ?? "";
        bool HasReceipt(int revision, Guid id) => Receipt() is { IsVisible: true, Text: { } text } &&
            text.Contains($"v{revision}") && text.Contains(id.ToString("D"));
        async Task RefreshAsync(StudyDisplayCatalogReply reply)
        {
            int previous = Volatile.Read(ref catalogReads);
            Volatile.Write(ref directory, (int)reply);
            Click(Action("Reload"));
            await Until(() => Volatile.Read(ref catalogReads) > previous && (Action("Reload").IsEnabled ||
                Find<ComboBox>(window, "DisplayScopeChoice").ItemsSource is null), "the directory read did not settle");
        }
        async Task PreviewAndSaveAsync()
        {
            Click(Action("Plan"));
            await Until(() => Action("Save").IsVisible && Action("Save").IsEnabled, "display preview did not become confirmable");
            Click(Action("Save"));
        }

        try
        {
            Find<CheckBox>(window, "DisplayHomeworkEnabled").IsChecked = true;
            string? originalTarget = Find<ComboBox>(window, "DisplayScopeChoice").SelectedItem?.ToString();
            await PreviewAndSaveAsync();
            await Until(() => Volatile.Read(ref catalogReads) == 1 && Action("Reload").IsEnabled, "first failed post-save directory read");
            Guid first = posted.Single();
            Check(!Action("Plan").IsEnabled && !Action("Save").IsVisible && HasReceipt(2, first) && Notice().Contains("请重新读取"),
                "confirmed v2 or original number was lost, or an old draft could be previewed after the directory failed");
            Check(!Action("CheckReceipt").IsVisible && !Action("Retry").IsVisible &&
                Find<CheckBox>(window, "DisplayHomeworkEnabled").IsChecked == true &&
                Find<ComboBox>(window, "DisplayScopeChoice").SelectedItem?.ToString() == originalTarget,
                "confirmed operation kept an obsolete retry or lost the saved control values and scope");
            Click(Action("Plan"));
            Check(previewRevisions.Count == 1, "old preview was issued while awaiting a fresh directory");
            await RefreshAsync(StudyDisplayCatalogReply.OlderRevision);
            Check(!Action("Plan").IsEnabled && HasReceipt(2, first) && Notice().Contains("尚未读到"),
                "an old successful GET incorrectly unlocked editing or erased the confirmation");
            await RefreshAsync(StudyDisplayCatalogReply.Current);
            Check(HasReceipt(2, first) && Find<StackPanel>(window, "DisplayFields").IsEnabled && !Action("Plan").IsEnabled,
                "the fresh directory did not reopen editing with the saved fields as the clean baseline");
            Console.WriteLine("PASS committed v2 and original number survived a 503 and older snapshot; only a fresh scope restored editing.");

            Volatile.Write(ref directory, (int)StudyDisplayCatalogReply.Offline);
            Volatile.Write(ref dropSave, 1);
            Volatile.Write(ref receiptOffline, 1);
            Find<TextBox>(window, "DisplayRotation").Text = "90";
            await PreviewAndSaveAsync();
            await Until(() => receiptReads.Count == 1 && Action("CheckReceipt").IsVisible && Action("CheckReceipt").IsEnabled,
                "the lost result did not expose the original read-only receipt action");
            Guid second = posted.Last();
            Check(first != second && previewRevisions.SequenceEqual([1, 2]) && HasReceipt(2, first) && !HasReceipt(3, second),
                "the new edit did not use the fresh revision or its unconfirmed result replaced the prior confirmation");
            Volatile.Write(ref receiptOffline, 0);
            Click(Action("CheckReceipt"));
            await Until(() => Volatile.Read(ref catalogReads) == 4 && Action("Reload").IsEnabled, "receipt-based confirmation and failed refresh");
            Check(HasReceipt(3, second) && posted.Count == 2 && receiptReads.SequenceEqual([second, second]) &&
                !Action("Plan").IsEnabled && !Action("Retry").IsVisible && Find<TextBox>(window, "DisplayRotation").Text == "90",
                "the same committed receipt was lost on refresh, posted again, or left the old draft editable");
            await RefreshAsync(StudyDisplayCatalogReply.ChangedTerm);
            Check(HasReceipt(3, second) && !Action("Reload").IsEnabled && !Action("Plan").IsEnabled && Notice().Contains("请返回"),
                "changed scope did not protect the original result or close old-scope editing");
            Console.WriteLine("PASS lost response recovered only by original number, retained through a 503 and changed term without replay.");

            window.Close();
            window = NewWindow(catalog with { Settings = [Volatile.Read(ref currentPolicy)] });
            Volatile.Write(ref directory, (int)StudyDisplayCatalogReply.Forbidden);
            Volatile.Write(ref dropSave, 0);
            Find<TextBox>(window, "DisplayRotation").Text = "99";
            await PreviewAndSaveAsync();
            await Until(() => Volatile.Read(ref catalogReads) == 6 && Find<ComboBox>(window, "DisplayScopeChoice").ItemsSource is null,
                "the denied directory could not finish closing the scope");
            Check(Receipt()?.IsVisible == false && !Action("Plan").IsEnabled && !Action("Reload").IsEnabled &&
                posted.Count == 3 && receiptReads.Count == 2,
                "authorization loss published old result details, left stale actions enabled or issued another request");
            Console.WriteLine("PASS permission loss hid scoped receipt details and held the write controls.");
        }
        finally { window.Close(); }

        StudyDisplaySnapshot Display(JsonElement policy)
        {
            var options = StudyDisplayOptions.Read(new("CLASS", classId, 1, policy));
            return new(schoolId, termId, classId, date, "Class", options.HomeworkEnabled ? "Empty" : "Off",
                new(options.NoiseDisplay), new(options.HomeworkEnabled, options.SourceMode, options.SourceClassIds, options.RotationSeconds), [], []);
        }

        SchoolStudyReview ReadReview(JsonElement body, bool save)
        {
            Check(body.GetProperty("termId").GetString() == termId && body.GetProperty("targetType").GetString() == "CLASS" &&
                body.GetProperty("targetId").GetString() == classId && body.TryGetProperty("displayEdit", out _),
                "display event reached an unrelated scope or operation");
            var policy = body.GetProperty("policy").Clone();
            int basis = body.GetProperty("expectedRevision").GetInt32();
            var impact = new StudyImpactRow(classId, "隔离班", 0, true, new("CLASS"), new("CLASS"), fingerprint,
                false, false, false, [], [], [], []);
            return new(termId, "CLASS", classId, basis, policy, 1, 1, [impact], fingerprint,
                save ? null : date, save ? basis + 1 : null, save ? null : Display(policy));
        }

        static IResult Data(HttpContext context, object value) => Results.Json(new
        {
            protocolVersion = context.Request.Headers["X-NPEP-Version"].ToString(),
            requestId = context.Request.Headers["X-Request-Id"].ToString(),
            serverTime = DateTimeOffset.UtcNow,
            success = true,
            data = value
        });
    }
}
