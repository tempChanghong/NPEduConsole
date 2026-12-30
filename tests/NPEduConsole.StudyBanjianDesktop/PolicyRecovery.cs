using System.Collections.Concurrent;
using System.Reflection;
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
    private enum PolicyRecoveryPhase { Missing, Unavailable, Found, CapabilityUnavailable, NewTerm, RemovedScope }

    private static int CheckPolicyRecovery()
    {
        AppBuilder.Configure<ConsoleApplication>().UseHeadless(new AvaloniaHeadlessPlatformOptions()).SetupWithoutStarting();
        using var deadline = new CancellationTokenSource(TimeSpan.FromSeconds(20));
        int result = 1;
        Dispatcher.UIThread.Post(async () =>
        {
            try
            {
                await VerifyPolicyRecoveryAsync(deadline.Token);
                result = 0;
            }
            catch (Exception error) { Console.Error.WriteLine(error); }
            finally { await deadline.CancelAsync(); }
        });
        Dispatcher.UIThread.MainLoop(deadline.Token);
        return result;
    }

    private static async Task VerifyPolicyRecoveryAsync(CancellationToken ct)
    {
        const string schoolId = "fixture-school", oldTerm = "old-term", nextTerm = "new-term", gradeId = "fixture-grade";
        const string route = "/api/v2/npep/schools/" + schoolId + "/classroom-action-policy";
        var school = new School(schoolId, "隔离学校");
        var before = new ClassroomEffectiveAction("LEGACY", null, new('a', 64), 0, 0, new("LEGACY", "LEGACY", "LEGACY"), 1);
        var after = before with { Source = "GRADE", Actions = new(null, null, OpenStudyBanjian: Deny), PolicyId = new('b', 64),
            RequiredRevision = 1, ActionOrigins = new("LEGACY", "LEGACY", "LEGACY", OpenStudyBanjian: "GRADE"), MinimumReceiptSchema = 7 };
        var room = new ClassroomActionRoom("fixture-room", "隔离班", "C1", true, before, before);
        var writes = new ConcurrentQueue<Guid>();
        var lookups = new ConcurrentQueue<Guid>();
        int phase = (int)PolicyRecoveryPhase.Missing, catalogs = 0, previews = 0;
        int identityReads = 0;
        var releaseIdentity = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var releasePreview = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var builder = WebApplication.CreateSlimBuilder();
        builder.WebHost.UseUrls("http://127.0.0.1:0");
        builder.Logging.ClearProviders();
        await using var service = builder.Build();
        service.MapPost("/accounts/local/login", () => Results.Json(new { success = true, data = new { access_token = "fixture.account.token" } }));
        service.MapGet("/accounts/profile", async () =>
        {
            if (Interlocked.Increment(ref identityReads) <= 2) return Results.StatusCode(503);
            await releaseIdentity.Task.WaitAsync(ct);
            return Results.Json(new { success = true, data = new { id = "fixture-owner" } });
        });
        service.MapGet("/api/v2/me/schools", () => Results.Json(new { success = true,
            data = new[] { new { role = "OWNER", school = new { id = schoolId, name = school.Name, terms = Array.Empty<object>() } } } }));
        service.MapGet(route, (HttpContext context) =>
        {
            Interlocked.Increment(ref catalogs);
            var mode = (PolicyRecoveryPhase)Volatile.Read(ref phase);
            ClassroomActionTerm term = mode >= PolicyRecoveryPhase.NewTerm ? new(nextTerm, "新学期") : new(oldTerm, "原学期");
            ClassroomActionGrade grade = mode == PolicyRecoveryPhase.RemovedScope ? new("another-grade", "其他年级", "G2") : new(gradeId, "同名年级", "G1");
            return Data(context, new ClassroomActionCatalog(schoolId, term, [grade], [], SupportsClassroomModeSwitch: true,
                SupportsClassroomActionInheritance: true, SupportsStudyBanjianPolicy: true));
        });
        service.MapGet(route + "/scope/{term}/GRADE/{id}", (HttpContext context, string term, string id) =>
        {
            bool restored = (PolicyRecoveryPhase)Volatile.Read(ref phase) == PolicyRecoveryPhase.Found;
            if (!restored) return Data(context, new ClassroomActionScope(schoolId, term, "GRADE", id, "同名年级", null, [room], [], []));
            var now = DateTimeOffset.UtcNow;
            var applied = new ClassroomActionDeviceReceipt(7, 1, after.PolicyId, null);
            var older = new ClassroomActionDeviceReceipt(5, 1, before.PolicyId, null);
            var current = new ClassroomActionScreen(room.Id, "current", "当前屏", 1, "device-a", "设备一", now, true, applied, applied, now);
            var legacy = current with { BindingId = "legacy", BindingName = "旧版屏", DeviceId = "device-b", Observed = older, LastApplied = older };
            var reconnecting = current with { BindingId = "reconnecting", BindingName = "重连屏", DeviceId = "device-c", ObservationCurrent = false };
            return Data(context, new ClassroomActionScope(schoolId, term, "GRADE", id, "同名年级", after.Actions,
                [room with { Before = after, After = after }], [current, legacy, reconnecting], []));
        });
        service.MapPost(route + "/preview", async (HttpContext context) =>
        {
            int count = Interlocked.Increment(ref previews);
            if (count == 1) await releasePreview.Task.WaitAsync(context.RequestAborted);
            var mode = (PolicyRecoveryPhase)Volatile.Read(ref phase);
            if (mode == PolicyRecoveryPhase.NewTerm) return Failure(context, 409, "ACTION_POLICY_TERM_CHANGED");
            return Data(context, new ClassroomActionPreview(schoolId, mode == PolicyRecoveryPhase.RemovedScope ? nextTerm : oldTerm,
                "GRADE", gradeId, "同名年级", null, [room with { After = after }], [], [], new('c', 64), [], true));
        });
        service.MapPost(route, (HttpContext context) =>
        {
            writes.Enqueue(Guid.Parse(context.Request.Headers["X-Request-Id"].ToString()));
            return (PolicyRecoveryPhase)Volatile.Read(ref phase) switch
            {
                PolicyRecoveryPhase.RemovedScope => Failure(context, 409, "ACTION_POLICY_SCOPE_NOT_FOUND"),
                PolicyRecoveryPhase.CapabilityUnavailable => Failure(context, 409, "ACTION_POLICY_CLIENT_UPGRADE_REQUIRED"),
                _ => Results.StatusCode(503)
            };
        });
        service.MapGet(route + "/receipts/{id:guid}", (HttpContext context, Guid id) =>
        {
            lookups.Enqueue(id);
            return (PolicyRecoveryPhase)Volatile.Read(ref phase) switch
            {
                PolicyRecoveryPhase.Missing => Failure(context, 404, "ACTION_POLICY_RECEIPT_NOT_FOUND"),
                PolicyRecoveryPhase.Unavailable => Results.StatusCode(503),
                _ => Data(context, new ClassroomActionReceipt(id, schoolId, oldTerm, gradeId, "GRADE", "SET_POLICY", 1, null, 1))
            };
        });
        await service.StartAsync(ct);
        using var client = new ConsoleClient(service.Urls.Single());
        await client.LoginAsync("FIXTURE", "fixture-owner", "fixture-only", ct);
        const BindingFlags internalMethod = BindingFlags.Instance | BindingFlags.NonPublic;
        var type = typeof(ClassroomActionPolicyView);
        var pendingType = type.GetNestedType("Pending", BindingFlags.NonPublic)!;
        var pending = Activator.CreateInstance(pendingType, nonPublic: true)!;
        var view = (ClassroomActionPolicyView)Activator.CreateInstance(type, internalMethod, null, [client, school, pending], null)!;
        var window = new Window { Width = 1160, Height = 780, Content = view };
        window.Show();
        try
        {
            await (Task)type.GetMethod("StartAsync", internalMethod)!.Invoke(view, [null, false])!;
            var targets = Control<ComboBox>(view, "Target");
            var refresh = Control<Button>(view, "Refresh");
            var preview = Control<Button>(view, "SavePreview");
            var retry = Control<Button>(view, "Retry");
            var read = Control<Button>(view, "ReadReceipt");
            var publish = Control<Button>(view, "Apply");
            async Task SelectScope(string expectedTerm)
            {
                targets.SelectedIndex = 0;
                Click(Control<Button>(view, "Load"));
                await Until(() => TryScope(view)?.TermId == expectedTerm && preview.IsEffectivelyEnabled, "read the chosen scope", ct);
            }
            string Status() => Control<TextBlock>(view, "Status").Text ?? "";

            await SelectScope(oldTerm);
            PickBanjianMode(view, "禁止打开");
            Click(preview);
            await Until(() => Volatile.Read(ref previews) == 1, "preview request held", ct);
            Require(!targets.IsEffectivelyEnabled && !refresh.IsEffectivelyEnabled && !publish.IsEffectivelyEnabled,
                "scope, refresh and publish stay fenced while the preview is in flight");
            releasePreview.TrySetResult();
            await Until(() => publish.IsEffectivelyVisible, "publish preview ready", ct);
            Control<CheckBox>(view, "Confirmed").IsChecked = true;
            Click(publish);
            await Until(() => Volatile.Read(ref identityReads) == 2 && publish.IsEffectivelyEnabled, "failed identity check keeps the preview", ct);
            Require(writes.IsEmpty && publish.IsEffectivelyVisible, "failed identity check never submits");
            Click(publish);
            await Until(() => Volatile.Read(ref identityReads) == 3, "identity lookup held", ct);
            publish.RaiseEvent(new Avalonia.Interactivity.RoutedEventArgs(Button.ClickEvent));
            Require(!publish.IsEffectivelyEnabled && !(bool)type.GetMethod("CanClose", internalMethod)!.Invoke(view, null)! &&
                writes.IsEmpty, "a slow identity lookup blocks reentry and closing");
            releaseIdentity.TrySetResult();
            await Until(() => retry.IsEffectivelyVisible && retry.IsEffectivelyEnabled, "typed absence makes original retry available", ct);
            Require(Volatile.Read(ref identityReads) == 3, "only one identity check in flight");
            var original = writes.Single();
            Require(Status().Contains(original.ToString("D")) && lookups.SequenceEqual([original]), "typed absence belongs to the original request");

            Volatile.Write(ref phase, (int)PolicyRecoveryPhase.Unavailable);
            Click(read);
            await Until(() => lookups.Count == 2 && read.IsEffectivelyEnabled, "new unavailable lookup completed", ct);
            Require(!retry.IsEffectivelyVisible && Status().Contains(original.ToString("D")) && writes.Count == 1,
                "a later inconclusive lookup revokes replay and retains the original ID without writing");
            Volatile.Write(ref phase, (int)PolicyRecoveryPhase.Found);
            Click(read);
            await Until(() => Status().Contains("本人已发布", StringComparison.Ordinal), "exact receipt recovered", ct);
            Require(Status().Contains(original.ToString("D")) && writes.Count == 1 && lookups.All(id => id == original),
                "receipt lookup settles the original without replay");
            Console.WriteLine("PASS: preview fences unrelated actions, newer receipt failure clears retry, and exact recovery keeps one write.");
            var evidence = Control<ListBox>(view, "ScreenEvidence").Items.OfType<string>().ToArray();
            Require(evidence.Any(row => row.Contains("当前屏 · 设备已应用策略")) &&
                evidence.Any(row => row.Contains("旧版屏 · 旧版大屏回执 v5 · 此屏需升级才能应用自习班笺规则")) &&
                evidence.Any(row => row.Contains("重连屏 · 等待同步") && !row.Contains("设备已应用")),
                "v7 applied, v5 incompatible and stale v7 receipts stay independently labeled per screen");
            Console.WriteLine("PASS: mixed-schema and stale reconnect receipts are labeled separately per screen.");

            PickBanjianMode(view, "需班级口令");
            Volatile.Write(ref phase, (int)PolicyRecoveryPhase.CapabilityUnavailable);
            Click(preview);
            await Until(() => publish.IsEffectivelyVisible, "approved preview available before capability change", ct);
            Control<CheckBox>(view, "Confirmed").IsChecked = true;
            Click(publish);
            await Until(() => Status().Contains("新版安全策略", StringComparison.Ordinal) && preview.IsEffectivelyEnabled,
                "definitive capability rejection returned to the editor", ct);
            Require(writes.Count == 2 && lookups.Count == 3 && !read.IsEffectivelyVisible && !retry.IsEffectivelyVisible &&
                Control<ComboBox>(view, "StudyBanjianMode").SelectedItem?.ToString() == "需班级口令",
                "the rejected request does not suggest replay and retains the reviewed local draft");
            Console.WriteLine("PASS: explicit capability rejection keeps the draft without suggesting replay.");

            Volatile.Write(ref phase, (int)PolicyRecoveryPhase.NewTerm);
            Click(preview);
            await Until(() => Volatile.Read(ref catalogs) == 2 && refresh.IsEffectivelyEnabled, "changed term reloads the scope catalog", ct);
            Require(targets.SelectedItem is null && TryScope(view) is null && !publish.IsEffectivelyVisible && writes.Count == 2,
                "the invalid term's draft cannot be published or carried into the new term");
            await SelectScope(nextTerm);
            Require(Control<ComboBox>(view, "StudyBanjianMode").SelectedItem?.ToString() == "免密打开", "new term uses its own saved rule");
            Console.WriteLine("PASS: term change invalidates preview and requires explicit selection of a fresh scope.");

            PickBanjianMode(view, "禁止打开");
            Volatile.Write(ref phase, (int)PolicyRecoveryPhase.RemovedScope);
            Click(preview);
            await Until(() => publish.IsEffectivelyVisible, "new-term publish preview ready", ct);
            Control<CheckBox>(view, "Confirmed").IsChecked = true;
            Click(publish);
            await Until(() => Volatile.Read(ref catalogs) == 3 && refresh.IsEffectivelyEnabled, "removed scope reloads after definitive rejection", ct);
            Require(targets.Items.Count == 1 && targets.Items.Single()?.ToString() == "其他年级 · G2" && targets.SelectedItem is null &&
                TryScope(view) is null && !read.IsEffectivelyVisible && writes.Count == 3 && lookups.Count == 3,
                "a definite original rejection must not move the old rules or invent a pending receipt");
            Console.WriteLine("PASS: a removed scope during publish reloads valid choices without publishing elsewhere.");
        }
        finally
        {
            releaseIdentity.TrySetResult();
            releasePreview.TrySetResult();
            type.GetMethod("End", internalMethod)!.Invoke(view, null);
            window.Close();
        }

        static IResult Data(HttpContext context, object data) => Results.Json(new
        {
            protocolVersion = "0.16", requestId = context.Request.Headers["X-Request-Id"].ToString(), serverTime = DateTimeOffset.UtcNow, data
        });
        static IResult Failure(HttpContext context, int status, string code) => Results.Json(new
        {
            protocolVersion = "0.16", requestId = context.Request.Headers["X-Request-Id"].ToString(), serverTime = DateTimeOffset.UtcNow, error = new { code }
        }, statusCode: status);
    }
}
