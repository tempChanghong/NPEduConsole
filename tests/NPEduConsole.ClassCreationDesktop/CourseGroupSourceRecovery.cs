using System.Collections.Concurrent;
using System.Text.Json;
using Avalonia;
using Avalonia.Automation;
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
    private static int CheckCourseGroupSourceRecovery()
    {
        AppBuilder.Configure<ConsoleApplication>().UseHeadless(new AvaloniaHeadlessPlatformOptions()).SetupWithoutStarting();
        using var deadline = new CancellationTokenSource(TimeSpan.FromSeconds(20));
        int result = 1;
        Dispatcher.UIThread.Post(async () =>
        {
            try
            {
                await ExerciseCourseGroupSourceRecoveryAsync(deadline.Token);
                result = 0;
            }
            catch (Exception error) { Console.Error.WriteLine(error); }
            finally { await deadline.CancelAsync(); }
        });
        Dispatcher.UIThread.MainLoop(deadline.Token);
        return result;
    }

    private static async Task ExerciseCourseGroupSourceRecoveryAsync(CancellationToken token)
    {
        const string schoolId = "source-recovery-school", termId = "term", gradeId = "grade", subjectId = "math";
        const string classA = "class-a", classB = "class-b", classC = "class-c";
        const string name = "隔离数学走班", code = "MATH-DRAFT";
        const string path = "/api/v2/admin/schools/" + schoolId + "/current-term/course-groups";
        var school = new School(schoolId, "隔离学校");
        CourseGroupClass[] classes = [new(classA, "一班", "A1", gradeId, []), new(classB, "二班", "B1", gradeId, []),
            new(classC, "三班", "C1", gradeId, [])];
        var previews = new ConcurrentQueue<CourseGroupDraft>();
        var commits = new ConcurrentQueue<(Guid RequestId, string Version, CourseGroupDraft Draft)>();
        var lookups = new ConcurrentQueue<Guid>();
        int classBActive = 1, loseCommit = 0, groupRemoved = 0, removeGroupOnLostCommit = 0, reads = 0;
        var builder = WebApplication.CreateSlimBuilder();
        builder.Logging.ClearProviders();
        builder.WebHost.UseUrls("http://127.0.0.1:0");
        await using var service = builder.Build();
        service.MapPost("/accounts/local/login", () => Data(new { access_token = "fixture.account.token" }));
        service.MapGet("/api/v2/me/schools", () => Data(new[]
        {
            new { role = "OWNER", school = new { id = school.Id, name = school.Name, terms = Array.Empty<object>() } }
        }));
        service.MapGet(path, () =>
        {
            Interlocked.Increment(ref reads);
            var groups = commits.TryPeek(out var saved) && Volatile.Read(ref groupRemoved) == 0
                ? new[] { new ManagedCourseGroup("saved-group", saved.Draft.Name, saved.Draft.Code, gradeId, subjectId,
                    saved.Draft.IsStudentSelectable, saved.Draft.SourceClassIds, []) }
                : [];
            return Data(new CourseGroupCatalog(schoolId, termId, "隔离学期", [new(gradeId, "高二")], [new(subjectId, "数学")],
                Volatile.Read(ref classBActive) == 1 ? classes : classes.Where(row => row.Id != classB).ToArray(), groups));
        });
        service.MapPost(path + "/preview", async (HttpContext context) =>
        {
            var draft = await context.Request.ReadFromJsonAsync<CourseGroupDraft>(cancellationToken: context.RequestAborted)
                ?? throw new InvalidDataException("missing fixture preview draft");
            previews.Enqueue(draft);
            var rows = draft.SourceClassIds.Select(id =>
            {
                bool invalid = id == classB && Volatile.Read(ref classBActive) == 0;
                return new CourseGroupSourceChange(id, classes.Single(row => row.Id == id).Name, "ADD",
                    invalid ? "UNAVAILABLE" : "COURSE_GROUP", [], [], invalid, invalid ? "来源班已停用。" : "来源可用。");
            }).ToArray();
            return Data(new CourseGroupPreview(new string(previews.Count == 1 ? 'a' : 'b', 64), rows.All(row => !row.Blocked), rows, []));
        });
        service.MapPost(path, async (HttpContext context) =>
        {
            using var document = await JsonDocument.ParseAsync(context.Request.Body, cancellationToken: context.RequestAborted);
            var root = document.RootElement;
            var request = root.GetProperty("requestId").GetGuid();
            commits.Enqueue((request, root.GetProperty("expectedVersion").GetString()!,
                root.Deserialize<CourseGroupDraft>(JsonSerializerOptions.Web)!));
            if (Volatile.Read(ref loseCommit) == 1)
            {
                Volatile.Write(ref classBActive, 0);
                if (Volatile.Read(ref removeGroupOnLostCommit) == 1) Volatile.Write(ref groupRemoved, 1);
                return Results.StatusCode(503);
            }
            return Data(new CourseGroupResult("APPLIED", Receipt: new(request, termId, "saved-group")));
        });
        service.MapGet(path + "/receipts/{id:guid}", (Guid id) =>
        {
            lookups.Enqueue(id);
            return Results.Json(new { code = "COURSE_GROUP_RECEIPT_NOT_FOUND" }, statusCode: 404);
        });
        await service.StartAsync(token);
        using var client = new ConsoleClient(service.Urls.Single());
        await client.LoginAsync("FIXTURE", "owner", "fixture-only", token);
        var view = NewView();
        try
        {
            await view.StartAsync();
            await PrepareDraftAsync();
            Check(previews.Count == 1 && previews.Single().SourceClassIds.ToHashSet().SetEquals([classA, classB]),
                "the first preview should explicitly include both initially active selections");

            Volatile.Write(ref classBActive, 0);
            int originalReads = Volatile.Read(ref reads);
            Click(Refresh());
            await WaitForAsync(() => Volatile.Read(ref reads) == originalReads + 1 && Refresh().IsEnabled);
            Click(Primary());
            await WaitForAsync(() => Refresh().IsEnabled);
            Check(previews.Count == 1 && commits.IsEmpty, "a refresh let an invalid source reach a new preview or a stale commit");
            Check(!Primary().IsEnabled && Primary().Content?.ToString() != "确认保存" &&
                Find<StackPanel>(view, "CoursePreviewRows").Children.Count == 0, "a previously approved preview stayed actionable after refresh");
            Check(Source(classB) is { IsChecked: true, IsEffectivelyEnabled: true } missing &&
                missing.Content?.ToString() is { } label && label.Contains("二班") && label.Contains("已失效"),
                "the removed class must keep its last known name and an actionable source checkbox");
            Check(Find<TextBlock>(view, "CourseSourcesHeading").Text?.Contains("1 班待移除") == true,
                "the source heading must explain which selected count requires action");
            AssertDraftFields();

            Source(classB)!.IsChecked = false;
            Check(Source(classB) is null && Source(classA)?.IsChecked == true && Primary().IsEnabled,
                "removing the orphan must preserve valid selections and prevent reselecting the unavailable class");
            Source(classC)!.IsChecked = true;
            Click(Primary());
            await WaitForAsync(() => Primary().IsEnabled && Primary().Content?.ToString() == "确认保存");
            Check(previews.Count == 2 && previews.Last().SourceClassIds.ToHashSet().SetEquals([classA, classC]) && commits.IsEmpty,
                "a fresh review should contain exactly the retained and explicitly added valid sources");
            Click(Primary());
            await WaitForAsync(() => commits.Count == 1 && Refresh().IsEnabled);
            var committed = commits.Single();
            Check(committed.Version == new string('b', 64) && committed.Draft.SourceClassIds.ToHashSet().SetEquals([classA, classC]) &&
                committed.Draft.Name == name && committed.Draft.Code == code && !committed.Draft.IsStudentSelectable,
                "only the approved fresh preview may be committed, with the unchanged non-source fields");
            Console.WriteLine("PASS refresh exposes removed sources; zero invalid POSTs, fresh explicit review before save");

            Volatile.Write(ref classBActive, 1);
            Volatile.Write(ref loseCommit, 1);
            view.End();
            view = NewView();
            await view.StartAsync();
            await PrepareDraftAsync();
            Click(Primary());
            await WaitForAsync(() => commits.Count == 2 && lookups.Count == 1 && Refresh().IsEnabled);
            var pending = commits.Last();
            Check(!Primary().IsVisible && Find<Button>(view, "CourseDiscard").IsVisible,
                "proven missing receipt plus invalid catalog sources must block an original retry");
            Click(Refresh());
            await WaitForAsync(() => lookups.Count == 2 && Refresh().IsEnabled);
            Check(commits.Count == 2 && lookups.All(id => id == pending.RequestId),
                "an invalid original must remain read-only and retain the same request number");
            Volatile.Write(ref classBActive, 1);
            Click(Refresh());
            await WaitForAsync(() => lookups.Count == 3 && Primary().IsEnabled && Primary().IsVisible);
            Check(Source(classB) is { } restored && restored.Content?.ToString() == "二班" && commits.Count == 2,
                "the source row and retry eligibility should both recover when the fresh catalog shows that source as active");
            Volatile.Write(ref classBActive, 0);
            Click(Refresh());
            await WaitForAsync(() => lookups.Count == 4 && Refresh().IsEnabled);
            Check(!Primary().IsEnabled && !Primary().IsVisible,
                "losing the source again must revoke the earlier retry eligibility");
            Click(Find<Button>(view, "CourseDiscard"));
            Check(Source(classB)?.IsChecked == true && Source(classA)?.IsChecked == true && !Primary().IsEnabled &&
                Refresh().Content?.ToString() == "刷新", "explicitly leaving receipt recovery should return to a fixable draft");
            AssertDraftFields();
            Console.WriteLine("PASS exact missing receipt plus a removed source blocks replay and returns to the original draft by choice");

            Volatile.Write(ref classBActive, 1);
            Volatile.Write(ref removeGroupOnLostCommit, 1);
            view.End();
            view = NewView();
            await view.StartAsync();
            var groups = Find<ListBox>(view, "CourseGroupRows");
            groups.SelectedIndex = 0;
            Click(Find<Button>(view, "CourseEdit"));
            Source(classB)!.IsChecked = true;
            Click(Primary());
            await WaitForAsync(() => Primary().IsEnabled && Primary().Content?.ToString() == "确认保存");
            Click(Primary());
            await WaitForAsync(() => commits.Count == 3 && lookups.Count == 5 && Refresh().IsEnabled);
            var end = Find<Button>(view, "CourseDiscard");
            Check(end.IsVisible && end.Content?.ToString() == "结束核对" && commits.Last().Draft.GroupId == "saved-group",
                "a disappeared group must not offer to edit an original draft as a new group");
            Click(end);
            Check(Primary().Content?.ToString() == "新建教学班" && groups.Items.Count == 0 && commits.Count == 3,
                "finishing an obsolete group review must return to the empty directory without copying it");
            Console.WriteLine("PASS ending an obsolete group review never converts the pending edit into a new group");
        }
        finally { view.End(); }

        CourseGroupsView NewView() => new(client, school, null, null, null, null, false);
        Button Primary() => Find<Button>(view, "CoursePrimary");
        Button Refresh() => Find<Button>(view, "CourseRefresh");
        CheckBox? Source(string id) => Find<StackPanel>(view, "CourseSourceRows").Children
            .OfType<StackPanel>().SelectMany(row => row.Children.OfType<CheckBox>())
            .SingleOrDefault(check => AutomationProperties.GetAutomationId(check) == "CourseSource-" + id);
        async Task PrepareDraftAsync()
        {
            Click(Primary());
            Find<TextBox>(view, "CourseName").Text = name;
            Find<TextBox>(view, "CourseCode").Text = code;
            Find<CheckBox>(view, "CourseSelectable").IsChecked = false;
            Source(classA)!.IsChecked = Source(classB)!.IsChecked = true;
            Click(Primary());
            await WaitForAsync(() => Primary().IsEnabled && Primary().Content?.ToString() == "确认保存");
        }
        void AssertDraftFields() => Check(Find<TextBox>(view, "CourseName").Text == name && Find<TextBox>(view, "CourseCode").Text == code &&
            Find<CheckBox>(view, "CourseSelectable").IsChecked == false &&
            (Find<ComboBox>(view, "CourseSubject").SelectedItem as CourseGroupLabel)?.Id == subjectId,
            "refresh and repair must preserve the draft's title, code, subject and opt-in flag");
        async Task WaitForAsync(Func<bool> condition)
        {
            using var limit = CancellationTokenSource.CreateLinkedTokenSource(token);
            limit.CancelAfter(TimeSpan.FromSeconds(3));
            while (!condition()) await Task.Delay(15, limit.Token);
        }
        static IResult Data(object data) => Results.Json(new { success = true, data });
    }
}
