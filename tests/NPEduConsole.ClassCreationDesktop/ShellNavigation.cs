using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.ApplicationLifetimes;
using Avalonia.Input;
using Avalonia.Styling;
using Avalonia.Threading;
using Avalonia.VisualTree;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Http;
using NPEduConsole.App;
using NPEduConsole.Core;

internal static partial class Program
{
    private sealed class FailedWorkspacePage : SchoolWorkspacePage
    {
        internal int EndCount { get; private set; }
        internal readonly Exception Failure = new InvalidOperationException("Simulated startup failure");
        internal override async Task StartAsync()
        {
            await Task.Yield();
            throw Failure;
        }

        internal override void End() => EndCount++;
    }

    private static int StartShellNavigation(string output)
    {
        Directory.CreateDirectory(output);
        using var fixture = new Fixture(navigation: true);
        return AppBuilder.Configure(() => new ConsoleApplication { LastServerFile = Path.Combine(output, "server.txt") })
            .UsePlatformDetect()
            .AfterSetup(builder => Dispatcher.UIThread.Post(() => _ = VerifyShellNavigation(fixture, output)))
            .StartWithClassicDesktopLifetime([]);
    }

    private static object[] NavigationClasses() => new[]
    {
        ("same-name-class", "高一（1）班", "G1-01", "高一"),
        ("older-class", "高一（2）班", "G1-02", "高一"),
        ("north", "实验班", "G2-N", "高二"),
        ("south", "实验班", "G2-S", "高二")
    }.Select(c => (object)new { id = c.Item1, name = c.Item2, code = c.Item3, isActive = true,
        grade = new { name = c.Item4, id = c.Item4 } }).ToArray();

    private static object[] NavigationBindings() => new[]
    {
        ("a", "same-name-class", "前排大屏"), ("b", "older-class", "教室大屏"),
        ("north-01", "north", "演示屏"), ("south-01", "south", "演示屏"), ("south-02", "south", "演示屏")
    }.Select(s => (object)new { id = s.Item1, schoolId = "main", administrativeClassId = s.Item2,
        name = s.Item3, isActive = true, npepBindingRevision = 1 }).ToArray();

    // Local read-only destinations let us verify the target IDs without issuing real changes.
    private static void MapShellNavigation(WebApplication app, Fixture fixture)
    {
        const string school = "/api/v2/admin/schools/main";
        string version = new('a', 64);
        const string subjectRoom = school + "/current-term/administrative-classes/same-name-class";
        bool openedMath = false;
        SubjectSetupRow MathRow(string state) => new("same-name-class", "高一（1）班", "math", "数学", state, "随班授课", version);
        app.MapGet(subjectRoom + "/subject-setup", () => Envelope(new SubjectSetupCatalog("main", "term-main",
            [new("same-name-class", "高一（1）班"), new("older-class", "高一（2）班")],
            [new("math", "数学", "MATH"), new("zh", "语文", "CHINESE")])));
        app.MapPost(subjectRoom + "/subject-setup/preview", () => Envelope(new SubjectSetupPreview([MathRow("ADD")])));
        app.MapPost(subjectRoom + "/subject-setup", () =>
        {
            openedMath = true;
            return Envelope(new SubjectSetupResult("APPLIED", [MathRow("ADDED")]));
        });
        app.MapGet(subjectRoom + "/teaching-assignments", () => Envelope(new TeachingCatalog("main", "term-main",
            new("same-name-class", "高一（1）班"), [new("teacher", "林老师", "lin.math")],
            openedMath ? [new("math", "数学", [new("same-name-class", "高一（1）班", [])])] : [])));
        int emptyReads = 0;
        app.MapGet("/api/v2/admin/schools/empty/teacher-accounts", () =>
            Interlocked.Increment(ref emptyReads) == 1
                ? Envelope(new TeacherAccountDirectory("empty", "LOCAL_PIN",
                    [new("local", "李老师", "li", false, null, version, [], [])], "term-empty"))
                : Results.Json(new { success = false, code = "SCHOOL_ADMIN_REQUIRED" }, statusCode: 403));
        app.MapGet(school + "/migration/readiness", () => Envelope(new SchoolTransferReadiness(
            new("main", "DEMO", "演练学校"), 1, fixture.TransferReadOnly ? "ADMIN" : "OWNER", "PIN",
            new() { ["terms"] = 2, ["workspaces"] = 17, ["students"] = 560, ["screens"] = 18, ["accounts"] = 42,
                ["publications"] = 230, ["studySettings"] = 8, ["seatVersions"] = 10, ["seatImages"] = 8 },
            new(12, 4), [], true)));
        app.MapGet("/accounts/profile", () => Envelope(new { id = "admin" }));
        app.MapGet(school + "/management-accounts", () => Envelope(new SchoolManagementDirectory("main", "admin", "ADMIN",
        [
            new("admin", "陈主任", "admin", null, "LOCAL", "ADMIN", false, DateTimeOffset.Now, DateTimeOffset.Now, "LOCAL", false, true, [new("older-class", "高一（2）班", "G1-02", "TEACHER")]),
            new("owner", "张校长", "owner", null, "LOCAL", "OWNER", false, DateTimeOffset.Now, DateTimeOffset.Now, "LOCAL", false, true, [])
        ])));
        app.MapGet(school + "/profile", () => Envelope(new SchoolProfile("main", "DEMO", "演练学校", "LOCAL_PIN",
            false, false, DateTimeOffset.UtcNow, true)));
        app.MapGet(school + "/subjects", () => Envelope(new { schoolId = "main", subjects = new SchoolSubject[]
        {
            new("math", "main", "MATH", "数学", "CORE", 1, "2026-12-18T12:00:00.000Z"),
            new("zh", "main", "CHINESE", "语文", "CORE", 2, "2026-12-18T12:00:00.000Z")
        } }));
        MapGradeStaffing(app, school);
        app.MapGet(school + "/teacher-accounts", () => Envelope(new TeacherAccountDirectory("main", "LOCAL_PIN",
        [
            new("teacher", "林老师", "lin.math", false, DateTimeOffset.Now.AddHours(-1), version,
                [new("term-main", "older-class", "高一（2）班", "ADMIN_CLASS", "math", "数学", "PRIMARY"),
                 new("term-main", "group", "数学提高班", "COURSE_GROUP", "math", "数学", "PRIMARY")],
                [new("classes", "older-class", "高一（2）班", "HEAD_TEACHER")]),
            new("chen", "陈老师", "chen", false, null, version, [], []),
            new("wang", "王老师", "wang", false, null, version, [], []),
            new("lin", "林老师", "lin.en", true, null, version, [], [])
        ], "term-main")));
        app.MapGet(school + "/current-term/staff-responsibilities/classes/older-class", () =>
        {
            var teacher = new StaffTeacher("teacher", "林老师", "lin.math", null, false);
            return Envelope(new StaffSnapshot("main", "term-main", "classes", "older-class", "高一（2）班", "高一", version,
                [teacher, new("chen", "陈老师", "chen", null, false)], [new("teacher", "HEAD_TEACHER", teacher)], []));
        });
        app.MapGet(school + "/staff-responsibility-policy", () =>
        {
            var term = new StaffReviewTerm("term-main", "2026–2027 学年第一学期", "ACTIVE", 2026, 1);
            return Envelope(new StaffPolicySnapshot("main", new(false, true, true), [term], term, version,
            [
                new("CLASS_STAFF:高一:same-name-class", "CLASS_STAFF", "WARNING", "高一（1）班尚未安排班主任",
                    "高一", "高一", "same-name-class", "高一（1）班", null, null, null, "CLASS_STAFF"),
                new("GRADE_STAFF:高二", "GRADE_STAFF", "WARNING", "高二尚未安排年级组长",
                    "高二", "高二", null, null, null, null, null, "GRADE_STAFF")
            ]));
        });
        app.MapGet("/api/v2/admin/schools/main/management-overview/current", () =>
        {
            var now = DateTimeOffset.Now;
            return Envelope(new SchoolOverview(new School("main", "演练学校"), new("term-main", "2026–2027 学年第一学期", "ACTIVE"),
                new(2, 4, 5),
                [
                    new("same-name-class", "高一（1）班", "a", "前排大屏", new("OFFLINE", now.AddHours(-3)), new("REPAIR_REQUIRED", now), Banjian: new("BOUND", null)),
                    new("older-class", "高一（2）班", "b", "教室大屏", new("ONLINE", now), new("AWAITING_PAIRING", null), NativeScreenLoginAt: now),
                    new("north", "实验班", "north-01", "演示屏", new("ONLINE", now), new("REPORTED", now), Banjian: new("CONFIGURED", null)),
                    new("south", "实验班", "south-01", "演示屏", new("ONLINE", now), new("REPORTED", now), Banjian: new("LOGIN_RECORDED", now)),
                    new("south", "实验班", "south-02", "演示屏", new("UNKNOWN", null), new("REPORTED", now))
                ],
                [
                    new("SCREEN_REPAIR_REQUIRED", "SCREEN", "ERROR", "高一（1）班的前排大屏需要重新配对", "OPEN_SCREEN_DUTY",
                        "same-name-class", "a"),
                    // Legacy KV may also send a browser alert for the same binding.
                    new("SCREEN_OFFLINE", "SCREEN", "ERROR", "高一（1）班的前排大屏已离线", "OPEN_SCREEN_DUTY",
                        "same-name-class", "a", LastReportedAt: now.AddHours(-3)),
                    new("ADMIN_CLASS_SUBJECT_WITHOUT_TEACHER", "TEACHING", "WARNING", "高一（2）班的数学课尚未安排任课教师",
                        "OPEN_TEACHING", "older-class", SubjectId: "math"),
                    new("STAFF", "RESPONSIBILITY", "WARNING", "高一年级还有班主任信息需要核对", "OPEN_STAFF_REVIEW"),
                    new("TEACHER_ACCESS_MISSING", "TEACHING", "WARNING", "高一（1）班的语文任课教师已调整，请核对原教师的访问权限",
                        "OPEN_TEACHER_ACCESS", "same-name-class", SubjectId: "chinese", AccountId: "teach"),
                    new("SCREEN_AWAITING_PAIRING", "SCREEN", "WARNING", "高一（2）班的教室大屏尚未配对", "OPEN_SCREEN", "older-class", "b")
                ], now, Metrics: new(2, 6, 3, 5, 2, 4)));
        });
        app.MapGet("/api/v2/admin/schools/main/current-term/administrative-classes/older-class/teaching-assignments",
            (string termId) => Envelope(new TeachingCatalog("main", termId, new("older-class", "高一（2）班"),
                [new("teacher", "林老师", "lin.math")], [new("math", "数学",
                    [new("older-class", "高一（2）班", []), new("same-name-class", "高一（1）班", [])])])));
        app.MapGet(school + "/current-term/course-groups/group/teaching-assignments",
            (string termId) => Envelope(new TeachingCatalog("main", termId, new("group", "数学提高班"),
                [new("teacher", "林老师", "lin.math")], [new("math", "数学",
                    [new("group", "数学提高班", [new("existing", "teacher", "林老师", "PRIMARY")])])])));
        app.MapPost(school + "/current-term/administrative-classes/older-class/teaching-assignments/preview",
            (TeachingDraft draft) => Envelope(new TeachingPreview(draft.ClassIds.Select(id =>
                new TeachingRow(id, id == "older-class" ? "高一（2）班" : "高一（1）班", "ADD", "新增主讲", version, [])).ToArray())));
        app.MapGet("/api/v2/admin/schools/main/screen-duty", (string bindingId) =>
        {
            var room = new ScreenDutyRoom("same-name-class", "高一（1）班", "A1", "高一", "term-main", "2026–2027 学年第一学期", true);
            var now = DateTimeOffset.Now;
            var detail = new ScreenDutyDetail("a", "前排大屏", "A1", true, true, true, room, "OFFLINE",
                now.AddDays(-1), now.AddHours(-3), null, 0, false, "REPORTED", now, now.AddDays(-1), []);
            return Envelope(new ScreenDutyCatalog("main", "term-main", [room], bindingId == detail.Id ? [detail] : []));
        });
        foreach (string path in new[] { "classroom-action-policy", "website-policy" })
            app.MapGet("/api/v2/npep/schools/main/" + path, (HttpRequest request) => Results.Json(new
            {
                protocolVersion = "0.16", requestId = request.Headers["X-Request-Id"].ToString(), serverTime = DateTimeOffset.UtcNow,
                data = new ClassroomActionCatalog("main", new("term-main", "秋季学期"), [new("高一", "高一", "G1"), new("高二", "高二", "G2")],
                    [new("older-class", "高一（2）班", "G1-02", "term-main", "高一"),
                     new("same-name-class", "高一（1）班", "G1-01", "term-main", "高一"),
                     new("south", "实验班", "G2-S", "term-main", "高二")])
            }));
        const string study = "/api/v2/npep/schools/main/study-settings";
        static IResult Schedule(HttpRequest request, object data) => Results.Json(new
        {
            protocolVersion = "0.10", requestId = request.Headers["X-Request-Id"].ToString(), serverTime = DateTimeOffset.UtcNow, data
        });
        app.MapGet(study, (HttpRequest request) => Schedule(request, new SchoolStudyCatalog("term-main", [new("term-main", "2026–2027 学年第一学期")],
            [new("grade", "高一")], [new("older-class", "高一（2）班", "grade")], [])));
        app.MapGet(study + "/display", (HttpRequest request, DateOnly date) => Schedule(request,
            new StudyDisplaySnapshot("main", "term-main", "older-class", date, "None", "NoPolicy", null, null, [], [])));
        foreach (var resource in new[] { "study-photos", "study-exit-events" })
            app.MapGet("/api/v2/npep/schools/main/" + resource, (HttpRequest request) => Results.Json(new
            {
                protocolVersion = "0.15", requestId = request.Headers["X-Request-Id"].ToString(), serverTime = DateTimeOffset.UtcNow,
                data = new { items = Array.Empty<object>(), cursor = (string?)null }
            }));
        app.MapGet("/api/v2/npep/schools/main/device-overview", (HttpRequest request) => Results.Json(new
        {
            protocolVersion = "0.1", requestId = request.Headers["X-Request-Id"].ToString(), serverTime = DateTimeOffset.UtcNow,
            data = new DeviceDiagnosticPage(DateTimeOffset.UtcNow, 1,
                [new("00000000-0000-0000-0000-000000000001", "main", "older-class", "screen-study", 1, false,
                    "ACTIVE", "ONLINE", DateTimeOffset.UtcNow, [], null, "教室终端", "前排大屏")], null)
        }));
        app.MapGet("/api/v2/npep/schools/main/study-sessions", (HttpRequest request) => Results.Json(new
        {
            protocolVersion = "0.17", requestId = request.Headers["X-Request-Id"].ToString(), serverTime = DateTimeOffset.UtcNow,
            data = new { items = Array.Empty<object>(), cursor = (string?)null }
        }));
        app.MapGet("/api/v2/npep/schools/main/seating", (HttpRequest request) =>
            fixture.SeatingResponse?.Task ?? Task.FromResult<IResult>(Results.Json(new
            {
                protocolVersion = "0.14", requestId = request.Headers["X-Request-Id"].ToString(), serverTime = DateTimeOffset.UtcNow,
                data = new SchoolStudySeating(new(0, null, null, null, null, false, "None", null), [], [],
                    [new("screen-study", "前排大屏", null)])
            })));
        app.MapGet(study + "/calendar", (HttpRequest request, DateOnly from) =>
        {
            var mode = new SchoolStudyDayMode(1, null, []);
            var week = Enumerable.Range(0, 7).Select(i =>
            {
                var date = from.AddDays(i);
                var start = date.ToDateTime(new TimeOnly(19, 0));
                return new SchoolStudyDay(date, new(i + 1, null, [new(start, start.AddMinutes(90))]), mode);
            }).ToArray();
            return Schedule(request, new SchoolStudyCalendar("term-main", "grade", from, 7,
                [new("older-class", "高一（2）班", "Grade", "Inherit", 1, false, week)]));
        });
    }

    private static async Task CheckSubjectPages(MainWindow main, string output)
    {
        var desktop = (IClassicDesktopStyleApplicationLifetime)Application.Current!.ApplicationLifetime!;
        void CheckHost(Control view) => Check(view.IsEffectivelyVisible && TopLevel.GetTopLevel(view) == main && desktop.Windows.Count(w => w.IsVisible) == 1,
            "subject workflow stays in the original main window");
        var width = main.Width;
        var height = main.Height;
        main.Width = 720;
        main.Height = 480;
        var origin = Find<Button>(main, "OpenSubjectSetupButton");
        Click(origin);
        var setup = await AcademicPageAsync<SubjectSetupView>(main);
        var create = Find<Button>(setup, "SubjectSetupNewSubjectButton");
        await Until(() => create.IsEffectivelyEnabled, "setup is ready");
        CheckHost(setup);
        Choice(setup, "Subject", "math").IsChecked = true;
        var failed = new FailedWorkspacePage();
        var opening = failed.ShowInShellAsync(main);
        Check(!await failed.ShowInShellAsync(main), "duplicate page open rejected during startup");
        try
        {
            await opening;
            throw new InvalidOperationException("page startup failure was swallowed");
        }
        catch (Exception error) when (error == failed.Failure) { }
        Check(failed.EndCount == 1 && failed.GetVisualParent() is null, "failed page removed exactly once");
        CheckHost(setup);
        Check(Choice(setup, "Subject", "math").IsChecked == true, "failed child preserves selection");
        await Capture(main, output, "setup-720");
        Click(create);
        var catalog = await AcademicPageAsync<SchoolSubjectCatalogView>(main);
        await Until(() => Find<Button>(catalog, "SaveSubjectButton").IsEffectivelyVisible, "new subject inside setup");
        CheckHost(catalog);
        await Capture(main, output, "new-subject-720");
        Click(Find<Button>(catalog, "CloseSubjectCatalogButton"));
        await Until(() => create.IsFocused, "focus returns to new subject");
        Check(Choice(setup, "Subject", "math").IsChecked == true, "cancel preserves selection");
        Click(Find<Button>(setup, "SubjectSetupCloseButton"));
        await Until(() => Find<Button>(setup, "SetupContinue").IsFocused, "safe default before discarding");
        Click(Find<Button>(setup, "SetupContinue"));
        Check(Choice(setup, "Subject", "math").IsChecked == true, "continue preserves setup");
        Click(Find<Button>(setup, "SubjectSetupCloseButton"));
        Click(Find<Button>(setup, "SetupDiscard"));
        await Until(() => origin.IsFocused, "setup returns to original class shortcut");

        Click(Find<Button>(main, "OpenTeachingButton"));
        var teaching = await AcademicPageAsync<TeachingView>(main);
        var configure = Find<Button>(teaching, "TeachingSubjectSetupButton");
        await Until(() => configure.IsEffectivelyVisible && configure.IsEffectivelyEnabled, "class without subjects");
        Click(configure);
        setup = await AcademicPageAsync<SubjectSetupView>(main);
        await Until(() => Find<Button>(setup, "SubjectSetupNewSubjectButton").IsEffectivelyEnabled, "configure from teaching");
        Choice(setup, "Subject", "math").IsChecked = true;
        Click(Find<Button>(setup, "SubjectSetupPreviewButton"));
        var save = Find<Button>(setup, "SubjectSetupApplyButton");
        await Until(() => save.IsEffectivelyEnabled, "preview before opening subject");
        Click(save);
        var next = Find<Button>(setup, "SubjectSetupTeachingButton");
        await Until(() => next.IsEffectivelyVisible && next.IsEffectivelyEnabled, "continue to teaching");
        await Capture(main, output, "subject-saved-720");
        Check(FitsBatchWindow(main, next), "teaching action remains in the viewport");
        Click(next);
        await Until(() => teaching.IsEffectivelyVisible && Find<ComboBox>(teaching, "TeachingSubjectPicker").SelectedItem
            is TeachingSubject { Id: "math" }, "same class reuses the original teaching page and selects math");
        CheckHost(teaching);
        Check(main.GetVisualDescendants().OfType<TeachingView>().Count() == 1, "no duplicate teaching editor");
        Click(Find<Button>(teaching, "CloseTeachingButton"));
        await Until(() => origin.IsEffectivelyVisible, "return to original class");
        main.Width = width;
        main.Height = height;
    }

    private static async Task CheckClassSearch(MainWindow main, string output)
    {
        var grades = Find<ComboBox>(main, "DirectoryGrade");
        var classes = Find<ListBox>(main, "ClassPicker");
        var search = Find<ShellObjectPicker>(main, "ObjectPicker");
        var box = Find<TextBox>(search, "SearchBox");
        void Enter() => box.RaiseEvent(new KeyEventArgs { RoutedEvent = InputElement.KeyDownEvent, Key = Key.Enter, Source = box });
        await Until(() => grades.ItemCount == 3 && classes.ItemCount == 4, "grade index");
        await Capture(main, output, "classes");
        grades.SelectedIndex = 1;
        await Until(() => classes.ItemCount == 2, "grade filtering");
        classes.SelectedIndex = 0;
        await Until(() => Find<Button>(main, "OpenTeachingButton").IsEffectivelyVisible, "first class selected");
        await CheckClassPolicySource(main, output, "Class", "G1-01");
        await CheckSubjectPages(main, output);
        search.Open();
        await Until(() => search.IsOpen && box.IsFocused, "open global search");
        Click(Find<Button>(search, "ScreenKind"));
        search.SearchText = "演示屏";
        await Until(() => search.Results.Count == 3, "three identically named screens");
        Check(search.Selection is null && search.Results.Select(item => item.Detail).Distinct().Count() == 3, "disambiguated bindings");
        var popup = Find<Border>(search, "PopupSurface");
        await Task.Delay(125);
        using (var image = new Avalonia.Media.Imaging.RenderTargetBitmap(new PixelSize((int)popup.Bounds.Width, (int)popup.Bounds.Height)))
        {
            image.Render(popup);
            image.Save(Path.Combine(output, "cross-search.png"), new Avalonia.Media.Imaging.PngBitmapEncoderOptions());
        }
        Enter();
        Check(search.IsOpen, "Enter cannot silently choose between identical screen names");
        search.SearchText = "G2-S south-02";
        await Until(() => search.Results.Count == 1, "binding plus class code");
        Enter();
        var back = Find<Button>(main, "ReturnToClassDirectoryButton");
        await Until(() => back.IsEffectivelyVisible && Find<TextBlock>(main, "ClassContext").Text!.Contains("south-02"), "cross-grade binding");
        await Capture(main, output, "binding");
        await CheckClassPolicySource(main, output, "Screen", "G2-S");
        Check(Find<TextBlock>(main, "ClassContext").Text!.Contains("south-02"), "policy return preserves binding");
        Click(back);
        await Until(() => grades.SelectedIndex == 1 && classes.SelectedItem is Classroom { Code: "G1-01" }, "restore grade and original class");
        main.Width = 720;
        main.Height = 450;
        await Capture(main, output, "classes-720");
        main.Width = 1160;
        main.Height = 780;
    }

    private static async Task CheckClassPolicySource(MainWindow main, string output, string source, string code)
    {
        foreach (bool security in new[] { false, true })
        {
            var shortcut = Find<Button>(main, source + (security ? "SecurityShortcut" : "WebsiteShortcut"));
            Click(shortcut);
            Control policy = security ? await AcademicPageAsync<ClassroomActionPolicyView>(main) : await AcademicPageAsync<WebsitePolicyView>(main);
            var kind = Find<ComboBox>(policy, security ? "ActionPolicyKind" : "ScopeKind");
            var choice = Find<ComboBox>(policy, security ? "ActionPolicyTarget" : "ScopeChoice");
            await Until(() => kind.SelectedIndex == 1 && choice.SelectedItem?.ToString()?.Contains(code) == true,
                "policy shortcut opens on the exact class");
            await Capture(main, output, source.ToLowerInvariant() + (security ? "-security" : "-website"));
            var exit = Find<Button>(policy, security ? "ActionPolicyClose" : "ReturnButton");
            Check(Equals(exit.Content, source == "Screen" ? "返回大屏详情" : "返回班级"), "policy return label");
            Click(exit);
            await Until(() => shortcut.IsFocused, "return from class policy");
        }
    }

    private static async Task CheckScreenSearch(MainWindow main, Fixture fixture, string output)
    {
        var directory = Find<SchoolDeviceDirectoryView>(main, "DeviceDirectory");
        var rows = Find<ListBox>(directory, "DeviceDirectoryRows");
        var query = Find<TextBox>(directory, "DeviceSearch");
        await Until(() => rows.ItemCount == 5, "complete screen directory");
        await Capture(main, output, "devices");
        var connection = Find<Button>(directory, "ConnectionShortcut");
        Click(connection);
        var connect = await AcademicPageAsync<DeviceConnectionsView>(main);
        Click(Find<Button>(connect, "ConnectionExit"));
        await Until(() => connection.IsFocused, "return from pairing");
        await ClickDeviceDirectoryAction(directory, "DeviceDiagnosticExport");
        var diagnostics = await AcademicPageAsync<DeviceDiagnosticsView>(main);
        await Until(() => Find<ListBox>(diagnostics, "DiagnosticRows").ItemCount == 1, "school device diagnostics");
        await Capture(main, output, "diagnostics");
        Click(Find<Button>(diagnostics, "DiagnosticReturn"));
        await Until(() => directory.IsEffectivelyVisible, "back from device diagnostics");
        main.Width = 720;
        main.Height = 450;
        Application.Current!.RequestedThemeVariant = ThemeVariant.Dark;
        await Capture(main, output, "devices-720");
        main.Width = 1160;
        main.Height = 780;
        Application.Current!.RequestedThemeVariant = ThemeVariant.Light;
        Click(Find<Button>(directory, "ProblemDevices"));
        Check(rows.Items.OfType<OverviewScreenItem>().Single().ScreenId == "a", "Tools re-pairing shortcut");
        Click(Find<Button>(directory, "AllDevices"));
        query.Text = "G2-S 演示屏";
        await Until(() => rows.ItemCount == 2, "device index matches class code");
        Click(Find<Button>(directory, "UnknownDevices"));
        await Until(() => rows.ItemCount == 1 && rows.ContainerFromIndex(0)?.DataContext is OverviewScreenItem { ScreenId: "south-02" },
            "unknown evidence on the second screen");
        Button Detail() => rows.ContainerFromIndex(0)!.GetVisualDescendants().OfType<Button>()
            .Single(button => button.Classes.Contains("screen-detail-entry"));
        Click(Detail());
        var back = Find<Button>(main, "ReturnToDeviceDirectoryButton");
        await Until(() => back.IsEffectivelyVisible, "screen to directory return");
        Click(back);
        await Until(() => rows.ItemCount == 1 && rows.ContainerFromIndex(0) is not null && Detail().IsFocused,
            "filtered screen and action restored");
        fixture.NewTerm = true;
        Click(Detail());
        await Until(() => Find<TextBlock>(directory, "DeviceDirectoryFeedback").Text?.Contains("已变化") == true, "term changed");
        Check(directory.IsEffectivelyVisible && !back.IsEffectivelyVisible, "same screen ID from a different term must not open");
        fixture.NewTerm = false;
    }

    private static async Task VerifyShellNavigation(Fixture fixture, string output)
    {
        var access = fixture.Access;
        var desktop = (IClassicDesktopStyleApplicationLifetime)Application.Current!.ApplicationLifetime!;
        try
        {
            var main = (MainWindow)desktop.MainWindow!;
            var windowTypes = typeof(MainWindow).Assembly.GetTypes()
                .Where(type => !type.IsAbstract && typeof(Window).IsAssignableFrom(type)).ToArray();
            Check(windowTypes.Length == 1 && windowTypes[0] == typeof(MainWindow),
                "single window type: " + string.Join(", ", windowTypes.Select(type => type.Name)));
            var extraWindows = new List<string>();
            using var observer = Window.WindowOpenedEvent.AddClassHandler<Window>((opened, _) =>
            {
                if (opened != main) extraWindows.Add(opened.GetType().Name);
            });
            Button Nav(string name) => Find<Button>(main, "Open" + name + "Button");
            var picker = Find<ComboBox>(main, "SchoolPicker");
            void Select(string id) => picker.SelectedItem = picker.Items.Cast<School>().Single(s => s.Id == id);
            Find<TextBox>(main, "ServerAddress").Text = access.Origin;
            Find<TextBox>(main, "SchoolCode").Text = access.SchoolCode;
            Find<TextBox>(main, "Username").Text = access.Username;
            Find<TextBox>(main, "Password").Text = access.Password;
            Click(Find<Button>(main, "LoginButton"));
            await Until(() => picker.ItemCount == 2, "school selection");
            Check(Nav("SchoolServerStatus").IsEffectivelyEnabled && !Nav("StudyWorkspace").IsEnabled &&
                !Nav("PeopleWorkspace").IsEnabled, "only server status is available without a school");
            Select("main");
            var overview = Find<SchoolOverviewView>(main, "SchoolOverviewWorkspace");
            var filter = Find<ComboBox>(overview, "OverviewTaskFilter");
            var queue = Find<ListBox>(overview, "OverviewTasksList");
            await Until(() => queue.ItemCount == 5, "populated overview");
            Check(!queue.Items.OfType<OverviewTaskItem>().Any(row => row.Task.Code == "SCREEN_OFFLINE") &&
                queue.Items.OfType<OverviewTaskItem>().Any(row => row.Task.Code == "SCREEN_REPAIR_REQUIRED"),
                "legacy browser alert suppressed without hiding Tools repair on the same binding");
            foreach (var (width, height, dark) in new[] { (720, 450, true), (999, 620, false), (1000, 620, true), (1160, 780, false) })
            {
                Application.Current!.RequestedThemeVariant = dark ? ThemeVariant.Dark : ThemeVariant.Light;
                main.Width = width;
                main.Height = height;
                await Capture(main, output, "overview-" + width);
                var termTitle = Find<TextBlock>(main, "ShellTermName");
                Check(termTitle.Text?.Contains("第一学期") == true && !termTitle.TextLayout.TextLines.Any(line => line.HasCollapsed),
                    "term visible without truncation at " + width);
                var entries = new[] { "SchoolOverview", "ClassWorkspace", "DeviceDirectory", "StudyWorkspace", "PeopleWorkspace", "SchoolAudit" }.Select(Nav).ToArray();
                Check(entries.All(button => button.IsEffectivelyVisible && button.IsEffectivelyEnabled &&
                    button.TranslatePoint(default, main) is { } p && p.Y >= 0 && p.Y + button.Bounds.Height <= main.Bounds.Height),
                    "all six sections fit at " + width);
                Check(entries.Count(button => button.Classes.Contains("current")) == 1, "one current section");
                var academic = Find<Button>(overview, "OverviewAcademicButton");
                var devices = Find<Button>(overview, "OverviewDeviceButton");
                Check(academic.Bounds.Width > 0 && Math.Abs(academic.Bounds.Width - devices.Bounds.Width) <= 1, "equal directory entries");
            }
            var shell = Find<Grid>(main, "Workspace");
            var toggle = Find<Button>(main, "ToggleNavigation");
            var grade = Find<ComboBox>(overview, "GradeScope");
            var matrix = Find<ItemsControl>(overview, "OverviewClassLinks");
            Check(Text(overview, "DutyValue") == "2 / 5" && Text(overview, "ScreensValue") == "5" &&
                Text(overview, "ClassesValue") == "4" && Text(overview, "TeachersValue") == "6",
                "current term metrics keep Banjian and Tools counts distinct");
            await Until(() => grade.ItemCount == 3 && matrix.ItemCount == 4, "all grades populated");
            grade.SelectedItem = grade.Items.Cast<object>().Single(item => item.ToString() == "高二");
            await Until(() => matrix.ItemCount == 2 && matrix.Items.Cast<Classroom>().All(room => room.GradeName == "高二"),
                "grade narrows the class matrix without changing the school queue");
            var themeButton = Find<Button>(main, "ThemeButton");
            themeButton.Flyout!.ShowAt(themeButton);
            Click(Find<RadioButton>(main, "ThemeDark"));
            await Until(() => main.ActualThemeVariant == ThemeVariant.Dark, "dark appearance selected from shell");
            await Capture(main, output, "overview-grade-dark");
            Click(toggle);
            await Until(() => !shell.Classes.Contains("rail") && shell.ColumnDefinitions[0].ActualWidth >= 180, "open navigation");
            await Capture(main, output, "overview-expanded");
            main.Width = 840;
            await Until(() => shell.Classes.Contains("rail") && !toggle.IsEffectivelyVisible, "force compact navigation");
            main.Width = 1160;
            await Until(() => !shell.Classes.Contains("rail") && toggle.IsEffectivelyVisible, "restore navigation choice");
            Click(toggle);
            Check(shell.Classes.Contains("rail") && queue.ItemCount == 5, "collapse without changing scope");
            Button? MatrixTarget() => matrix.GetVisualDescendants().OfType<Button>().SingleOrDefault(b => b.Tag is Classroom { Id: "south" });
            await Until(() => MatrixTarget() is not null, "resolve second same-name class");
            Click(MatrixTarget()!);
            await Until(() => Find<ListBox>(main, "ClassPicker").SelectedItem is Classroom { Id: "south" } &&
                Find<Button>(main, "ReturnToSchoolOverviewButton").IsEffectivelyVisible, "open exact class from matrix");
            Click(Find<Button>(main, "ReturnToSchoolOverviewButton"));
            await Until(() => MatrixTarget()?.IsFocused == true && matrix.ItemCount == 2, "restore grade and matrix focus");
            grade.SelectedIndex = 0;
            themeButton.Flyout.ShowAt(themeButton);
            Click(Find<RadioButton>(main, "ThemeLight"));
            await Until(() => main.ActualThemeVariant == ThemeVariant.Light && matrix.ItemCount == 4, "restore overview");
            var originalRooms = matrix.Items.Cast<Classroom>().ToArray();
            var largeGrade = Enumerable.Range(1, 12).Select(i => new Classroom($"extra-{i}", $"测试班 {i}", "高三", [])
                { GradeId = "extra-grade", TermId = "term-main" }).ToArray();
            overview.SetClassLinks([..originalRooms, ..largeGrade]);
            grade.SelectedItem = grade.Items.Cast<object>().Single(item => item.ToString() == "高三");
            var nextRooms = Find<Button>(overview, "NextRooms");
            var previousRooms = Find<Button>(overview, "PreviousRooms");
            Check(matrix.ItemCount == 9 && nextRooms.IsEnabled && !previousRooms.IsEnabled, "first matrix page");
            Click(nextRooms);
            Check(matrix.ItemCount == 3 && !nextRooms.IsEnabled && previousRooms.IsEnabled, "last matrix page");
            overview.SetClassLinks([..originalRooms, ..largeGrade.Select(room => room with { GradeName = "毕业年级" })]);
            Check(grade.SelectedItem?.ToString() == "毕业年级" && matrix.ItemCount == 3,
                "grade rename keeps identifier and page");
            Click(previousRooms);
            Check(matrix.ItemCount == 9, "return to first matrix page");
            overview.SetClassLinks(originalRooms);
            Check(grade.SelectedIndex == 0 && matrix.ItemCount == 4, "removed grade returns to all classes");
            themeButton.Flyout.ShowAt(themeButton);
            Application.Current!.RequestedThemeVariant = ConsoleHighContrast.Dark;
            await Until(() => !themeButton.IsEnabled && !themeButton.Flyout.IsOpen, "system contrast takes precedence over appearance menu");
            await Capture(main, output, "overview-contrast");
            Application.Current.RequestedThemeVariant = ThemeVariant.Light;
            await Until(() => themeButton.IsEnabled, "appearance available again");
            var scope = Find<Button>(main, "ScopeDetailsButton");
            scope.Flyout!.ShowAt(scope);
            await Until(() => Find<TextBlock>(main, "ScopeAccount").Text == access.Username &&
                Find<TextBlock>(main, "ScopeSchool").Text!.Contains("管理员") &&
                Find<TextBlock>(main, "ScopeTerm").Text!.Contains("第一学期"), "full school, role, term and account");
            scope.Flyout.Hide();

            foreach (var (index, action, back) in new[] { (1, "OPEN_TEACHING", "CloseTeachingButton"), (2, "OPEN_SCREEN_DUTY", "DutyBack") })
            {
                filter.SelectedIndex = index;
                Button? Target() => overview.GetVisualDescendants().OfType<Button>()
                    .FirstOrDefault(b => b.Tag is OverviewTaskItem row && row.Task.Action == action && b.IsEffectivelyVisible);
                await Until(() => Target() is not null && queue.ItemCount == 2, action);
                Click(Target()!);
                Control page = index == 1 ? await AcademicPageAsync<TeachingView>(main) : await AcademicPageAsync<ScreenDutyView>(main);
                if (page is TeachingView)
                    await Until(() => Find<TextBlock>(page, "TeachingPinnedSubject").Text == "数学", "selected class and subject");
                else
                    await Until(() => Find<TextBlock>(page, "DutyHeading").Text == "前排大屏" &&
                        Find<StackPanel>(page, "DutyDetailPanel").IsEffectivelyVisible, "selected screen and duty detail");
                await Capture(main, output, "destination-" + action);
                var close = Find<Button>(page, back);
                await Until(() => close.IsEffectivelyEnabled && Equals(close.Content, "返回待办"), "contextual return");
                Click(close);
                await Until(() => Target()?.IsFocused == true, "return focus for " + action);
                Check(filter.SelectedIndex == index && queue.ItemCount == 2, "preserve the queue filter");
                await Capture(main, output, "return-" + action);
            }

            Click(Find<Button>(overview, "OverviewAcademicButton"));
            await Until(() => Nav("ClassWorkspace").Classes.Contains("current"), "academic shortcut");
            await CheckGradeStaffing(main, output);
            await CheckTeachingTarget(main, output);
            await CheckClassSearch(main, output);
            Click(Nav("SchoolOverview"));
            await Until(() => queue.ItemCount == 2, "refreshed overview");
            Click(Find<Button>(overview, "OverviewDeviceButton"));
            await Until(() => Nav("DeviceDirectory").Classes.Contains("current"), "device shortcut");
            await CheckScreenSearch(main, fixture, output);
            Click(Nav("StudyWorkspace"));
            var calendar = await AcademicPageAsync<SchoolStudyView>(main);
            await Until(() => Find<ListBox>(calendar, "StudyRooms").ItemCount == 1, "weekly schedule");
            await Capture(main, output, "study");
            var displayEntry = Find<Button>(calendar, "StudyClassDisplay");
            Click(displayEntry);
            var resizedDisplay = await AcademicPageAsync<SchoolStudyDisplayView>(main);
            main.Width = 720;
            main.Height = 480;
            await Until(() => main.ClientSize.Width <= 725, "narrow child");
            Click(Find<Button>(resizedDisplay, "DisplayClose"));
            await Until(() => displayEntry.IsFocused, "compact detail after narrowing a child");
            Click(Find<Button>(calendar, "StudyRoomBackButton"));
            await Until(() => Find<ListBox>(calendar, "StudyRooms").IsEffectivelyVisible, "back to narrow list");
            await Capture(main, output, "study-720");
            var days = Find<ListBox>(calendar, "StudyDays");
            days.SelectedIndex = 2;
            var rooms = Find<ListBox>(calendar, "StudyRooms");
            Click(Find<Button>(calendar, "StudyRoomOpenButton"));
            var roomBack = Find<Button>(calendar, "StudyRoomBackButton");
            await Until(() => roomBack.IsFocused, "compact calendar detail");
            await Capture(main, output, "study-detail");
            async Task RoundTrip<T>(string source, string exit, string capture) where T : UserControl
            {
                var button = Find<Button>(calendar, source);
                Click(button);
                var child = await AcademicPageAsync<T>(main);
                Check(desktop.Windows.Count == 1, source + " in main window");
                await Capture(main, output, capture);
                Click(Find<Button>(child, exit));
                await Until(() => calendar.IsEffectivelyVisible && button.IsFocused, "back from " + source);
                Check(days.SelectedIndex == 2 && rooms.SelectedItem is SchoolStudyRoomRow { Room.ClassId: "older-class" },
                    source + " retains the class and date");
            }
            await RoundTrip<SchoolStudyEditView>("StudyEditClassButton", "StudyEditClose", "study-class");
            await RoundTrip<SchoolStudyEditView>("StudyClassMonitoring", "StudyEditClose", "study-monitoring");
            var monitorButton = Find<Button>(calendar, "StudyClassMonitoring");
            Click(monitorButton);
            var monitoring = await AcademicPageAsync<SchoolStudyEditView>(main);
            Find<ComboBox>(monitoring, "StudyPolicyMode").SelectedIndex = 1;
            Click(Nav("StudyWorkspace"));
            var discard = Find<Button>(monitoring, "StudyEditClose");
            await Until(() => monitoring.IsEffectivelyVisible && Equals(discard.Content, "放弃草稿"), "protect class monitoring draft");
            Click(discard);
            await Until(() => monitorButton.IsFocused, "return after discarding a real edit");
            await RoundTrip<SchoolStudyDisplayView>("StudyClassDisplay", "DisplayClose", "study-display");
            await RoundTrip<SchoolStudySeatingView>("StudySeatingButton", "SeatClose", "study-seating");
            await RoundTrip<StudySessionView>("StudyReportsButton", "SessionBack", "study-sessions");
            var recordsEntry = Find<Button>(calendar, "StudyClassRecords");
            var denied = fixture.SeatingResponse = new(TaskCreationOptions.RunContinuationsAsynchronously);
            Click(recordsEntry);
            Check(!recordsEntry.IsEnabled, "do not repeat a pending lookup");
            denied.SetResult(Results.Json(new { success = false, code = "FORBIDDEN" }, statusCode: 403));
            await Until(() => recordsEntry.IsEffectivelyEnabled && calendar.IsEffectivelyVisible &&
                !string.IsNullOrEmpty(Find<TextBlock>(calendar, "SchoolStudyStatus").Text), "stay on the calendar after denied lookup");
            Click(Find<Button>(calendar, "StudyReportsButton"));
            var reportsOnly = await AcademicPageAsync<StudySessionView>(main);
            var evidenceOnly = Find<StudyEvidenceView>(reportsOnly, "Evidence");
            await Until(() => evidenceOnly.IsEffectivelyVisible && Find<Button>(evidenceOnly, "ReadReportsButton").IsEffectivelyEnabled,
                "a seating-only denial still allows independently authorized report reads");
            Check(!Find<ComboBox>(evidenceOnly, "DevicePicker").IsEffectivelyVisible && !Find<Button>(evidenceOnly, "StudyEvidenceField").IsEffectivelyVisible,
                "no device actions or previous target after seating denial");
            Click(Find<Button>(evidenceOnly, "ReadReportsButton"));
            await Until(() => Find<TextBlock>(evidenceOnly, "ReportsStatus").Text?.Contains("当前没有符合条件") == true, "reports endpoint authorized independently");
            Click(Find<Button>(reportsOnly, "SessionBack"));
            await Until(() => calendar.IsEffectivelyVisible && Find<Button>(calendar, "StudyReportsButton").IsFocused, "calendar restored after independent report read");
            fixture.SeatingResponse = null;
            await RoundTrip<StudyRecordsPage>("StudyClassRecords", "RecordsDone", "study-records");
            Click(roomBack);
            await Until(() => rooms.IsEffectivelyVisible, "calendar list");
            await RoundTrip<SchoolStudyEditView>("SchoolStudyEditGrade", "StudyEditClose", "study-grade");
            var homework = Find<Button>(calendar, "StudyHomeworkButton");
            Click(homework);
            await AcademicPageAsync<HomeworkSettingsView>(main);
            Click(Nav("StudyWorkspace"));
            await Until(() => calendar.IsEffectivelyVisible && homework.IsFocused, "return to the same calendar");
            Check(days.SelectedIndex == 2, "calendar selection");
            Click(Nav("PeopleWorkspace"));
            var people = await AcademicPageAsync<TeacherAccountsView>(main);
            await Until(() => Find<Button>(people, "SchoolPermissionsButton").IsEffectivelyVisible, "school-wide permissions");
            await CheckPeopleWorkspace(main, people, output);
            var functions = Find<ShellObjectPicker>(main, "ObjectPicker");
            var keyword = Find<TextBox>(functions, "SearchBox");
            async Task OpenFunction(string alias, string title)
            {
                functions.Open();
                await Until(() => keyword.IsFocused, "search shortcut");
                Click(Find<Button>(functions, "AllKind"));
                functions.SearchText = alias;
                await Until(() => functions.Selection is { Kind: "功能" } choice && choice.Title == title, "search " + alias);
                keyword.RaiseEvent(new KeyEventArgs { RoutedEvent = InputElement.KeyDownEvent, Key = Key.Enter, Source = keyword });
            }
            Click(Nav("SchoolOverview"));
            await OpenFunction("操作日志", "操作记录");
            var audit = Find<SchoolAuditView>(main, "SchoolAuditWorkspace");
            await Until(() => Find<Button>(audit, "OpenSchoolTransferButton").IsEffectivelyVisible, "system actions");
            var auditActor = Find<ComboBox>(audit, "AuditActorFilter");
            var auditFilters = Find<Button>(audit, "ToggleAuditFilters");
            main.Width = 720;
            main.Height = 450;
            await Until(() => auditFilters.IsEffectivelyVisible, "compact filters");
            Click(auditFilters);
            auditActor.SelectedIndex = 2;
            await Capture(main, output, "audit-filters-720");
            var transferEntry = Find<Button>(audit, "OpenSchoolTransferButton");
            await OpenFunction("换服", "学校移交");
            var export = await AcademicPageAsync<SchoolTransferExportView>(main);
            await Until(() => Find<Button>(export, "TransferExportPrimary").IsEffectivelyVisible, "owner readiness");
            await Capture(main, output, "transfer-720");
            Check(Grid.GetRow(Find<Border>(export, "TransferExportFields")) == 1, "compact export stacks identity below scope");
            var proceed = Find<Button>(export, "TransferExportPrimary");
            var pinField = Find<TextBox>(export, "TransferExportPin");
            Check(proceed.Content is "填写验证信息" && Find<TextBlock>(export, "TransferExportReminder").IsEffectivelyVisible,
                "show stop-writes advice and focus action before export");
            Click(proceed);
            await Until(() => pinField.IsFocused && proceed.Content is "选择位置并导出…", "start with owner PIN");
            Click(proceed);
            await Until(() => pinField.IsFocused && Text(export, "TransferExportNotice").Contains("4 至 8"), "validate PIN first");
            var exportScroll = Find<ScrollViewer>(export, "TransferExportScroll");
            var passwordField = Find<TextBox>(export, "TransferExportPassword");
            bool FullyVisible(Control input) => input.TranslatePoint(default, exportScroll) is { } top &&
                top.Y >= -1 && top.Y + input.Bounds.Height <= exportScroll.Viewport.Height + 1;
            await Until(() => FullyVisible(pinField) && FullyVisible(passwordField), "both export fields above PIN validation notice");
            await Capture(main, output, "transfer-pin-720");
            pinField.Text = "1234";
            Click(proceed);
            await Until(() => Find<TextBox>(export, "TransferExportPassword").IsFocused, "validate passphrase after PIN");
            await Capture(main, output, "transfer-validation-720");
            Check(FullyVisible(pinField) && FullyVisible(passwordField), "both export fields remain visible after passphrase validation");
            main.Width = 1160;
            main.Height = 780;
            Click(Find<Button>(export, "TransferExportRefresh"));
            await Until(() => Find<Button>(export, "TransferExportPrimary").IsEffectivelyVisible, "refreshed readiness");
            await Capture(main, output, "transfer");
            Check(Grid.GetColumn(Find<Border>(export, "TransferExportFields")) == 1, "wide export places identity beside scope");
            var secret = Find<TextBox>(export, "TransferExportPassword");
            secret.Text = "fixture-only";
            Click(Find<Button>(export, "TransferExportClose"));
            await Until(() => transferEntry.IsFocused, "restore audit source");
            Check(string.IsNullOrEmpty(secret.Text) && auditActor.SelectedIndex == 2, "clear secret, retain audit filter");
            fixture.TransferReadOnly = true;
            Click(transferEntry);
            var review = await AcademicPageAsync<SchoolTransferExportView>(main);
            await Until(() => Find<Control>(review, "TransferSummary").IsEffectivelyVisible, "admin summary");
            Check(!Find<Button>(review, "TransferExportPrimary").IsEffectivelyVisible &&
                !Find<Border>(review, "TransferExportFields").IsEffectivelyVisible, "admin cannot export");
            await Capture(main, output, "transfer-admin");
            var exitReview = Find<Button>(review, "TransferExportClose");
            exitReview.RaiseEvent(new KeyEventArgs { RoutedEvent = InputElement.KeyDownEvent, Key = Key.Escape, Source = exitReview });
            await Until(() => transferEntry.IsFocused, "Escape leaves read-only migration");
            var statusEntry = Find<Button>(audit, "ServerStatusButton");
            Click(statusEntry);
            var statusPage = await AcademicPageAsync<ServerStatusView>(main);
            Check(!Find<Border>(statusPage, "OpsCredentialsCard").IsEffectivelyVisible, "signed-in status has no monitoring credential field");
            Click(Find<Button>(statusPage, "StatusReturn"));
            await Until(() => statusEntry.IsFocused && auditActor.SelectedIndex == 2, "restore filters after status");
            Check(desktop.Windows.Count == 1 && extraWindows.Count == 0,
                "navigation stays in the main window, unexpected windows: " + string.Join(", ", extraWindows));
            // Hold a live lookup across a school change. The old response must never replace the new directory.
            Click(Nav("DeviceDirectory"));
            var directory = Find<SchoolDeviceDirectoryView>(main, "DeviceDirectory");
            var screens = Find<ListBox>(directory, "DeviceDirectoryRows");
            await Until(() => screens.ItemCount == 1 && screens.ContainerFromIndex(0) is not null, "device query persisted");
            fixture.DirectoryRequested = new(TaskCreationOptions.RunContinuationsAsynchronously);
            Click(screens.ContainerFromIndex(0)!.GetVisualDescendants().OfType<Button>()
                .Single(button => button.Classes.Contains("screen-detail-entry")));
            await fixture.DirectoryRequested.Task.WaitAsync(TimeSpan.FromSeconds(5));
            Select("empty");
            fixture.DirectoryRelease.TrySetResult();
            var fallback = Find<Button>(overview, "OverviewFallbackButton");
            await Until(() => fallback.IsEffectivelyVisible, "unsupported overview");
            Check(filter.SelectedIndex == 0 && queue.ItemCount == 0 && matrix.ItemCount == 0 && grade.ItemCount == 0 &&
                string.IsNullOrEmpty(Text(overview, "ClassesValue")) && !Find<Button>(overview, "OverviewDeviceButton").IsEffectivelyVisible,
                "old school details cleared");
            var global = Find<ShellObjectPicker>(main, "ObjectPicker");
            await Until(() => Find<TextBlock>(main, "ClassListMessage").Text == "该学校暂无可查看班级。", "new directory loaded");
            Check(global.Results.Count == 0 && global.SearchText == "" && Find<TextBox>(directory, "DeviceSearch").Text == "" &&
                !Find<Button>(main, "OpenScreenClassButton").IsEffectivelyVisible, "school switch clears filters and ignores the late response");
            Click(fallback);
            await Until(() => Nav("ClassWorkspace").Classes.Contains("current"), "authorized class fallback");
            Click(Nav("PeopleWorkspace"));
            var priorPeople = await AcademicPageAsync<TeacherAccountsView>(main);
            var refresh = Find<Button>(priorPeople, "TeacherAccountRefresh");
            await Until(() => refresh.IsEnabled && Find<ListBox>(priorPeople, "TeacherAccountRows").ItemCount == 1, "new school directory");
            Click(refresh);
            await Until(() => Find<ComboBox>(main, "SchoolPicker").SelectedItem is null &&
                !Nav("PeopleWorkspace").IsEnabled && !main.GetVisualDescendants().OfType<TeacherAccountsView>().Any(),
                "403 clears school and people workspace");
            Check(desktop.Windows.Count == 1 && extraWindows.Count == 0,
                "school change and session expiry opened windows: " + string.Join(", ", extraWindows));
            File.WriteAllText(Path.Combine(output, "result.txt"), "PASS: teaching preview, draft cancellation, staff, permissions, 403, navigation, exact binding, class policy scope, grade and screen filters, return focus, term guard, delayed school switch, device pairing and diagnostics, scoped screen policies, calendar editor, monitoring drafts, seating, display, sessions, records, system aliases, transfer readiness, audit state and fallback.");
            desktop.Shutdown();
        }
        catch (Exception error)
        {
            File.WriteAllText(Path.Combine(output, "result.txt"), "FAIL: " + error);
            desktop.Shutdown(1);
        }
    }

    private static async Task CheckTeachingTarget(MainWindow main, string output)
    {
        var entry = Find<Button>(main, "ChooseTeachingClassButton");
        if (!entry.IsEffectivelyVisible) Click(Find<Button>(main, "OpenSchoolAffairsButton"));
        await Until(() => entry.IsEffectivelyVisible, "class teaching entry");
        await Capture(main, output, "academics");
        Click(Find<Button>(main, "OpenSchoolSubjectsButton"));
        var subjects = await AcademicPageAsync<SchoolSubjectCatalogView>(main);
        await Until(() => Find<ListBox>(subjects, "SubjectDirectoryRows").ItemCount == 2, "subject directory");
        Click(Find<Button>(subjects, "CloseSubjectCatalogButton"));
        await Until(() => entry.IsEffectivelyVisible, "return from subjects");
        Click(entry);
        var view = await AcademicPageAsync<AcademicTargetView>(main);
        var list = Find<ListBox>(view, "TargetRows");
        var search = Find<TextBox>(view, "TargetSearch");
        await Until(() => list.ItemCount == 4, "loaded active classes");
        var grades = Find<ComboBox>(view, "TargetGrade");
        Check(grades.IsEffectivelyVisible && grades.ItemCount > 1, "teaching targets can be filtered by grade");
        grades.SelectedIndex = 1;
        await Until(() => list.ItemCount is > 0 and < 4, "teaching grade filter narrows candidates");
        search.RaiseEvent(new KeyEventArgs { RoutedEvent = InputElement.KeyDownEvent, Key = Key.Down, Source = search });
        await Until(() => list.SelectedIndex == 0, "keyboard enters the filtered list");
        search.Focus();
        search.RaiseEvent(new KeyEventArgs { RoutedEvent = InputElement.KeyDownEvent, Key = Key.Escape, Source = search });
        await Until(() => list.ItemCount == 4 && grades.SelectedIndex == 0, "escape clears the grade filter");
        search.Text = "实验班";
        await Until(() => list.ItemCount == 2, "two same-name classes");
        Check(list.Items.OfType<AcademicTarget>().Select(row => row.Code).Distinct().Count() == 2, "distinguish names by code");
        search.Text = "g1-02";
        await Until(() => list.ItemCount == 1, "class by exact code");
        list.SelectedIndex = 0;
        Click(Find<Button>(view, "TargetOpen"));
        var teaching = await AcademicPageAsync<TeachingView>(main);
        await Until(() => Find<ComboBox>(teaching, "TeachingSubjectPicker").ItemCount == 1, "correct class teaching");
        Click(Find<Button>(teaching, "TeachingNewTeacher"));
        var create = await AcademicPageAsync<TeacherAccountEditor>(main);
        await Until(() => Find<Button>(create, "TeacherFormSave").IsEffectivelyVisible, "create in teaching");
        Click(Find<Button>(create, "TeacherFormClose"));
        var teachers = Find<ComboBox>(teaching, "TeachingTeacherPicker");
        await Until(() => teaching.IsEffectivelyVisible && Find<Button>(teaching, "TeachingNewTeacher").IsEnabled, "cancel new teacher");
        teachers.SelectedIndex = 0;
        Find<StackPanel>(teaching, "TeachingClassChoices").Children.OfType<CheckBox>().Single().IsChecked = true;
        Click(Find<Button>(teaching, "TeachingPreviewButton"));
        var preview = Find<ListBox>(teaching, "TeachingPreviewList");
        await Until(() => preview.ItemCount == 2 && Find<Button>(teaching, "TeachingApplyButton").IsEnabled, "two-class preview");
        await Capture(main, output, "teaching");
        main.Width = 720;
        main.Height = 480;
        await Until(() => main.ClientSize.Width <= 725, "compact preview");
        await Capture(main, output, "teaching-720");
        Click(Find<Button>(teaching, "CloseTeachingButton"));
        var discard = Find<Button>(teaching, "TeachingDiscard");
        await Until(() => discard.IsEffectivelyVisible, "draft protected");
        await Capture(main, output, "teaching-discard");
        Check(FitsBatchWindow(main, discard) && FitsBatchWindow(main, Find<Button>(teaching, "ContinueTeaching")),
            "all draft choices fit at 720");
        Click(Find<Button>(teaching, "ContinueTeaching"));
        Check(preview.ItemCount == 2 && Find<Button>(teaching, "TeachingApplyButton").IsEffectivelyVisible,
            "continue editing preserves preview");
        Click(Find<Button>(teaching, "CloseTeachingButton"));
        Click(discard);
        main.Width = 1160;
        main.Height = 780;
        await Until(() => view.IsEffectivelyVisible && view.IsKeyboardFocusWithin, "restore class after teaching");
        Check(search.Text == "g1-02" && list.SelectedItem is AcademicTarget { Id: "older-class" }, "target selection retained");
        Click(Find<Button>(view, "TargetBack"));
        await Until(() => entry.IsEffectivelyVisible, "school affairs restored");
    }

    private static async Task CheckPeopleWorkspace(MainWindow main, TeacherAccountsView people, string output)
    {
        var list = Find<ListBox>(people, "TeacherAccountRows");
        var roles = Find<Button>(people, "PeopleRolesButton");
        await Until(() => list.ItemCount == 4 && roles.IsEnabled, "teacher list with roles");
        await Capture(main, output, "people-720");
        var query = Find<TextBox>(people, "TeacherAccountSearch");
        query.Text = "林老师";
        await Until(() => list.ItemCount == 2, "keep both teachers with the same name");
        Click(Find<Button>(people, "TeacherDisabled"));
        await Until(() => list.ItemCount == 1 && list.Items[0] is ManagedTeacherAccount { Username: "lin.en" }, "narrow disabled filter");
        query.RaiseEvent(new KeyEventArgs { RoutedEvent = InputElement.KeyDownEvent, Key = Key.Enter, Source = query });
        await Until(() => Find<Button>(people, "BackToTeacherList").IsEffectivelyVisible &&
            Find<TextBlock>(people, "TeacherDetailName").Text!.Contains("lin.en"), "open unique teacher with Enter");
        Click(Find<Button>(people, "BackToTeacherList"));
        await Until(() => list.IsEffectivelyVisible && query.Text == "林老师", "return to filtered list");
        Click(Find<Button>(people, "ClearTeacherSearch"));
        await Until(() => list.ItemCount == 4, "clear teacher filters");
        main.Width = 1160;
        main.Height = 780;
        await Until(() => main.ClientSize.Width >= 1150, "wide teacher directory");
        Click(Find<Button>(people, "TeacherFirstLogin"));
        await Until(() => list.ItemCount == 2 && list.SelectedItem is null, "exclude disabled from first login");
        Click(Find<Button>(people, "TeacherAll"));
        await Until(() => list.ItemCount == 4, "reopen all");
        await Capture(main, output, "people-overview");
        query.Text = "林老师 数学 班主任";
        await Until(() => list.ItemCount == 1 && list.Items[0] is ManagedTeacherAccount { Username: "lin.math" }, "match teacher, subject and duty");
        list.SelectedIndex = 0;
        Click(Find<Button>(people, "TeacherWithDuties"));
        Check(list.ItemCount == 1 && list.SelectedItem is ManagedTeacherAccount { Username: "lin.math" }, "duty filter preserves matching account");
        Application.Current!.RequestedThemeVariant = ConsoleHighContrast.Dark;
        await Capture(main, output, "people-contrast");
        Application.Current.RequestedThemeVariant = ThemeVariant.Light;
        Click(Find<Button>(people, "ChangeTeacherStatus"));
        query.Text = "lin.en";
        await Until(() => list.SelectedItem is null && !Find<Border>(people, "TeacherStatusConfirmation").IsEffectivelyVisible &&
            !Find<StackPanel>(people, "TeacherDetailData").IsEffectivelyVisible, "search dismisses obsolete confirmation");
        Click(Find<Button>(people, "ClearTeacherSearch"));
        await Until(() => list.ItemCount == 4, "reset teacher search");
        list.SelectedIndex = 0;
        await Capture(main, output, "people");
        var links = Find<StackPanel>(people, "TeacherDetailAssignments");
        Click(links.Children.OfType<Button>().Single(button => button.Tag is TeacherAccountDestination { Kind: "group" }));
        var group = await AcademicPageAsync<TeachingView>(main);
        await Until(() => Find<ComboBox>(group, "TeachingExistingPicker").SelectedItem is TeachingAssignment { AccountId: "teacher" },
            "walking group retains subject and teacher");
        Check(!Find<StackPanel>(group, "TeachingPeers").IsEffectivelyVisible, "walking group cannot affect other classes");
        Click(Find<Button>(group, "CloseTeachingButton"));
        await Until(() => people.IsEffectivelyVisible && roles.IsEnabled, "return from walking group");
        Click(Find<Button>(people, "SchoolPermissionsButton"));
        var permissions = await AcademicPageAsync<SchoolManagementAccountsView>(main);
        await Until(() => Find<ListBox>(permissions, "ManagementRows").ItemCount == 2, "school accounts");
        await Capture(main, output, "permissions");
        var accounts = Find<ListBox>(permissions, "ManagementRows");
        accounts.SelectedIndex = 0;
        var spaces = Find<Expander>(permissions, "ManagementSpaces");
        Check(spaces.IsEffectivelyVisible && Find<ItemsControl>(permissions, "ManagementSpaceList").ItemCount == 1, "selected account direct membership");
        spaces.IsExpanded = true;
        await Capture(main, output, "permissions-spaces");
        Click(Find<Button>(permissions, "ManagementOwnPin"));
        var prior = Find<TextBox>(permissions, "ManagementPriorPin");
        prior.Text = "0000";
        Find<TextBox>(permissions, "ManagementSearch").Text = "unknown-account";
        await Until(() => accounts.ItemCount == 0 && accounts.SelectedItem is null &&
            !Find<Button>(permissions, "ManagementOwnPin").IsEffectivelyVisible &&
            string.IsNullOrEmpty(prior.Text) && !spaces.IsEffectivelyVisible &&
            Find<ItemsControl>(permissions, "ManagementSpaceList").ItemCount == 0 && Find<TextBlock>(permissions, "ManagementListMessage").IsEffectivelyVisible,
            "hidden account loses actions and transient PIN");
        Click(Find<Button>(permissions, "ClearManagementSearch"));
        await Until(() => accounts.ItemCount == 2 && accounts.SelectedItem is null, "do not retarget after clearing search");
        Click(Find<Button>(permissions, "ManagementClose"));
        await Until(() => people.IsEffectivelyVisible && roles.IsEnabled, "return from permissions");
        Click(Find<Button>(people, "TeacherAccountsSchoolProfile"));
        var profile = await AcademicPageAsync<SchoolProfileView>(main);
        await Until(() => Find<TextBox>(profile, "ProfileName").IsEffectivelyEnabled, "teacher login settings");
        Click(Find<Button>(profile, "ProfileClose"));
        await Until(() => people.IsEffectivelyVisible && roles.IsEnabled, "return from login settings");
        Click(Find<Button>(people, "TeacherAccountBulk"));
        var allocation = await AcademicPageAsync<TeacherAllocationView>(main);
        await Until(() => Find<Button>(allocation, "AllocationClose").IsEffectivelyEnabled &&
            Find<TextBlock>(allocation, "AllocationScope").Text?.Contains("秋季学期") == true, "allocation in the same school");
        Click(Find<Button>(allocation, "AllocationClose"));
        await Until(() => people.IsEffectivelyVisible && roles.IsEnabled, "return from allocation");
        Click(roles);
        var picker = await AcademicPageAsync<AcademicTargetView>(main);
        var rows = Find<ListBox>(picker, "TargetRows");
        await Until(() => rows.ItemCount == 4, "homeroom targets");
        Click(Find<Button>(picker, "GradeStaffTab"));
        await Until(() => rows.ItemCount == 1, "grade targets");
        Click(Find<Button>(picker, "ClassStaffTab"));
        await Until(() => rows.ItemCount == 4, "return to active classes");
        rows.SelectedItem = rows.Items.OfType<AcademicTarget>().Single(row => row.Id == "older-class");
        var targetSearch = Find<TextBox>(picker, "TargetSearch");
        var gradeFilter = Find<ComboBox>(picker, "TargetGrade");
        gradeFilter.SelectedItem = gradeFilter.Items.Cast<object>().Single(entry => entry.ToString() == "高二");
        await Until(() => rows.ItemCount == 2 && rows.SelectedItem is null, "grade filter clears unrelated class");
        targetSearch.Text = "实验班 高二";
        await Until(() => rows.ItemCount == 2 && rows.SelectedItem is null && !Find<Button>(picker, "TargetOpen").IsEnabled, "two same-name targets never retain another class");
        targetSearch.Text = "实验班 g2-s";
        await Until(() => rows.ItemCount == 1 && rows.Items[0] is AcademicTarget { Code: "G2-S" }, "disambiguate classes by code");
        Click(Find<Button>(picker, "TargetClear"));
        await Until(() => rows.ItemCount == 4, "reset role search");
        rows.SelectedItem = rows.Items.OfType<AcademicTarget>().Single(row => row.Id == "older-class");
        await Capture(main, output, "roles");
        Click(Find<Button>(picker, "TargetOpen"));
        var editor = await AcademicPageAsync<StaffResponsibilitiesView>(main);
        var teachers = Find<ComboBox>(editor, "StaffTeacherPicker");
        await Until(() => teachers.IsEffectivelyEnabled && teachers.ItemCount > 0, "class roles loaded");
        await Capture(main, output, "homeroom");
        teachers.SelectedItem = teachers.Items.OfType<StaffTeacher>().Single(row => row.Id == "chen");
        Click(Find<Button>(editor, "StaffAddTeacher"));
        Check(Find<TextBlock>(editor, "StaffScope").Text!.Contains("G1-02") &&
            Find<TextBlock>(editor, "StaffDraftHeading").Text!.Contains("1 项调整"), "class context and pending change count");
        await Capture(main, output, "role-draft");
        Application.Current!.RequestedThemeVariant = ConsoleHighContrast.Dark;
        await Capture(main, output, "role-contrast");
        Application.Current.RequestedThemeVariant = ThemeVariant.Light;
        Click(Find<Button>(editor, "StaffNewTeacher"));
        var child = await AcademicPageAsync<TeacherAccountEditor>(main);
        await Until(() => Find<Button>(child, "TeacherFormSave").IsEffectivelyEnabled, "teacher creation above role draft");
        Click(Find<Button>(main, "OpenSchoolAuditButton"));
        var discard = Find<Button>(editor, "StaffDiscard");
        await Until(() => editor.IsEffectivelyVisible && discard.IsEffectivelyVisible, "navigation protects unsaved role changes");
        Check(Find<ListBox>(editor, "StaffDraftRows").Items.OfType<StaffEditorRow>().Any(row => row.Teacher.Id == "chen"),
            "draft survives nested editor navigation");
        Click(discard);
        await Until(() => picker.IsEffectivelyVisible, "back to the original picker");
        Click(Find<Button>(picker, "TargetBack"));
        var reviewButton = Find<Button>(people, "PeopleReviewButton");
        await Until(() => reviewButton.IsEffectivelyEnabled && people.IsEffectivelyVisible, "people restored");
        Click(reviewButton);
        var review = await AcademicPageAsync<StaffReviewView>(main);
        var rules = Find<Button>(review, "ReviewRules");
        await Until(() => rules.IsEffectivelyEnabled, "staff review available");
        await Capture(main, output, "review");
        var issueSearch = Find<TextBox>(review, "ReviewSearch");
        var issueList = Find<StaffReviewList>(review, "ReviewIssues");
        issueSearch.Text = "高一 班主任";
        await Until(() => issueList.Count == 1 && Find<TextBlock>(review, "ReviewDetailTitle").Text!.Contains("高一（1）班"), "filter review by class and reason");
        issueSearch.Text = "不存在的班级";
        await Until(() => issueList.Count == 0 && !Find<Button>(review, "ReviewResolve").IsEffectivelyVisible, "no stale action in empty review");
        Click(Find<Button>(review, "ReviewClear"));
        await Until(() => issueList.Count == 2, "restore staff reminders");
        Click(rules);
        var policy = await AcademicPageAsync<StaffPolicyView>(main);
        Click(Find<Button>(policy, "PolicyBack"));
        await Until(() => review.IsEffectivelyVisible && rules.IsEffectivelyEnabled, "review restored");
        Click(Find<Button>(review, "ReviewClose"));
        await Until(() => people.IsEffectivelyVisible && roles.IsEnabled, "restored teacher directory");
        Check(list.SelectedItem is ManagedTeacherAccount { Id: "teacher" }, "teacher selected by ID after refresh");
    }
}
