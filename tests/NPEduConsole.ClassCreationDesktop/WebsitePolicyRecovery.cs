using System.Collections.Concurrent;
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
    private enum WebsiteWriteReply { Lost, Saved, Stale, ScopeRemoved, TermChanged }
    private enum WebsiteReceiptReply { Saved, WrongScope, Missing, Generic404, Unavailable, ScopeRemoved }
    private enum WebsiteCatalogState { Current, ScopeRemoved, NewTerm }

    private static int CheckWebsitePolicyRecovery()
    {
        AppBuilder.Configure<ConsoleApplication>().UseHeadless(new AvaloniaHeadlessPlatformOptions()).SetupWithoutStarting();
        using var deadline = new CancellationTokenSource(TimeSpan.FromSeconds(20));
        int result = 1;
        Dispatcher.UIThread.Post(async () =>
        {
            try
            {
                await CheckWebsitePolicyErrorsAsync();
                await ExerciseWebsitePolicyRecoveryAsync(deadline.Token);
                result = 0;
            }
            catch (Exception error) { Console.Error.WriteLine(error); }
            finally { await deadline.CancelAsync(); }
        });
        Dispatcher.UIThread.MainLoop(deadline.Token);
        return result;
    }

    private static async Task ExerciseWebsitePolicyRecoveryAsync(CancellationToken token)
    {
        const string schoolId = "website-recovery-school", termId = "term", nextTermId = "next-term", gradeId = "grade", secondGradeId = "other-grade";
        const string host = "example.test", savedOtherHost = "other.example.test";
        const string path = "/api/v2/npep/schools/" + schoolId + "/website-policy";
        string version = new('a', 64);
        var school = new School(schoolId, "隔离学校");
        var otherGrade = new ClassroomActionGrade(secondGradeId, "新办理范围", "G2");
        var catalog = new ClassroomActionCatalog(schoolId, new(termId, "隔离学期"), [new(gradeId, "隔离年级", "G1"), otherGrade], []);
        var before = new WebsitePolicyEffective(1, schoolId, termId, "class", "NONE", [], "before");
        var after = before with { Source = "GRADE", BlockedHosts = [host], PolicyId = "after" };
        var scope = new WebsitePolicySnapshot(schoolId, termId, "GRADE", gradeId, "隔离年级", null, null,
            [new("class", "隔离班", "C1", before, before)], [], false, version);
        var preview = scope with { AfterHosts = [host], Rows = [new("class", "隔离班", "C1", before, after)], CanApply = true };
        var nextTermPolicy = before with { TermId = nextTermId, Source = "GRADE", BlockedHosts = [savedOtherHost] };
        var writes = new ConcurrentQueue<(Guid Id, string Body)>();
        var lookups = new ConcurrentQueue<Guid>();
        int applyReply = (int)WebsiteWriteReply.Lost, receiptReply = (int)WebsiteReceiptReply.Saved;
        int catalogState = (int)WebsiteCatalogState.Current;
        var builder = WebApplication.CreateSlimBuilder();
        builder.Logging.ClearProviders();
        builder.WebHost.UseUrls("http://127.0.0.1:0");
        await using var service = builder.Build();
        service.MapPost("/accounts/local/login", () => Results.Json(new { success = true, data = new { access_token = "fixture.account.token" } }));
        int identityReads = 0;
        var releaseIdentity = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        service.MapGet("/accounts/profile", async () =>
        {
            // Initial recovery and the first publish cannot establish ownership.
            if (Interlocked.Increment(ref identityReads) <= 2) return Results.StatusCode(503);
            await releaseIdentity.Task.WaitAsync(token);
            return Results.Json(new { success = true, data = new { id = "website-owner" } });
        });
        service.MapGet("/api/v2/me/schools", () => Results.Json(new
        {
            success = true,
            data = new[] { new { role = "OWNER", school = new { id = schoolId, name = school.Name, terms = Array.Empty<object>() } } }
        }));
        service.MapGet(path, (HttpContext context) => Data(context, (WebsiteCatalogState)Volatile.Read(ref catalogState) switch
        {
            WebsiteCatalogState.ScopeRemoved => catalog with { Grades = [otherGrade] },
            WebsiteCatalogState.NewTerm => catalog with { Term = new(nextTermId, "新启用学期") },
            _ => catalog
        }));
        service.MapGet(path + "/scope/" + termId + "/GRADE/" + gradeId, (HttpContext context) => Data(context, scope));
        service.MapGet(path + "/scope/" + termId + "/GRADE/" + secondGradeId, (HttpContext context) => Data(context,
            scope with { ScopeId = secondGradeId, ScopeName = otherGrade.Name, BeforeHosts = [savedOtherHost], AfterHosts = [savedOtherHost] }));
        service.MapGet(path + "/scope/" + nextTermId + "/GRADE/" + gradeId, (HttpContext context) => Data(context,
            scope with { TermId = nextTermId, BeforeHosts = [savedOtherHost], AfterHosts = [savedOtherHost],
                Rows = [new("class", "隔离班", "C1", nextTermPolicy, nextTermPolicy)] }));
        service.MapPost(path + "/preview", (HttpContext context) => Data(context, preview));
        service.MapPost(path, async (HttpContext context) =>
        {
            using var reader = new StreamReader(context.Request.Body);
            var id = Guid.Parse(context.Request.Headers["X-Request-Id"].ToString());
            writes.Enqueue((id, await reader.ReadToEndAsync(context.RequestAborted)));
            return (WebsiteWriteReply)Volatile.Read(ref applyReply) switch
            {
                WebsiteWriteReply.Saved => Data(context, new WebsitePolicyReceipt(schoolId, termId, "GRADE", gradeId, id, 2, 1)),
                WebsiteWriteReply.Stale => Failure(context, 409, "WEBSITE_POLICY_STALE"),
                WebsiteWriteReply.ScopeRemoved => Failure(context, 404, "WEBSITE_POLICY_SCOPE_NOT_FOUND"),
                WebsiteWriteReply.TermChanged => Failure(context, 409, "WEBSITE_POLICY_TERM_CHANGED"),
                _ => Results.StatusCode(503)
            };
        });
        service.MapGet(path + "/receipts/{id:guid}", (HttpContext context, Guid id) =>
        {
            lookups.Enqueue(id);
            return (WebsiteReceiptReply)Volatile.Read(ref receiptReply) switch
            {
                WebsiteReceiptReply.Saved => Data(context, new WebsitePolicyReceipt(schoolId, termId, "GRADE", gradeId, id, 2, 1)),
                WebsiteReceiptReply.WrongScope => Data(context, new WebsitePolicyReceipt(schoolId, termId, "GRADE", "other-grade", id, 2, 1)),
                WebsiteReceiptReply.Missing => Failure(context, 404, "WEBSITE_POLICY_RECEIPT_NOT_FOUND"),
                WebsiteReceiptReply.ScopeRemoved => Failure(context, 404, "WEBSITE_POLICY_SCOPE_NOT_FOUND"),
                WebsiteReceiptReply.Generic404 => Results.NotFound(),
                _ => Results.StatusCode(503)
            };
        });
        await service.StartAsync(token);
        using var client = new ConsoleClient(service.Urls.Single());
        await client.LoginAsync("FIXTURE", "owner", "fixture-only", token);

        var pending = new WebsitePolicyView.Pending();
        var profile = Directory.CreateTempSubdirectory("console-website-recovery-");
        var view = new WebsitePolicyView(client, school, pending, new PolicyPendingReceiptStore(profile.FullName));
        try
        {
            await view.StartAsync();
            var original = await SubmitLostAsync();
            Check(writes.Count == 1, "a lost write was automatically repeated");
            view.End();
            pending = new WebsitePolicyView.Pending();
            view = new WebsitePolicyView(client, school, pending, new PolicyPendingReceiptStore(profile.FullName));
            await view.StartAsync();
            Check(pending.Value is { Restored: true } recovered && recovered.RequestId == original && writes.Count == 1,
                "a fresh store and empty view must restore exactly the original request without posting");
            Check(Feedback().Contains(original.ToString("D")) && Find<TextBlock>(view, "WorkingScope").Text?.Contains("隔离年级") == true,
                "reopening lost the original request or target");
            await ReadAsync(WebsiteReceiptReply.WrongScope);
            AssertPending(original, retry: false, "wrong scope must not count as proof of the original result");
            bool wrongScopeKeptNumber = Feedback().Contains(original.ToString("D"));
            await ReadAsync(WebsiteReceiptReply.Saved);
            Check(pending.Value is null && Feedback().Contains("学校配置已保存") && Feedback().Contains(original.ToString("D")) &&
                writes.Count == 1 && lookups.SequenceEqual([original, original]), "the exact committed receipt did not finish without a replay");
            Console.WriteLine("PASS lost reply, reopen and read exact committed receipt without resubmitting");

            original = await SubmitLostAsync();
            await ReadAsync(WebsiteReceiptReply.Generic404);
            AssertPending(original, retry: false, "generic HTTP 404 must keep the original pending");
            bool generic404KeptNumber = Feedback().Contains(original.ToString("D"));
            await ReadAsync(WebsiteReceiptReply.Missing);
            AssertPending(original, retry: true, "the typed absence must enable the original replay");
            await ReadAsync(WebsiteReceiptReply.Unavailable);
            AssertPending(original, retry: false, "a later 503 must revoke the earlier retry permission");
            Check(wrongScopeKeptNumber && generic404KeptNumber && Feedback().Contains(original.ToString("D")),
                "when a lookup is inconclusive, the visible feedback must retain the original request number");
            await ReadAsync(WebsiteReceiptReply.Missing);
            AssertPending(original, retry: true, "the second typed absence must enable the original replay");
            await ReadAsync(WebsiteReceiptReply.Generic404);
            AssertPending(original, retry: false, "a later generic 404 must revoke the earlier retry permission");
            Check(writes.Count == 2, "checking an uncertain receipt must never write");
            await ReadAsync(WebsiteReceiptReply.Missing);
            AssertPending(original, retry: true, "the final typed absence must enable the original replay");
            await ReplayAsync(WebsiteWriteReply.Saved);
            Check(pending.Value is null && Feedback().Contains("学校配置已保存") &&
                writes.Count == 3 && writes.Reverse().Take(2).All(row => row.Id == original) && writes.ElementAt(1) == writes.Last(),
                "a confirmed missing receipt did not replay exactly the same original write");
            Console.WriteLine("PASS only a current typed absence permits a manual byte-for-byte replay");

            original = await SubmitLostAsync();
            await ReadAsync(WebsiteReceiptReply.Missing);
            await ReplayAsync(WebsiteWriteReply.Stale);
            var previewButton = Find<Button>(view, "PreviewButton");
            Check(pending.Value is null && Feedback().Contains("范围已变化") && Find<TextBox>(view, "Hosts").Text == host &&
                previewButton.IsVisible && previewButton.IsEnabled && !Find<Button>(view, "PublishButton").IsVisible &&
                writes.Count == 5 && writes.Reverse().Take(2).All(row => row.Id == original) && writes.ElementAt(3) == writes.Last(),
                "a stale original replay must preserve the draft, invalidate the preview and avoid a fresh write");
            Console.WriteLine("PASS stale original retry retains the draft and requires a new preview");

            Click(Find<Button>(view, "DiscardButton"));
            original = await SubmitLostAsync();
            view.End();
            view = new WebsitePolicyView(client, school, pending);
            await view.StartAsync();
            await ReadAsync(WebsiteReceiptReply.Missing);
            await ReplayAsync(WebsiteWriteReply.Stale);
            bool reopenedStaleHonest = pending.Value is null && Feedback().Contains("原范围") && !Feedback().Contains("保留编辑内容") &&
                Find<ComboBox>(view, "ScopeChoice").IsEnabled && !Find<Button>(view, "PreviewButton").IsVisible;

            original = await SubmitLostAsync();
            await ReadAsync(WebsiteReceiptReply.Missing);
            await ReadAsync(WebsiteReceiptReply.ScopeRemoved);
            AssertPending(original, retry: false, "an unexpected scope failure on receipt GET must not retire the write");
            await ReadAsync(WebsiteReceiptReply.Missing);
            Volatile.Write(ref catalogState, (int)WebsiteCatalogState.ScopeRemoved);
            await ReplayAsync(WebsiteWriteReply.ScopeRemoved);
            var scopeChoice = Find<ComboBox>(view, "ScopeChoice");
            Check(pending.Value is null && Feedback().Contains("原年级或班级") && !Find<Button>(view, "ReceiptButton").IsVisible &&
                scopeChoice.IsEnabled && scopeChoice.Items.Count == 1 &&
                writes.Count == 9 && writes.Reverse().Take(2).All(row => row.Id == original) && writes.ElementAt(7) == writes.Last(),
                "a scope-not-found reply to the original POST must retire it and refresh the valid scope choices");
            scopeChoice.SelectedIndex = 0;
            Click(Find<Button>(view, "ReadScopeButton"));
            await WaitForAsync(() => Find<TextBox>(view, "Hosts").Text == savedOtherHost && Find<Button>(view, "AddDomainButton").IsEnabled);
            Check(!Find<Button>(view, "PreviewButton").IsVisible && !Find<Button>(view, "PublishButton").IsVisible && writes.Count == 9,
                "switching to a valid scope must not transfer the old draft or write another request");
            Console.WriteLine("PASS removed scope retires the original ID and choosing another scope does not copy or publish old rules");
            Check(reopenedStaleHonest, "a stale reply after reopening must offer choosing the original scope instead of claiming the absent editor draft survived");
            Console.WriteLine("PASS reopened stale retry offers a new scope read without claiming preserved editor content");

            Volatile.Write(ref catalogState, (int)WebsiteCatalogState.Current);
            view.End();
            view = new WebsitePolicyView(client, school, pending);
            await view.StartAsync();
            original = await SubmitLostAsync();
            await ReadAsync(WebsiteReceiptReply.Missing);
            Volatile.Write(ref catalogState, (int)WebsiteCatalogState.NewTerm);
            await ReplayAsync(WebsiteWriteReply.TermChanged);
            Check(pending.Value is null && Feedback().Contains("启用学期已变化") && Feedback().Contains(original.ToString("D")) &&
                Find<TextBlock>(view, "ContextText").Text?.Contains("新启用学期") == true &&
                !Find<Control>(view, "Editor").IsVisible && writes.Count == 11 && writes.ElementAt(9) == writes.Last(),
                "a term change must retire the original, reload the active term and require explicitly choosing a scope");
            Find<ComboBox>(view, "ScopeChoice").SelectedIndex = 0;
            Click(Find<Button>(view, "ReadScopeButton"));
            await WaitForAsync(() => Find<TextBox>(view, "Hosts").Text == savedOtherHost && Find<Button>(view, "AddDomainButton").IsEnabled);
            Check(!Find<Button>(view, "PreviewButton").IsVisible && writes.Count == 11,
                "a similarly named scope in the new term must not inherit the old draft");
            Console.WriteLine("PASS changed active term presents its own stored rules after explicit selection");
        }
        finally { view.End(); profile.Delete(recursive: true); }

        async Task<Guid> SubmitLostAsync()
        {
            var picker = Find<ComboBox>(view, "ScopeChoice");
            picker.SelectedIndex = 0;
            Click(Find<Button>(view, "ReadScopeButton"));
            var add = Find<Button>(view, "AddDomainButton");
            await WaitForAsync(() => Find<Control>(view, "Editor").IsVisible && add.IsEnabled);
            Click(add);
            Find<TextBox>(view, "Hosts").Text = host;
            var prepare = Find<Button>(view, "PreviewButton");
            await WaitForAsync(() => prepare.IsVisible && prepare.IsEnabled);
            Click(prepare);
            var publish = Find<Button>(view, "PublishButton");
            await WaitForAsync(() => publish.IsVisible && publish.IsEnabled);
            Volatile.Write(ref applyReply, (int)WebsiteWriteReply.Lost);
            if (writes.IsEmpty)
            {
                Click(publish);
                await WaitForAsync(() => publish.IsEnabled && Feedback().Contains("未发布"));
                Check(pending.Value is null && writes.IsEmpty, "identity outage must preserve a retryable draft without posting");
                Click(publish);
                await WaitForAsync(() => Volatile.Read(ref identityReads) == 3);
                Check(!publish.IsEnabled && !view.CanClose(), "identity lookup must gate publishing and navigation");
                Click(publish); // queued click before the response
                releaseIdentity.SetResult();
            }
            else Click(publish);
            await WaitForAsync(() => Find<Button>(view, "ReceiptButton").IsEnabled);
            Check(Volatile.Read(ref identityReads) == 3, "a queued click must not begin another owner lookup");
            var write = pending.Value ?? throw new InvalidDataException("the lost reply erased the operation");
            AssertPending(write.RequestId, retry: false, "a lost write must require a read before it can be replayed");
            return write.RequestId;
        }
        async Task ReadAsync(WebsiteReceiptReply reply)
        {
            Volatile.Write(ref receiptReply, (int)reply);
            var button = Find<Button>(view, "ReceiptButton");
            Check(button.IsVisible && button.IsEnabled, "the original lookup must remain available");
            int prior = lookups.Count;
            Click(button);
            await WaitForAsync(() => lookups.Count == prior + 1 && (pending.Value is null
                ? Find<ComboBox>(view, "ScopeChoice").IsEnabled
                : button.IsEnabled));
        }
        async Task ReplayAsync(WebsiteWriteReply reply)
        {
            Volatile.Write(ref applyReply, (int)reply);
            var button = Find<Button>(view, "PublishButton");
            Check(button.IsVisible && button.IsEnabled, "the confirmed missing original must be manually replayable");
            int prior = writes.Count;
            Click(button);
            await WaitForAsync(() => writes.Count == prior + 1 && Find<Button>(view, "ReturnButton").IsEnabled &&
                !Feedback().Contains("正在提交申请"));
        }
        void AssertPending(Guid id, bool retry, string reason)
        {
            var publish = Find<Button>(view, "PublishButton");
            Check(pending.Value?.RequestId == id && publish.IsVisible == retry && publish.IsEnabled == retry &&
                !Find<ComboBox>(view, "ScopeChoice").IsEnabled, reason);
        }
        string Feedback() => Find<TextBlock>(view, "Feedback").Text ?? "";
        async Task WaitForAsync(Func<bool> condition)
        {
            using var limit = CancellationTokenSource.CreateLinkedTokenSource(token);
            limit.CancelAfter(TimeSpan.FromSeconds(3));
            while (!condition()) await Task.Delay(15, limit.Token);
        }
        static IResult Data(HttpContext context, object data) => Results.Json(new
        {
            protocolVersion = "0.16", requestId = context.Request.Headers["X-Request-Id"].ToString(),
            serverTime = DateTimeOffset.UtcNow, data
        });
        static IResult Failure(HttpContext context, int status, string code) => Results.Json(new
        {
            protocolVersion = "0.16", requestId = context.Request.Headers["X-Request-Id"].ToString(),
            serverTime = DateTimeOffset.UtcNow, error = new { code }
        }, statusCode: status);
    }
}
