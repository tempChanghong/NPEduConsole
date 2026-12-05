using System.Reflection;
using System.Text.Json;
using System.Text.RegularExpressions;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.ApplicationLifetimes;
using Avalonia.Headless;
using Avalonia.Interactivity;
using Avalonia.Media.Imaging;
using Avalonia.Skia;
using Avalonia.Threading;
using Avalonia.VisualTree;
using NPEduConsole.App;
using NPEduConsole.Core;

internal static partial class Program
{
    private static readonly JsonSerializerOptions Json = new(JsonSerializerDefaults.Web) { WriteIndented = true };
    private static readonly ClassroomActionRule Verify = new("VERIFY", "CLASS_PASSWORD");
    private static readonly ClassroomActionRule Deny = new("DENY", null);

    private sealed record Room(string ClassId, string Name, string Code, string BindingId, string ScreenName, string? DeviceId);
    private sealed record Rooms(Room Target, Room Neighbor);
    private sealed record Fixture(bool Isolated, string Origin, string SchoolCode, string Username, string Password, string SchoolId,
        string TermId, string GradeId, Rooms Classes);
    private sealed record Publication(Guid RequestId, long Revision);
    private sealed record Checkpoint(string Mode, string Rule, string ClassId, string BindingId, string DeviceId, Guid RequestId,
        long PublishedRevision, long RequiredRevision, string PolicyId, int SchemaVersion);
    private sealed record AppliedEvidence(Checkpoint Expected, ClassroomActionDeviceReceipt Observed, DateTimeOffset? ObservedAt,
        string CurrentScreenText);

    [STAThread]
    private static int Main(string[] args)
    {
        if (args is ["--verify-policy-recovery"]) return CheckPolicyRecovery();
        if (args.Length != 2 && args is not [_, _, "--native" or "--review-neighbor" or "--verify-policy-projection" or "--verify-capability-handshake"])
            throw new ArgumentException("Usage: <isolated console fixture.json> <shared evidence directory> [--native|--review-neighbor|--verify-policy-projection|--verify-capability-handshake]");
        var config = JsonSerializer.Deserialize<Fixture>(File.ReadAllText(args[0]), Json)
            ?? throw new InvalidDataException("Missing isolated fixture.");
        Require(config.Isolated && Uri.TryCreate(config.Origin, UriKind.Absolute, out var origin) && origin.IsLoopback &&
            origin.UserInfo.Length == 0 && config.Classes.Target.ClassId != config.Classes.Neighbor.ClassId &&
            config.Classes.Target.BindingId != config.Classes.Neighbor.BindingId, "Use a disposable fixture on loopback.");
        string evidence = Path.GetFullPath(args[1]);
        Directory.CreateDirectory(evidence);
        if (args is [_, _, "--verify-policy-projection"])
        {
            VerifyPolicyProjectionAsync(config, evidence).GetAwaiter().GetResult();
            return 0;
        }
        if (args is [_, _, "--verify-capability-handshake"])
        {
            VerifyCapabilityHandshakeAsync(config, evidence).GetAwaiter().GetResult();
            return 0;
        }
        bool reviewNeighbor = args is [_, _, "--review-neighbor"];
        Require(reviewNeighbor || !File.Exists(Path.Combine(evidence, "setup-scheduled.json")),
            "Use a fresh evidence directory for each run.");

        var app = AppBuilder.Configure<ConsoleApplication>();
        app = args is [_, _, "--native"] ? app.UsePlatformDetect() : app.UseSkia()
            .UseHeadless(new AvaloniaHeadlessPlatformOptions { UseHeadlessDrawing = false });
        return app.AfterSetup(builder => Dispatcher.UIThread.Post(() => { _ = RunAsync(config, evidence, reviewNeighbor); }))
            .StartWithClassicDesktopLifetime([]);
    }

    private static async Task VerifyCapabilityHandshakeAsync(Fixture config, string evidence)
    {
        using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(20));
        var ct = timeout.Token;
        using var client = new ConsoleClient(config.Origin);
        await client.LoginAsync(config.SchoolCode, config.Username, config.Password, ct);
        var catalog = await client.GetClassroomActionCatalogAsync(config.SchoolId, ct);
        Require(catalog.SupportsStudyBanjianPolicy && catalog.SupportsManagedUninstallPolicy,
            "capability handshake test requires an updated isolated KV");
        var target = new ClassroomActionTarget(config.TermId, "CLASS", config.Classes.Neighbor.ClassId);
        var initial = await client.GetClassroomActionScopeAsync(config.SchoolId, target, ct);
        Require(initial.SavedClassActionOverrides is null && initial.SavedActions is null,
            "capability handshake test requires a fresh disposable class");
        var restrict = new ClassroomActionChange(target.TermId, target.ScopeKind, target.ScopeId, "SET_POLICY", null, null, null,
            ClassActionOverrides: new(null, null, null, OpenStudyBanjian: new(Deny)), IncludeStudyBanjianPolicy: true);
        var visible = await client.PreviewClassroomActionAsync(config.SchoolId, restrict, ct);
        var applied = await client.ApplyClassroomActionAsync(config.SchoolId, restrict, visible.Version, Guid.NewGuid(), ct);

        // Draft shape captured when the catalog still came from a version without Banjian support.
        var olderEdit = restrict with { IncludeStudyBanjianPolicy = false, IncludeManagedUninstallPolicy = true,
            ClassActionOverrides = new(null, new(new("ALLOW", null)), null) };
        await RejectUnknownPolicyAsync(() => client.PreviewClassroomActionAsync(config.SchoolId, olderEdit, ct), "preview");
        await RejectUnknownPolicyAsync(() => client.ApplyClassroomActionAsync(config.SchoolId, olderEdit, visible.Version, Guid.NewGuid(), ct), "apply");
        var unchanged = await client.GetClassroomActionScopeAsync(config.SchoolId, target, ct);
        Require(unchanged.Rooms.Single().Before.RequiredRevision == applied.Revision &&
            unchanged.SavedClassActionOverrides is { ExitBackground: null, OpenStudyBanjian.Rule.Mode: "DENY" },
            "rejected capability skew retains the existing Banjian restriction");

        var reviewed = olderEdit with { IncludeStudyBanjianPolicy = true,
            ClassActionOverrides = olderEdit.ClassActionOverrides! with { OpenStudyBanjian = new(Deny) } };
        var review = await client.PreviewClassroomActionAsync(config.SchoolId, reviewed, ct);
        Require(review.Rooms.Single().After.Actions?.OpenStudyBanjian == Deny,
            "with confirmed support preview keeps the Banjian restriction while changing the other action");
        var later = await client.ApplyClassroomActionAsync(config.SchoolId, reviewed, review.Version, Guid.NewGuid(), ct);
        Require(later.Revision == applied.Revision + 1, "blocked capability-skew writes must not advance the revision");

        var compatible = olderEdit with { ScopeId = config.Classes.Target.ClassId };
        var compatibilityPreview = await client.PreviewClassroomActionAsync(config.SchoolId, compatible, ct);
        Require(compatibilityPreview.CanApply, "an older catalogue can still edit a class without an unavailable policy field");
        Write(evidence, "capability-handshake", new { restrictedRevision = applied.Revision, reviewedRevision = later.Revision,
            mismatchedPreview = "REJECTED", mismatchedWrite = "REJECTED", otherClassPreview = "AVAILABLE" });
        Console.WriteLine("PASS: captured draft capability and wire schema agree, preserving unavailable Banjian settings during version skew.");

        static async Task RejectUnknownPolicyAsync(Func<Task> action, string stage)
        {
            try { await action(); }
            catch (ConsoleApiException error) when (error is { StatusCode: 409, Code: "ACTION_POLICY_CLIENT_UPGRADE_REQUIRED" }) { return; }
            throw new InvalidDataException($"A draft that cannot represent an existing Banjian policy was accepted at {stage}.");
        }
    }

    private static async Task VerifyPolicyProjectionAsync(Fixture config, string evidence)
    {
        using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(20));
        var ct = timeout.Token;
        using var client = new ConsoleClient(config.Origin);
        await client.LoginAsync(config.SchoolCode, config.Username, config.Password, ct);
        var catalog = await client.GetClassroomActionCatalogAsync(config.SchoolId, ct);
        Require(catalog.SupportsStudyBanjianPolicy && catalog.SupportsManagedUninstallPolicy,
            "projection test requires the study Banjian and managed uninstall schema");
        var target = new ClassroomActionTarget(config.TermId, "CLASS", config.Classes.Neighbor.ClassId);
        var existing = await client.GetClassroomActionScopeAsync(config.SchoolId, target, ct);
        Require(existing.SavedActions is null && existing.SavedClassActionOverrides is null && existing.InheritedGradeActions is null,
            "projection test requires a fresh disposable fixture");
        var keepLegacyAndUninstall = new ClassroomActionOverrides(null, null, new(null), UninstallTools: new(Deny));
        var restrict = new ClassroomActionChange(target.TermId, target.ScopeKind, target.ScopeId, "SET_POLICY", null, null, null,
            ClassActionOverrides: keepLegacyAndUninstall with { OpenStudyBanjian = new(Deny) }, IncludeStudyBanjianPolicy: true);
        var restrictedPreview = await client.PreviewClassroomActionAsync(config.SchoolId, restrict, ct);
        Require(restrictedPreview.CanApply && restrictedPreview.Rooms.Single().After.MinimumReceiptSchema == 7,
            "a Banjian override requires schema 7");
        var restricted = await client.ApplyClassroomActionAsync(config.SchoolId, restrict, restrictedPreview.Version, Guid.NewGuid(), ct);

        var restore = restrict with { ClassActionOverrides = keepLegacyAndUninstall };
        var restoredPreview = await client.PreviewClassroomActionAsync(config.SchoolId, restore, ct);
        Require(restoredPreview.CanApply && restoredPreview.Rooms.Single().After.MinimumReceiptSchema == 3,
            "restoring Banjian inheritance keeps the explicit legacy classroom-mode policy at schema 3");
        var requestId = Guid.NewGuid();
        var restored = await client.ApplyClassroomActionAsync(config.SchoolId, restore, restoredPreview.Version, requestId, ct);
        Require(await client.ReadClassroomActionReceiptAsync(config.SchoolId, restore, requestId, ct) == restored,
            "republishing is unnecessary after the original receipt is found");
        var scope = await client.GetClassroomActionScopeAsync(config.SchoolId, target, ct);
        var effective = scope.Rooms.Single().Before;
        Require(effective.MinimumReceiptSchema == 3 && effective.RequiredRevision == restored.Revision &&
            effective.Actions is { SwitchClassroomMode: null, UninstallTools: { Mode: "DENY" }, OpenStudyBanjian: null } &&
            effective.ActionOrigins is { SwitchClassroomMode: "CLASS", OpenStudyBanjian: "LEGACY" },
            "re-reading the scope retains the unrelated policy and the exact restored revision");
        var uninstallOnly = restore with { ClassActionOverrides = keepLegacyAndUninstall with { SwitchClassroomMode = null } };
        var uninstallPreview = await client.PreviewClassroomActionAsync(config.SchoolId, uninstallOnly, ct);
        Require(uninstallPreview.Rooms.Single().After.MinimumReceiptSchema == 1,
            "online uninstall alone still has no effect on the device receipt schema");
        Write(evidence, "policy-projection", new { restricted = restricted.Revision, restored = restored.Revision,
            effective.MinimumReceiptSchema, effective.RequiredRevision, uninstallOnlySchema = 1 });
        Console.WriteLine("PASS: schema 7 Banjian restriction and schema 3 inherited recovery coexist with legacy classroom-mode overrides and online uninstall.");
    }

    private static async Task RunAsync(Fixture config, string evidence, bool reviewNeighbor)
    {
        var desktop = (IClassicDesktopStyleApplicationLifetime)Application.Current!.ApplicationLifetime!;
        var main = (MainWindow)desktop.MainWindow!;
        try
        {
            main.Width = 1160;
            main.Height = 780;
            Find<TextBox>(main, "ServerAddress").Text = config.Origin;
            Find<TextBox>(main, "SchoolCode").Text = config.SchoolCode;
            Find<TextBox>(main, "Username").Text = config.Username;
            Find<TextBox>(main, "Password").Text = config.Password;
            Click(Find<Button>(main, "LoginButton"));
            var schools = Find<ComboBox>(main, "SchoolPicker");
            await Until(() => schools.Items.OfType<School>().Any(school => school.Id == config.SchoolId), "school authorized");
            schools.SelectedItem = schools.Items.OfType<School>().Single(school => school.Id == config.SchoolId);
            var devices = Find<Button>(main, "OpenDeviceDirectoryButton");
            await Until(() => devices.IsEffectivelyVisible && devices.IsEffectivelyEnabled, "normal device directory visible");
            Click(devices);
            var directory = Find<SchoolDeviceDirectoryView>(main, "DeviceDirectory");
            await OpenPolicyFromDirectoryAsync(directory);
            await Until(() => main.GetVisualDescendants().OfType<ClassroomActionPolicyView>().Count(view => view.IsEffectivelyVisible) == 1,
                "classroom action policy visible in Console");
            var view = main.GetVisualDescendants().OfType<ClassroomActionPolicyView>().Single(item => item.IsEffectivelyVisible);
            if (reviewNeighbor)
            {
                await ReviewNeighborAsync(view, main, config, evidence);
                desktop.Shutdown(0);
                return;
            }
            AppliedEvidence[] receipts = new AppliedEvidence[2];

            var original = await ChooseScopeAsync(view, config, "GRADE", config.GradeId);
            Require(original.Rooms.Length == 2 &&
                original.Rooms.Select(room => room.Id).ToHashSet().SetEquals([config.Classes.Target.ClassId, config.Classes.Neighbor.ClassId]) &&
                original.Rooms.All(room => room.PasswordConfigured), "fixture grade with two classes and both class passwords");
            Publication gradePublication;
            string gradeMarker = Path.Combine(evidence, "grade-published.json");
            if (File.Exists(gradeMarker))
            {
                gradePublication = JsonSerializer.Deserialize<Publication>(File.ReadAllText(gradeMarker), Json)
                    ?? throw new InvalidDataException("Invalid previous grade publication evidence.");
                Require(original.SavedActions?.OpenStudyBanjian == Verify && original.Rooms.All(room =>
                    room.Before.RequiredRevision == gradePublication.Revision && room.Before.ActionOrigins?.OpenStudyBanjian == "GRADE" ||
                    room.Id == config.Classes.Target.ClassId && room.Before.RequiredRevision > gradePublication.Revision &&
                    room.Before.Actions?.OpenStudyBanjian == Deny && room.Before.ActionOrigins?.OpenStudyBanjian == "CLASS"),
                    "the previous Console grade publication still applies");
            }
            else
            {
                Require(original.SavedActions?.OpenStudyBanjian is null, "fresh fixture has no Banjian grade policy");
                PickBanjianMode(view, "需班级口令");
                var grade = await PreviewAsync(view, expectedClasses: 2);
                Require(grade.Rooms.All(room => room.After.Actions?.OpenStudyBanjian == Verify &&
                    room.After.ActionOrigins?.OpenStudyBanjian == "GRADE"), "both grade classes inherit password");
                foreach (var room in grade.Rooms) AssertUnchangedActions(room);
                await Capture(main, evidence, "01-grade-preview-1160");
                gradePublication = await PublishAsync(view);
                Write(evidence, "grade-published", gradePublication);
            }

            main.Width = 840;
            main.Height = 600;
            await Dispatcher.UIThread.InvokeAsync(() => { }, DispatcherPriority.Background);
            Room target = config.Classes.Target;
            for (int index = 0; index < receipts.Length; index++)
            {
                var (mode, rule, modeLabel) = index == 0 ? ("scheduled", Verify, "需班级口令") : ("manual", Deny, "禁止打开");
                var activeScope = await ChooseScopeAsync(view, config, "CLASS", target.ClassId);
                if (target.DeviceId is null) target = await WaitForPairedTargetAsync(view, target, activeScope);
                Require(activeScope.ScopeId == target.ClassId, "same target class reopened");
                PickByLabel(Control<ComboBox>(view, "StudyBanjianSource"), "本班自定");
                PickBanjianMode(view, "免密打开");
                var allow = await PreviewAsync(view, expectedClasses: 1);
                var allowRoom = allow.Rooms.Single();
                Require(allowRoom.Id == target.ClassId &&
                    allowRoom.After.Actions?.OpenStudyBanjian is null or { Mode: "ALLOW" } &&
                    allowRoom.After.ActionOrigins?.OpenStudyBanjian == "CLASS", "class override permits while sibling follows grade");
                AssertUnchangedActions(allowRoom);
                await Capture(main, evidence, $"{mode}-allow-override-preview-840");
                var allowPublication = await PublishAsync(view);
                Write(evidence, $"setup-{mode}", CheckpointFor(mode, "ALLOW", target, allowPublication, Scope(view)));

                await AwaitMarker(evidence, $"offline-{mode}");
                await ShowEditorAsync(view);
                PickBanjianMode(view, modeLabel);
                var restrictive = await PreviewAsync(view, expectedClasses: 1);
                var restrictRoom = restrictive.Rooms.Single();
                Require(restrictRoom.Id == target.ClassId &&
                    restrictRoom.After.Actions?.OpenStudyBanjian == rule && restrictRoom.After.ActionOrigins?.OpenStudyBanjian == "CLASS" &&
                    restrictRoom.After.MinimumReceiptSchema == 7, $"preview only the target class for {mode}");
                AssertUnchangedActions(restrictRoom);
                await Capture(main, evidence, $"{mode}-strict-preview-840");
                var published = await PublishAsync(view);
                var waiting = Scope(view);
                var expected = CheckpointFor(mode, rule.Mode, target, published, waiting);
                Require(!Applied(waiting, expected) && ScreenUi(view, target).Contains("等待同步", StringComparison.Ordinal),
                    $"UI shows device waiting while isolated Host is offline ({mode})");
                await ShowEvidenceAsync(view);
                await Capture(main, evidence, $"{mode}-waiting-840");
                Write(evidence, $"published-{mode}", expected);

                await AwaitMarker(evidence, $"received-{mode}");
                await RefreshUntilAppliedAsync(view, expected, target);
                await ShowEvidenceAsync(view);
                await Capture(main, evidence, $"{mode}-applied-840");
                var checkedScope = Scope(view);
                var checkedDevice = checkedScope.Screens.Single(screen => screen.ClassId == expected.ClassId && screen.BindingId == expected.BindingId);
                var proof = new AppliedEvidence(expected, checkedDevice.Observed!, checkedDevice.ObservedAt, ScreenUi(view, target));
                Write(evidence, $"receipt-{mode}", proof);
                receipts[index] = proof;

                var sibling = config.Classes.Neighbor;
                var siblingScope = await ChooseScopeAsync(view, config, "CLASS", sibling.ClassId);
                Require(siblingScope.Rooms is [var siblingRoom] && siblingRoom.Before.Actions?.OpenStudyBanjian == Verify &&
                    siblingRoom.Before.ActionOrigins?.OpenStudyBanjian == "GRADE" &&
                    siblingRoom.Before.RequiredRevision == gradePublication.Revision &&
                    siblingScope.Screens.All(screen => screen.BindingId != target.BindingId),
                    $"neighbor remains inherited at the original grade revision ({mode})");
                Write(evidence, $"neighbor-{mode}", new { sibling.ClassId, sibling.BindingId, Rule = "VERIFY", Origin = "GRADE",
                    RequiredRevision = gradePublication.Revision });
            }

            Write(evidence, "console-result", new { gradePublication, receipts });
            desktop.Shutdown(0);
        }
        catch (Exception error)
        {
            File.WriteAllText(Path.Combine(evidence, "console-error.txt"), error.ToString());
            try { await Capture(main, evidence, "console-error"); }
            catch (Exception) { /* Keep the original failure and nonzero exit. */ }
            Console.Error.WriteLine(error.Message);
            desktop.Shutdown(1);
        }
    }

    private static async Task ReviewNeighborAsync(ClassroomActionPolicyView view, Window main, Fixture config, string evidence)
    {
        var grade = JsonSerializer.Deserialize<Publication>(File.ReadAllText(Path.Combine(evidence, "grade-published.json")), Json)
            ?? throw new InvalidDataException("Missing grade publication.");
        var neighbor = config.Classes.Neighbor;
        main.Width = 840;
        main.Height = 600;
        await Dispatcher.UIThread.InvokeAsync(() => { }, DispatcherPriority.Background);
        var scope = await ChooseScopeAsync(view, config, "CLASS", neighbor.ClassId);
        var policy = scope.Rooms.Single(room => room.Id == neighbor.ClassId).Before;
        Require(policy.RequiredRevision == grade.Revision && policy.MinimumReceiptSchema == 7 &&
            policy.Actions?.OpenStudyBanjian == Verify && policy.ActionOrigins?.OpenStudyBanjian == "GRADE" &&
            neighbor.DeviceId is not null, "the control class still inherits its original grade rule");
        var proof = new Checkpoint("neighbor", "VERIFY", neighbor.ClassId, neighbor.BindingId, neighbor.DeviceId!,
            grade.RequestId, grade.Revision, policy.RequiredRevision, policy.PolicyId, 7);
        await RefreshUntilAppliedAsync(view, proof, neighbor);
        await ShowEvidenceAsync(view);
        var observed = Scope(view).Screens.Single(screen => screen.ClassId == neighbor.ClassId && screen.BindingId == neighbor.BindingId);
        await Capture(main, evidence, "neighbor-applied-840");
        Write(evidence, "neighbor-observed", new AppliedEvidence(proof, observed.Observed!, observed.ObservedAt, ScreenUi(view, neighbor)));
    }

    private static async Task OpenPolicyFromDirectoryAsync(SchoolDeviceDirectoryView directory)
    {
        var action = directory.FindControl<Button>("DeviceActionPolicyButton");
        if (action is { IsEffectivelyVisible: true })
        {
            await Until(() => action.IsEffectivelyEnabled, "policy entry enabled");
            Click(action);
            return;
        }
        // The current directory groups management actions under a flyout.
        var menu = directory.GetVisualDescendants().OfType<Button>().Single(button => button.Flyout is Flyout pane &&
            pane.Content is Control content &&
            content.FindControl<Button>("DeviceActionPolicyButton") is not null);
        var flyout = (Flyout)menu.Flyout!;
        await Until(() => menu.IsEffectivelyEnabled, "management menu enabled");
        flyout.ShowAt(menu);
        Click(Find<Button>((Control)flyout.Content!, "DeviceActionPolicyButton"));
    }

    private static async Task<ClassroomActionScope> ChooseScopeAsync(ClassroomActionPolicyView view, Fixture config, string kind, string id)
    {
        await ShowEditorAsync(view);
        Control<ComboBox>(view, "Kind").SelectedIndex = kind == "GRADE" ? 0 : 1;
        var target = Control<ComboBox>(view, "Target");
        await Until(() => target.Items.Any(item => ChoiceId(item) == id), "choose exact grade or classroom " + kind);
        target.SelectedItem = target.Items.Single(item => ChoiceId(item) == id);
        await Until(() => Control<Button>(view, "Load").IsEffectivelyEnabled, "read scope available");
        Click(Control<Button>(view, "Load"));
        await Until(() => TryScope(view) is { } scope && scope.TermId == config.TermId && scope.ScopeKind == kind && scope.ScopeId == id &&
            Control<Button>(view, "SavePreview").IsEffectivelyEnabled, "read exact active term, scope and editor");
        return Scope(view);
    }

    private static async Task<ClassroomActionPreview> PreviewAsync(ClassroomActionPolicyView view, int expectedClasses)
    {
        Click(Control<Button>(view, "SavePreview"));
        await Until(() => Private<ClassroomActionPreview>(view, "_preview") is not null, "load real KV preview");
        var preview = Private<ClassroomActionPreview>(view, "_preview")!;
        Require(preview.CanApply && preview.Rooms.Length == expectedClasses && preview.Issues.Length == 0 &&
            Control<TextBlock>(view, "ReviewSummary").Text?.Contains($"{expectedClasses} 个班", StringComparison.Ordinal) == true,
            $"preview matches the {expectedClasses} intended class scopes");
        await Until(() => Control<ListBox>(view, "ReviewRows").IsEffectivelyVisible, "preview rows visible");
        return preview;
    }

    private static async Task<Publication> PublishAsync(ClassroomActionPolicyView view)
    {
        var confirm = Control<CheckBox>(view, "Confirmed");
        var apply = Control<Button>(view, "Apply");
        await Until(() => confirm.IsEffectivelyVisible && apply.IsEffectivelyVisible, "publication confirmation visible");
        Require(!apply.IsEffectivelyEnabled, "publication requires explicit confirmation");
        confirm.IsChecked = true;
        await Until(() => apply.IsEffectivelyEnabled, "publication action confirms scope");
        Click(apply);
        var status = Control<TextBlock>(view, "Status");
        await Until(() => status.Text?.Contains("本人已发布", StringComparison.Ordinal) == true, "KV publication response via Console");
        var result = PublicationPattern().Match(status.Text!);
        Require(result.Success, "actual operator publication includes revision and request ID");
        return new(Guid.Parse(result.Groups[2].Value), long.Parse(result.Groups[1].Value, System.Globalization.CultureInfo.InvariantCulture));
    }

    private static async Task RefreshUntilAppliedAsync(ClassroomActionPolicyView view, Checkpoint expected, Room target)
    {
        await ShowEvidenceAsync(view);
        using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(90));
        while (!Applied(Scope(view), expected))
        {
            await Until(() => Control<Button>(view, "Refresh").IsEffectivelyEnabled, "refresh scope and receipts", timeout.Token);
            Click(Control<Button>(view, "Refresh"));
            await Until(() => TryScope(view) is { } current && current.Screens.Any(screen => screen.BindingId == expected.BindingId) &&
                Control<Button>(view, "Refresh").IsEffectivelyEnabled, "refreshed target receipt", timeout.Token);
            await Task.Delay(750, timeout.Token);
        }
        Require(ScreenUi(view, target).Contains("设备已应用策略", StringComparison.Ordinal), "same screen appears applied in real Console UI");
    }

    private static bool Applied(ClassroomActionScope scope, Checkpoint checkpoint)
    {
        var screen = scope.Screens.Single(screen => screen.ClassId == checkpoint.ClassId && screen.BindingId == checkpoint.BindingId);
        return screen.ObservationCurrent && screen.DeviceId == checkpoint.DeviceId &&
            screen.Observed is { Error: null } observed && observed.SchemaVersion == checkpoint.SchemaVersion &&
            observed.PolicyId == checkpoint.PolicyId && observed.Revision >= checkpoint.RequiredRevision;
    }

    private static async Task<Room> WaitForPairedTargetAsync(ClassroomActionPolicyView view, Room target, ClassroomActionScope scope)
    {
        using var timeout = new CancellationTokenSource(TimeSpan.FromMinutes(6));
        while (SelectScreen(scope).DeviceId is null)
        {
            await Task.Delay(2200, timeout.Token);
            var refresh = Control<Button>(view, "Refresh");
            await Until(() => refresh.IsEffectivelyEnabled && refresh.IsEffectivelyVisible, "read enrolled target", timeout.Token);
            Click(refresh);
            await Until(() => TryScope(view) is { } current && current.ScopeId == target.ClassId && refresh.IsEffectivelyEnabled,
                "refresh enrolled target", timeout.Token);
            scope = Scope(view);
        }
        return target with { DeviceId = SelectScreen(scope).DeviceId };

        ClassroomActionScreen SelectScreen(ClassroomActionScope current) =>
            current.Screens.Single(screen => screen.ClassId == target.ClassId && screen.BindingId == target.BindingId);
    }

    private static Checkpoint CheckpointFor(string mode, string rule, Room target, Publication publication, ClassroomActionScope scope)
    {
        var effective = scope.Rooms.Single(room => room.Id == target.ClassId).Before;
        Require(scope.ScopeId == target.ClassId && scope.Screens.Any(screen =>
            screen.ClassId == target.ClassId && screen.BindingId == target.BindingId && screen.DeviceId == target.DeviceId) &&
            effective.RequiredRevision == publication.Revision && effective.MinimumReceiptSchema == 7,
            "published classroom scope, binding, and device match exact version 7");
        return new(mode, rule, target.ClassId, target.BindingId, target.DeviceId!, publication.RequestId,
            publication.Revision, effective.RequiredRevision, effective.PolicyId, 7);
    }

    private static void AssertUnchangedActions(ClassroomActionRoom room)
    {
        static ClassroomActionRules WithoutBanjian(ClassroomEffectiveAction policy) =>
            (policy.Actions ?? new(null, null)) with { OpenStudyBanjian = null };
        Require(WithoutBanjian(room.Before) == WithoutBanjian(room.After) && room.Before.UsbCount == room.After.UsbCount,
            "all unrelated action and USB settings remain identical");
    }

    private static string ScreenUi(ClassroomActionPolicyView view, Room target) =>
        Control<ListBox>(view, "ScreenEvidence").Items.OfType<string>()
            .Single(line => line.Contains($"大屏编号 {target.BindingId}", StringComparison.Ordinal));

    private static Task ShowEditorAsync(ClassroomActionPolicyView view) => ShowPaneAsync(view, "EditorPane", "EditStepButton");
    private static Task ShowEvidenceAsync(ClassroomActionPolicyView view) => ShowPaneAsync(view, "VerifyPane", "VerifyStepButton");

    private static async Task ShowPaneAsync(ClassroomActionPolicyView view, string pane, string step)
    {
        var navigation = Find<Button>(view, step);
        if (navigation.IsEffectivelyVisible && navigation.IsEffectivelyEnabled) Click(navigation);
        await Until(() => Find<Grid>(view, pane).IsEffectivelyVisible, pane + " visible");
    }

    private static void PickBanjianMode(ClassroomActionPolicyView view, string label) =>
        PickByLabel(Control<ComboBox>(view, "StudyBanjianMode"), label);

    private static void PickByLabel(ComboBox box, string label)
    {
        Require(box.IsEffectivelyVisible && box.IsEffectivelyEnabled, "rule editor available for " + label);
        box.SelectedItem = box.Items.Single(item => item?.ToString() == label);
    }

    private static string? ChoiceId(object? choice) => choice?.GetType().GetProperty("Id")?.GetValue(choice) as string;
    private static T? Private<T>(ClassroomActionPolicyView view, string name) where T : class =>
        typeof(ClassroomActionPolicyView).GetField(name, BindingFlags.NonPublic | BindingFlags.Instance)?.GetValue(view) as T;
    private static ClassroomActionScope? TryScope(ClassroomActionPolicyView view) => Private<ClassroomActionScope>(view, "_scope");
    private static ClassroomActionScope Scope(ClassroomActionPolicyView view) => TryScope(view) ?? throw new InvalidDataException("Missing loaded scope.");

    private static T Control<T>(Control view, string suffix) where T : Control => Find<T>(view, "ActionPolicy" + suffix);
    private static T Find<T>(Control view, string name) where T : Control =>
        view.FindControl<T>(name) ?? throw new InvalidDataException("Expected Console control " + name);
    private static void Click(Button button)
    {
        Require(button.IsEffectivelyVisible && button.IsEffectivelyEnabled, "action enabled: " + button.Name);
        button.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
    }

    private static async Task Capture(Window window, string evidence, string name)
    {
        await Task.Delay(150);
        var root = (Control)window.Content!;
        using var image = new RenderTargetBitmap(new PixelSize((int)root.Bounds.Width, (int)root.Bounds.Height));
        image.Render(root);
        image.Save(Path.Combine(evidence, name + ".png"), new PngBitmapEncoderOptions());
    }

    private static Task AwaitMarker(string evidence, string name) =>
        Until(() => File.Exists(Path.Combine(evidence, name + ".json")), "VM marker " + name, timeoutSeconds: 420);

    private static void Write<T>(string evidence, string name, T value)
    {
        string path = Path.Combine(evidence, name + ".json");
        string staged = path + ".tmp";
        File.WriteAllText(staged, JsonSerializer.Serialize(value, Json));
        File.Move(staged, path, overwrite: true);
    }

    private static async Task Until(Func<bool> check, string step, CancellationToken cancellation = default, int timeoutSeconds = 25)
    {
        using var timeout = CancellationTokenSource.CreateLinkedTokenSource(cancellation);
        timeout.CancelAfter(TimeSpan.FromSeconds(timeoutSeconds));
        try { while (!check()) await Task.Delay(80, timeout.Token); }
        catch (OperationCanceledException) { throw new TimeoutException(step); }
    }

    private static void Require(bool condition, string issue)
    {
        if (!condition) throw new InvalidDataException(issue);
    }

    [GeneratedRegex(@"版本 (\d+) ·.*?回执 ([0-9a-f-]{36})", RegexOptions.CultureInvariant)]
    private static partial Regex PublicationPattern();
}
