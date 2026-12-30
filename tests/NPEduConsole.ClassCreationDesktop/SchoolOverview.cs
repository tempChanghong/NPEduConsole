using System.Net.Http;
using System.Text.Json;
using Avalonia;
using Avalonia.Automation;
using Avalonia.Controls;
using Avalonia.Controls.ApplicationLifetimes;
using Avalonia.Controls.Presenters;
using Avalonia.Input;
using Avalonia.Threading;
using Avalonia.Styling;
using Avalonia.VisualTree;
using NPEduConsole.App;
using NPEduConsole.Core;

internal static partial class Program
{
    private sealed record OverviewAccess(string Origin, string SchoolId, string SchoolCode, string Username, string Password,
        string OtherSchoolId, string ClassSevenId, string ClassEightId, string WaitingScreenId, string ReadyScreenId,
        string RestoredScreenId, bool AllowOverviewTestWrites);

    private static int StartSchoolOverview(string fixturePath, string output)
    {
        var access = JsonSerializer.Deserialize<OverviewAccess>(File.ReadAllText(fixturePath), JsonSerializerOptions.Web)
            ?? throw new InvalidDataException("Missing school overview fixture.");
        Check(access.AllowOverviewTestWrites && IsLoopback(access.Origin), "Use the loopback overview fixture.");
        Directory.CreateDirectory(output);
        var lastServerFile = Path.Combine(Path.GetFullPath(output), $"preferences-{Guid.NewGuid():N}", "last-server.txt");
        return AppBuilder.Configure(() => new ConsoleApplication { LastServerFile = lastServerFile }).UsePlatformDetect()
            .AfterSetup(builder => Dispatcher.UIThread.Post(() => { _ = VerifyOverviewAsync(access, output, lastServerFile); }))
            .StartWithClassicDesktopLifetime([]);
    }

    private static async Task VerifyOverviewAsync(OverviewAccess access, string output, string lastServerFile)
    {
        var desktop = (IClassicDesktopStyleApplicationLifetime)Application.Current!.ApplicationLifetime!;
        var main = (MainWindow)desktop.MainWindow!;
        var view = Find<SchoolOverviewView>(main, "SchoolOverviewWorkspace");
        var schools = Find<ComboBox>(main, "SchoolPicker");
        var classes = Find<ListBox>(main, "ClassPicker");
        var classQuery = Find<TextBox>(main, "ClassSearch");
        var classTitle = Find<TextBlock>(main, "ClassWorkspaceTitle");
        var classContext = Find<TextBlock>(main, "ClassContext");
        var tasks = View<ListBox>("OverviewTasksList");
        var screenDirectory = Find<SchoolDeviceDirectoryView>(main, "DeviceDirectory");
        var screens = screenDirectory.FindControl<ListBox>("DeviceDirectoryRows")!;
        var nativeFilter = screenDirectory.FindControl<ComboBox>("NativeFilter")!;
        var browserFilter = screenDirectory.FindControl<ComboBox>("BrowserFilter")!;
        var deviceSearch = screenDirectory.FindControl<TextBox>("DeviceSearch")!;
        var clearDirectory = screenDirectory.FindControl<Button>("ClearFilters")!;
        var nativeRecord = Find<ContentControl>(main, "ScreenNativeEvidence");
        var browserRecord = Find<ContentControl>(main, "ScreenBrowserEvidence");
        var refresh = View<Button>("RefreshSchoolOverviewButton");
        var filter = View<ComboBox>("OverviewTaskFilter");
        var overviewNav = Find<Button>(main, "OpenSchoolOverviewButton");
        var classesNav = Find<Button>(main, "OpenClassWorkspaceButton");
        var devicesNav = Find<Button>(main, "OpenDeviceDirectoryButton");
        var picker = Find<ShellObjectPicker>(main, "ObjectPicker");
        var goBack = Find<Button>(main, "ReturnToSchoolOverviewButton");
        using var control = new HttpClient {BaseAddress = new Uri(access.Origin), Timeout = TimeSpan.FromSeconds(8)};
        try
        {
            Check(((ConsoleApplication)Application.Current!).LastServerFile == lastServerFile, "fixture preference location selected");
            Application.Current!.RequestedThemeVariant = ThemeVariant.Light;
            await Capture(main, output, "00-login");
            main.Width = 840;
            main.Height = 480;
            var loginButton = Find<Button>(main, "LoginButton");
            await Until(() => main.Bounds.Height < 500 && loginButton.TranslatePoint(default, main) is { } point &&
                point.Y + loginButton.Bounds.Height <= main.Bounds.Height, "the entire login button fits in a short window");
            await Capture(main, output, "00-login-compact");
            main.Width = 1160;
            main.Height = 780;
            Find<TextBox>(main, "ServerAddress").Text = access.Origin;
            Find<TextBox>(main, "SchoolCode").Text = access.SchoolCode;
            Find<TextBox>(main, "Username").Text = access.Username;
            var password = Find<TextBox>(main, "Password");
            password.Text = "invalid-fixture-password";
            Click(loginButton);
            await Until(() => Find<Border>(main, "LoginFeedback").IsEffectivelyVisible && password.IsFocused,
                "a rejected local login leaves focus on the empty password");
            Check(password.Text is null or "" && !File.Exists(lastServerFile), "failed login stores no address or password");
            password.Text = access.Password;
            Click(loginButton);
            await Until(() => schools.ItemCount == 2, "both authorized fixture schools");
            Check(!view.IsEffectivelyVisible, "multi-school login waits for the administrator to select a school");
            var confirmedAddress = ConsoleClient.NormalizeKvAddress(access.Origin);
            Check(File.ReadAllText(lastServerFile) == confirmedAddress.AbsoluteUri, "only the confirmed service address is remembered");
            var reopened = new MainWindow(lastServerFile) { Width = 840, Height = 480 };
            reopened.Show(main);
            try
            {
                var changeServer = Find<Button>(reopened, "ChangeLoginServer");
                await Until(() => changeServer.IsEffectivelyVisible && reopened.Bounds.Width > 0, "known server row after reopening");
                await Capture(reopened, output, "00b-returning-login", includeFrame: true);
                Check(Find<TextBlock>(reopened, "KnownServerAddress").Text == confirmedAddress.AbsoluteUri.TrimEnd('/'),
                    "returning login displays the exact confirmed address");
                Check(!Find<FormField>(reopened, "ServerField").IsEffectivelyVisible, "returning login address is collapsed");
                Check(string.IsNullOrEmpty(Find<TextBox>(reopened, "Username").Text), "account name was not retained");
                Check(string.IsNullOrEmpty(Find<TextBox>(reopened, "Password").Text), "password was not retained");
                Find<TextBox>(reopened, "Password").Text = "discard-on-change";
                Click(changeServer);
                await Until(() => Find<TextBox>(reopened, "ServerAddress").IsFocused &&
                    string.IsNullOrEmpty(Find<TextBox>(reopened, "Password").Text),
                    "changing server returns focus to its editor and clears the password");
            }
            finally { reopened.Close(); main.Activate(); }
            await Capture(main, output, "00-select-school");
            SelectSchool(access.SchoolId);
            await Until(() => view.IsEffectivelyVisible && tasks.IsEffectivelyVisible, "overview opens by default");
            var classLinks = View<ItemsControl>("OverviewClassLinks");
            await Until(() => classLinks.Items.Cast<Classroom>().Any(room => room.Id == access.ClassEightId), "overview links current-term classes");
            await Capture(main, output, "01-school-overview", includeFrame: true);
            var classShortcut = classLinks.GetVisualDescendants().OfType<Button>().Single(button =>
                button.Tag is Classroom room && room.Id == access.ClassEightId);
            Click(classShortcut);
            await Until(() => classes.IsEffectivelyVisible && (classes.SelectedItem as Classroom)?.Id == access.ClassEightId,
                "the overview class shortcut opens the exact class");
            Click(goBack);
            await Until(() => classLinks.GetVisualDescendants().OfType<Button>().Any(button => button.IsFocused &&
                button.Tag is Classroom room && room.Id == access.ClassEightId),
                "returning from a class shortcut restores its focus after refreshing the overview");
            Application.Current!.RequestedThemeVariant = ThemeVariant.Dark;
            await Capture(main, output, "01-school-overview-dark");
            Application.Current.RequestedThemeVariant = ThemeVariant.Light;
            picker.Open();
            picker.SearchText = "后排待接入";
            await Until(() => picker.Results is [{ ScreenId: var targetId }] && targetId == access.WaitingScreenId,
                "global search resolves the same rear screen");
            var lookup = picker.FindControl<TextBox>("SearchBox")!;
            var resultsList = picker.FindControl<ListBox>("ResultsList")!;
            await Until(() => resultsList.ContainerFromIndex(0) is ListBoxItem, "keyboard picker prepares its selected result");
            Check(OutlineOf(resultsList, 0).CornerRadius.TopLeft >= 8, "the object picker outlines results like the class directory");
            lookup.RaiseEvent(new KeyEventArgs { RoutedEvent = InputElement.KeyDownEvent, Key = Key.Enter, Source = lookup });
            await Until(() => !picker.IsOpen && IsOnlyScreenVisible(access.WaitingScreenId) && goBack.IsEffectivelyVisible,
                "Enter routes from global search to the exact screen and remembers the overview");
            Click(goBack);
            await Until(() => tasks.IsEffectivelyVisible, "overview reloads after returning from global search");
            await Until(() => view.IsEffectivelyVisible && Has("ADMIN_CLASS_WITHOUT_SCREEN", access.ClassSevenId) &&
                Has("SCREEN_AWAITING_PAIRING", screen: access.WaitingScreenId), "overview opens by default with two exact targets");
            Check(screens.Items.Cast<OverviewScreenItem>().Any(row => row.ScreenId == access.ReadyScreenId &&
                row.Native is { State: "REPORTED", HasRecord: true }) &&
                !Has("SCREEN_AWAITING_REPORT", screen: access.ReadyScreenId) &&
                !Has("SCREEN_WEB_ACCOUNT_REQUIRED", screen: access.ReadyScreenId) &&
                Has("SCREEN_REPAIR_REQUIRED", screen: access.RestoredScreenId),
                "no retired browser task while the restored binding needs native re-pairing");
            Check(screens.Items.Cast<OverviewScreenItem>().Count(row => row.Title.Contains("（8）")) == 2 &&
                screens.Items.Cast<OverviewScreenItem>().All(row => !row.Title.Contains("往届")), "the archived same-code screen is isolated");
            await Capture(main, output, "01-classroom-tasks");
            Click(devicesNav);
            await Until(() => screenDirectory.IsEffectivelyVisible && screens.ItemCount > 1, "cross-class device directory opens");
            await Capture(main, output, "02-device-directory");
            CheckDirectoryHeader(screenDirectory);
            CheckDirectoryWideRow(screens);
            deviceSearch.Text = "高二 验收教室终端";
            await Until(() => OnlyDirectoryScreen(access.ReadyScreenId), "device and grade keywords identify the correct binding");
            deviceSearch.Clear();
            Click(Find<Button>(screenDirectory, "ByClass"));
            var groups = Find<ListBox>(screenDirectory, "ClassScreenGroups");
            Button? Tile(string id) => groups.GetVisualDescendants().OfType<Button>()
                .FirstOrDefault(b => b.Tag is OverviewScreenItem row && row.ScreenId == id);
            await Until(() => groups.IsEffectivelyVisible && Tile(access.ReadyScreenId) != null &&
                Tile(access.WaitingScreenId) != null, "both screens can be selected independently by classroom");
            await Capture(main, output, "02-groups");
            Click(Tile(access.WaitingScreenId)!);
            await Until(() => IsOnlyScreenVisible(access.WaitingScreenId), "the classroom tile opens its binding");
            Click(Find<Button>(main, "ReturnToDeviceDirectoryButton"));
            await Until(() => Tile(access.WaitingScreenId)?.IsFocused == true, "return focuses the original tile");
            Click(Find<Button>(screenDirectory, "ByScreen"));
            SelectStatus(nativeFilter, "AWAITING_PAIRING");
            SelectStatus(browserFilter, "LOGIN_RECORDED");
            deviceSearch.Text = "后排";
            await Until(() => OnlyDirectoryScreen(access.WaitingScreenId), "native admission and Banjian login filters intersect by binding");
            main.Width = 840;
            main.Height = 480;
            await Capture(main, output, "02a-device-directory-compact");
            CheckDirectoryHeader(screenDirectory);
            var compactOpen = screens.GetVisualDescendants().OfType<Button>().Single(button =>
                button.Tag is OverviewScreenItem row && row.ScreenId == access.WaitingScreenId);
            Check(compactOpen.TranslatePoint(new Point(compactOpen.Bounds.Width, compactOpen.Bounds.Height), main) is { } corner &&
                corner.X <= main.Bounds.Width && corner.Y <= main.Bounds.Height, "the matching screen action fits in the compact viewport");
            SelectStatus(browserFilter, "BOUND");
            Check(screens.ItemCount == 0 && clearDirectory.IsEnabled, "no result can be cleared without losing navigation");
            SelectStatus(browserFilter, "LOGIN_RECORDED");
            deviceSearch.Text = access.WaitingScreenId;
            await Until(() => OnlyDirectoryScreen(access.WaitingScreenId), "search matches a binding ID");
            deviceSearch.Text = "后排";
            main.Width = 1160;
            main.Height = 780;
            await OpenDirectoryScreen(access.WaitingScreenId);
            await Until(() => IsOnlyScreenVisible(access.WaitingScreenId), "device directory reaches the exact binding and hides sibling cards");
            Check(Find<TextBlock>(main, "ClassWorkspaceTitle").Text == "后排待接入" &&
                !Find<Button>(main, "OpenClassRosterButton").IsEffectivelyVisible, "the screen title names the binding and keeps class actions off the device page");
            Check(nativeRecord.Content is DeviceEvidence { State: "AWAITING_PAIRING", HasRecord: false } &&
                browserRecord.Content is DeviceEvidence { State: "LOGIN_RECORDED", HasRecord: true }, "the same binding shows independent dated Banjian and Tools evidence");
            await Capture(main, output, "02b-single-screen-evidence");
            var approve = Find<Button>(main, "OpenScreenApprovalButton");
            Check(approve.IsEffectivelyVisible, "a waiting binding offers a scoped approval");
            Click(approve);
            var connect = await AcademicPageAsync<DeviceConnectionsView>(main);
            await Until(() => Find<TabControl>(connect, "ConnectionTabs").SelectedIndex == 1 &&
                Find<TextBlock>(connect, "ApprovalScopeText").Text?.Contains("后排待接入") == true &&
                Find<TextBox>(connect, "ConnectionCode").IsEffectivelyEnabled, "short code input targets the waiting screen");
            await Capture(main, output, "02c-pairing");
            Click(Find<Button>(connect, "ConnectionExit"));
            await Until(() => approve.IsFocused, "approval returns to its exact source");
            var other = Find<ItemsControl>(main, "OtherScreens");
            Button? Sibling(string id) => other.GetVisualDescendants().OfType<Button>()
                .FirstOrDefault(b => b.Tag is OverviewScreenItem x && x.ScreenId == id);
            await Until(() => Sibling(access.ReadyScreenId) != null, "sibling available");
            Click(Sibling(access.ReadyScreenId)!);
            await Until(() => IsOnlyScreenVisible(access.ReadyScreenId) && nativeRecord.Content is DeviceEvidence { State: "REPORTED" } &&
                Sibling(access.WaitingScreenId) != null && !approve.IsEffectivelyVisible, "switching bindings replaces status and actions");
            await Capture(main, output, "02d-sibling");
            var deviceButton = Find<StackPanel>(main, "ScreenCards").GetVisualDescendants().OfType<Button>()
                .Single(b => b.IsEffectivelyVisible && AutomationProperties.GetAutomationId(b)?.StartsWith("Equipment-" + access.ReadyScreenId + "-") == true);
            Click(deviceButton);
            await Until(() => Find<Grid>(main, "EquipmentDetails").IsEffectivelyVisible, "device policy and receipt open inline");
            await Until(() => Find<Border>(main, "EquipmentCard").TranslatePoint(default, main) is { } point &&
                point.Y > 0 && point.Y < main.Bounds.Height / 2, "device details scroll into the viewport after loading");
            await Capture(main, output, "02e-equipment");
            main.Width = 740;
            main.Height = 480;
            Find<ScrollViewer>(main, "ClassWorkspaceScroll").ScrollToHome();
            await Capture(main, output, "02f-narrow");
            main.Width = 1160;
            main.Height = 780;
            Click(Find<Button>(main, "ReturnToDeviceDirectoryButton"));
            await Until(() => screenDirectory.IsEffectivelyVisible && OnlyDirectoryScreen(access.WaitingScreenId) &&
                screens.GetVisualDescendants().OfType<Button>().Any(b => b.IsFocused && b.Tag is OverviewScreenItem x && x.ScreenId == access.WaitingScreenId),
                "sibling switching preserves the original filtered row");
            await OpenDirectoryScreen(access.WaitingScreenId);
            await Until(() => IsOnlyScreenVisible(access.WaitingScreenId), "reopen the original screen");
            await Command("fail");
            Click(Find<Button>(main, "RefreshButton"));
            await Until(() => IsOnlyScreenVisible(access.WaitingScreenId) && nativeRecord.Content is DeviceEvidence { State: "UNKNOWN" } &&
                browserRecord.Content is DeviceEvidence { State: "UNKNOWN" } && Find<TextBlock>(main, "ScreenEvidenceTime").Text?.Contains("待核对") == true &&
                !Find<ProgressBar>(main, "WorkspaceProgress").IsVisible,
                "refresh drops prior status when the server cannot verify the detail");
            Click(Find<Button>(main, "RefreshButton"));
            await Until(() => IsOnlyScreenVisible(access.WaitingScreenId) && browserRecord.Content is DeviceEvidence { State: "LOGIN_RECORDED" },
                "retry restores server evidence");
            Click(Find<Button>(main, "OpenScreenClassButton"));
            Check(classes.IsEffectivelyVisible && (classes.SelectedItem as Classroom)?.Id == access.ClassEightId &&
                Find<Button>(main, "OpenClassRosterButton").IsEffectivelyVisible,
                "the screen's class link opens the original class with its operations available");
            var frontEntry = main.GetVisualDescendants().OfType<Button>().Single(button =>
                AutomationProperties.GetAutomationId(button) == "ClassScreenDetails-" + access.ReadyScreenId);
            Click(frontEntry);
            await Until(() => IsOnlyScreenVisible(access.ReadyScreenId) && nativeRecord.Content is DeviceEvidence { State: "REPORTED", HasRecord: true },
                "class opens the same detail on the neighboring binding");
            Click(Find<Button>(main, "ReturnToDeviceDirectoryButton"));
            await Until(() => screenDirectory.IsEffectivelyVisible && OnlyDirectoryScreen(access.WaitingScreenId) &&
                screens.GetVisualDescendants().OfType<Button>().Any(b => b.IsFocused && b.Tag is OverviewScreenItem item && item.ScreenId == access.WaitingScreenId),
                "the originating directory row regains focus with all three filters preserved");
            Click(clearDirectory);
            SelectStatus(nativeFilter, "REPAIR_REQUIRED");
            await Until(() => OnlyDirectoryScreen(access.RestoredScreenId), "repair filter locates the original binding across classes");
            await OpenDirectoryScreen(access.RestoredScreenId);
            await Until(() => IsOnlyScreenVisible(access.RestoredScreenId) && nativeRecord.Content is DeviceEvidence { State: "REPAIR_REQUIRED" } evidence &&
                evidence.Record?.StartsWith("原设备 ") == true, "detail labels the previous device's actual report");
            Click(Find<Button>(main, "ReturnToDeviceDirectoryButton"));
            await Until(() => screenDirectory.IsEffectivelyVisible && OnlyDirectoryScreen(access.RestoredScreenId), "repair scope is retained");
            Click(clearDirectory);
            Click(overviewNav);
            await Until(() => Has("SCREEN_AWAITING_PAIRING", screen: access.WaitingScreenId), "overview retains the expanded queue");
            filter.SelectedIndex = 2;
            await OpenTask("SCREEN_AWAITING_PAIRING", screen: access.WaitingScreenId);
            await Until(() => goBack.IsEffectivelyVisible &&
                Find<TextBlock>(main, "AdmissionScope").Text?.Contains("后排待接入") == true, "the exact rear screen admission is opened");
            Check(classes.SelectedItem is Classroom {Id: var selected} && selected == access.ClassEightId, "the target class is selected by ID");
            await Capture(main, output, "03-exact-screen");
            Click(goBack);
            await Until(() => Has("ADMIN_CLASS_WITHOUT_SCREEN", access.ClassSevenId), "return re-reads the original school");
            Check(filter.SelectedIndex == 2 && IsOnlyScreenVisible(access.WaitingScreenId) == false,
                "return keeps the device filter and leaves the detail");
            await Until(() => tasks.GetVisualDescendants().OfType<Button>().Any(button => button.IsFocused &&
                button.Tag is OverviewTaskItem row && row.Task.ScreenId == access.WaitingScreenId),
                "the originating task regains keyboard focus");
            filter.SelectedIndex = 0;
            Click(classesNav);
            await Until(() => classes.IsEffectivelyVisible && classes.ItemCount > 0, "class directory remains a separate workspace");
            // The prior screen may already have selected this class. Exercise a fresh directory selection.
            classes.SelectedIndex = -1;
            classes.SelectedItem = classes.Items.Cast<Classroom>().Single(room => room.Id == access.ClassEightId);
            Check(IsScreenVisible(access.WaitingScreenId) && IsScreenVisible(access.ReadyScreenId), "both screens remain reachable from the class workspace");
            foreach (var name in new[] { "OpenClassCreationButton", "OpenTeachingButton", "OpenClassRosterButton",
                "OpenSubjectSetupButton", "OpenClassMaintenanceButton", "OpenClassStudyButton", "OpenClassScreenDirectoryButton" })
                Check(Find<Button>(main, name).IsEffectivelyVisible && Find<Button>(main, name).IsEnabled, "reachable legacy entry " + name);
            Check(classTitle.Text == "高二（8）班" && classContext.Text?.Contains("G2-8") == true, "class heading identifies the selected class and its code");
            var schoolAffairs = Find<Button>(main, "OpenSchoolAffairsButton");
            var termsEntry = Find<Button>(main, "OpenTermPreparationButton");
            await Capture(main, output, "class-home", includeFrame: true);
            Check(!Find<Grid>(main, "SchoolAffairsPage").IsEffectivelyVisible && schoolAffairs.IsEffectivelyVisible &&
                classTitle.IsEffectivelyVisible, "class home keeps school-wide commands separate");
            Click(schoolAffairs);
            await Until(() => termsEntry.IsEffectivelyVisible && !classTitle.IsEffectivelyVisible, "school affairs has a separate page");
            await Capture(main, output, "school-affairs", includeFrame: true);
            Click(Find<Button>(main, "ReturnToClassHomeButton"));
            await Until(() => classTitle.IsEffectivelyVisible && (classes.SelectedItem as Classroom)?.Id == access.ClassEightId,
                "returning to class home retains the original class");
            var selectedClassRow = OutlineOf(classes, classes.SelectedIndex);
            Check(selectedClassRow.CornerRadius.TopLeft >= 8 && selectedClassRow.BorderThickness.Left > 0 &&
                Find<Border>(main, "ClassHeader").CornerRadius.TopLeft >= 8, "class entries and the class summary have rounded outlines");
            Application.Current!.RequestedThemeVariant = ThemeVariant.Dark;
            await Capture(main, output, "class-home-dark");
            Application.Current.RequestedThemeVariant = ThemeVariant.Light;
            classQuery.Text = "高二 g2-8";
            await Until(() => classes.ItemCount == 1 && (classes.SelectedItem as Classroom)?.Id == access.ClassEightId, "class search combines grade and code");
            var rosterEntry = Find<Button>(main, "OpenClassRosterButton");
            var refreshClasses = Find<Button>(main, "RefreshClassDirectoryButton");
            await Command("devicepagefailed");
            Click(refreshClasses);
            await Until(() => classes.SelectedItem is Classroom room && room.Id == access.ClassEightId &&
                room.Screens.Count == 2 && room.Screens.All(screen => screen.DeviceOverviewUnavailable && screen.Devices.Count == 0),
                "a failed second device page keeps the original class and marks both screens unverified");
            Check(classQuery.Text == "高二 g2-8" && classes.ItemCount == 1 && rosterEntry.IsEffectivelyEnabled,
                "class filter and roster access survive the device directory outage");
            var screenCards = Find<StackPanel>(main, "ScreenCards");
            // ClassPicker keeps its pending row while the detail cards receive the settled device read.
            bool UnverifiedScreens(int page) =>
                screenCards.GetVisualDescendants().OfType<TextBlock>().Count(label =>
                    label.Text?.Contains($"设备状态暂不可用 · 第 {page} 页读取失败") == true) == 2 &&
                !screenCards.GetVisualDescendants().OfType<Button>().Any(button => Equals(button.Content, "配置口令接入"));
            await Until(() => UnverifiedScreens(2),
                "an incomplete device list is never presented as a confirmed unpaired screen");
            Click(rosterEntry);
            var rosterPage = await AcademicPageAsync<ClassRosterView>(main);
            Check(TopLevel.GetTopLevel(rosterPage) == main, "class roster opens in the same main window");
            Click(Find<Button>(rosterPage, "CloseRosterButton"));
            await Until(() => rosterEntry.IsFocused && classes.ItemCount == 1 && (classes.SelectedItem as Classroom)?.Id == access.ClassEightId,
                "roster returns focus without clearing the class filter");
            await Capture(main, output, "class-with-device-service-down", includeFrame: true);
            await Command("devicedenied");
            Click(refreshClasses);
            await Until(() => classes.SelectedItem is Classroom { Id: var selectedId } && selectedId == access.ClassEightId &&
                UnverifiedScreens(1),
                "device-only denial preserves authoritative registrations without offering pairing");
            await Command("structurefailed");
            Click(refreshClasses);
            await Until(() => Find<TextBlock>(main, "ClassListMessage").Text?.Contains("读取失败") == true &&
                classes.ItemCount == 0 && classes.SelectedItem is null, "failed class structure clears class data");
            Click(refreshClasses);
            await Until(() => classes.Items.OfType<Classroom>().Any(room => room.Id == access.ClassEightId), "class restored");
            classes.SelectedItem = classes.Items.OfType<Classroom>().Single(room => room.Id == access.ClassEightId);
            await Until(() => screenCards.GetVisualDescendants().OfType<Button>().Any(button =>
                AutomationProperties.GetAutomationId(button)?.StartsWith("Equipment-" + access.ReadyScreenId + "-") == true),
                "refresh reads the confirmed front screen by ID");
            var teacherEntry = Find<Button>(main, "OpenTeachingButton");
            Click(teacherEntry);
            var teaching = await AcademicPageAsync<TeachingView>(main);
            Check(ReferenceEquals(TopLevel.GetTopLevel(teaching), main), "teaching opens in the same window from the same class");
            Click(Find<Button>(teaching, "CloseTeachingButton"));
            await Until(() => teacherEntry.IsFocused, "return restores focus to class teaching entry");
            await Until(() => teacherEntry.IsFocused && (classes.SelectedItem as Classroom)?.Id == access.ClassEightId,
                "teaching returns to the same class and its action");
            var study = Find<Button>(main, "OpenClassStudyButton");
            Click(study);
            Check(Find<ClassStudyView>(main, "StudyWorkspace").IsEffectivelyVisible, "the existing study page opens");
            Click(Find<Button>(main, "ReturnFromClassStudyButton"));
            Click(Find<Button>(main, "OpenSchoolAuditButton"));
            Check(Find<SchoolAuditView>(main, "SchoolAuditWorkspace").IsEffectivelyVisible, "audit remains available from the shell");
            Click(overviewNav);
            await Until(() => Has("ADMIN_CLASS_WITHOUT_SCREEN", access.ClassSevenId), "overview reload after changing workspaces");

            await OpenTask("ADMIN_CLASS_WITHOUT_SCREEN", access.ClassSevenId);
            var prepare = Find<Button>(main, "PrepareFirstScreenButton");
            await Until(() => prepare.IsEffectivelyVisible && goBack.IsEffectivelyVisible, "open the existing first-screen registration");
            Check(classes.SelectedItem is Classroom room && room.Id == access.ClassSevenId && room.Screens.Count == 0,
                "no write occurred just by opening the task");
            Check(string.IsNullOrEmpty(classQuery.Text), "an exact overview target outside the prior filter is revealed");
            await Command("holdregistration");
            Click(prepare);
            await Command("held");
            classQuery.Text = "G2-8";
            await Until(() => classes.SelectedItem is null && classes.ItemCount == 1, "a filter may hide a class awaiting its registration receipt");
            await Command("release");
            var firstScreenFeedback = Find<TextBlock>(main, "FirstScreenFeedback");
            await Until(() => firstScreenFeedback.Text?.Contains("教室大屏已登记") == true, "the original request retains its receipt while filtered out");
            Check(classes.SelectedItem is null && !firstScreenFeedback.IsEffectivelyVisible, "a late receipt does not change the filtered view");
            classQuery.Clear();
            await Until(() => classes.Items.Cast<Classroom>().Any(room => room.Id == access.ClassSevenId), "reveal the registered class");
            classes.SelectedItem = classes.Items.Cast<Classroom>().First(room => room.Id == access.ClassSevenId);
            var checkRegistration = Find<Button>(main, "RefreshFirstScreenButton");
            await Until(() => checkRegistration.IsEffectivelyVisible && !prepare.IsEffectivelyVisible, "reopening the class offers readback of its registration");
            Click(checkRegistration);
            await Until(() => Find<TextBlock>(main, "AdmissionScope").Text?.Contains("（7）") == true, "registered record opens its existing admission view");
            var sevenScreen = ((Classroom)classes.SelectedItem!).Screens.Single().Id;
            Click(goBack);
            await Until(() => Has("SCREEN_AWAITING_PAIRING", access.ClassSevenId, sevenScreen) &&
                !Has("ADMIN_CLASS_WITHOUT_SCREEN", access.ClassSevenId), "registration changes the next step without claiming a connection");
            await Capture(main, output, "04-after-registration");
            Click(devicesNav);
            await Until(() => screenDirectory.IsEffectivelyVisible && screens.Items.OfType<OverviewScreenItem>().Any(r => r.ScreenId == sevenScreen),
                "registration appears in the directory");
            SelectStatus(nativeFilter, "AWAITING_PAIRING");
            Check(screens.Items.OfType<OverviewScreenItem>().Select(r => r.ScreenId).Order().SequenceEqual(new[] { sevenScreen, access.WaitingScreenId }.Order()),
                "both pending screens in different classes are visible together");
            await Capture(main, output, "04a-cross-class-pairing");
            await OpenDirectoryScreen(sevenScreen);
            await Until(() => IsOnlyScreenVisible(sevenScreen) && (classes.SelectedItem as Classroom)?.Id == access.ClassSevenId,
                "second class opens its own pending screen");

            await Command("pair");
            Click(Find<Button>(main, "ReturnToDeviceDirectoryButton"));
            await Until(() => screenDirectory.IsEffectivelyVisible && OnlyDirectoryScreen(access.WaitingScreenId) && deviceSearch.IsFocused,
                "after pairing the original filter re-reads KV and restores focus when the completed row has gone");
            Click(clearDirectory);
            Click(overviewNav);
            await Until(() => Has("SCREEN_AWAITING_REPORT", access.ClassSevenId, sevenScreen), "authenticated terminal is paired without a first report");
            await Command("renew");
            Click(refresh);
            await Until(() => Has("SCREEN_AWAITING_REPORT", access.ClassSevenId, sevenScreen), "a renewed session on a newly paired device still awaits the first report");
            await OpenTask("SCREEN_AWAITING_REPORT", access.ClassSevenId, sevenScreen);
            await Until(() => goBack.IsEffectivelyVisible && main.GetVisualDescendants().OfType<Border>()
                .Any(card => AutomationProperties.GetAutomationId(card) == "SchoolScreen-" + sevenScreen && card.IsEffectivelyVisible),
                "pending report opens the right binding");
            Click(goBack);
            await Until(() => Has("SCREEN_AWAITING_REPORT", access.ClassSevenId, sevenScreen), "report task stays pending after return");
            await Capture(main, output, "05-awaiting-report");

            await Command("report");
            Click(refresh);
            await Until(() => screens.Items.Cast<OverviewScreenItem>().Any(row => row.Title.Contains("（7）") &&
                row.Native is { State: "REPORTED", HasRecord: true }), "effective report time appears");
            Check(!Has("SCREEN_AWAITING_REPORT", access.ClassSevenId, sevenScreen) && Has("SCREEN_AWAITING_PAIRING", screen: access.WaitingScreenId),
                "only the task for the reported screen clears");
            await Command("restart");
            Click(refresh);
            await Until(() => screens.Items.Cast<OverviewScreenItem>().Any(row => row.Title.Contains("（7）") &&
                row.Native.State == "REPORTED"), "Host session renewal does not resurrect the finished task");
            Click(devicesNav);
            await Until(() => screenDirectory.IsEffectivelyVisible && screens.ItemCount > 1, "open directory after a first report");
            await Capture(main, output, "06-reported-and-restarted");
            Application.Current.RequestedThemeVariant = ConsoleHighContrast.Dark;
            await Capture(main, output, "06a-directory-high-contrast");
            Application.Current.RequestedThemeVariant = ThemeVariant.Light;
            SelectStatus(nativeFilter, "REPORTED");
            deviceSearch.Text = "高二";
            Click(overviewNav);
            await Until(() => Has("SCREEN_AWAITING_PAIRING", screen: access.WaitingScreenId), "back to overview queue");

            await Command("fail");
            Click(refresh);
            await Until(() => View<TextBlock>("OverviewFeedback").Text?.Contains("待核对") == true, "overview read failure");
            Check(tasks.ItemCount == 0 && !View<StackPanel>("OverviewResults").IsVisible, "failure hides old observations and any completion indicator");
            await Capture(main, output, "07-read-failed");
            Click(classesNav);
            var inactive = Find<CheckBox>(main, "InactiveClassesFilter");
            inactive.IsChecked = true;
            await Until(() => inactive.IsChecked == true && !Find<ProgressBar>(main, "WorkspaceProgress").IsVisible,
                "the previous school used the inactive filter");
            Click(overviewNav);
            await Until(() => Has("SCREEN_AWAITING_PAIRING", screen: access.WaitingScreenId), "refresh prior to delaying the old school");
            await Command("hold");
            Click(refresh);
            await Command("held");
            classQuery.Text = "上个学校的班";
            picker.Open();
            Check(picker.ScopeMessage.Contains("仅显示已停用") && picker.Results.All(item => !item.IsScreen),
                "inactive-only directory excludes active screen bindings");
            picker.SearchText = "学校总览";
            await Until(() => picker.Results is [{ SchoolId: var id, Destination: ShellDestination.Overview }] && id == access.SchoolId,
                "the inactive directory still offers shortcuts scoped to the previous school");
            SelectSchool(access.OtherSchoolId);
            Check(string.IsNullOrEmpty(classQuery.Text), "switching schools clears the previous class query");
            Check(inactive.IsChecked == false && !picker.IsOpen && string.IsNullOrEmpty(picker.SearchText) &&
                picker.Results.All(item => item.SchoolId != access.SchoolId),
                "switching schools resets the inactive filter and clears the open picker immediately");
            Check(nativeFilter.SelectedIndex == 0 && browserFilter.SelectedIndex == 0 && string.IsNullOrEmpty(deviceSearch.Text),
                "switching schools clears both device filters and the previous school's search");
            await Until(() => tasks.IsEffectivelyVisible, "the new school overview finishes loading");
            await Until(() => Has("NO_ACTIVE_TERM"), "the new school explains no active term");
            await Command("release");
            await Task.Delay(220);
            Check(Has("NO_ACTIVE_TERM") && screens.ItemCount == 0 && !Has("SCREEN_AWAITING_PAIRING", screen: access.WaitingScreenId),
                "the previous school's late overview cannot replace the new one");
            await Capture(main, output, "08-no-active-term");

            await Command("activate");
            Click(refresh);
            await Until(() => Has("TERM_WITHOUT_GRADE") && Has("TERM_WITHOUT_ADMIN_CLASS"), "empty active term offers setup tasks");
            await OpenTask("TERM_WITHOUT_GRADE");
            var setup = await CreationWindow();
            await Until(() => Find<StackPanel>(setup, "GradeCreationFields").IsVisible &&
                Find<TextBox>(setup, "NewGradeName").IsEffectivelyEnabled && Find<TextBox>(setup, "NewGradeName").IsFocused,
                "grade task directly enters the grade form after the term has loaded");
            Find<TextBox>(setup, "NewGradeName").Text = "高一";
            Find<TextBox>(setup, "NewGradeCode").Text = "G1";
            await PressScoped(setup, "SubmitGradeCreationButton");
            await Until(() => Find<ComboBox>(setup, "CreationGrade").SelectedItem is ClassCreationGrade {Code: "G1"}, "grade is created on the server");
            setup.Close();
            await Until(() => !Has("TERM_WITHOUT_GRADE") && Has("TERM_WITHOUT_ADMIN_CLASS"), "returning from grade creation refreshes the setup tasks");
            await OpenTask("TERM_WITHOUT_ADMIN_CLASS");
            setup = await CreationWindow();
            await Until(() => Find<ComboBox>(setup, "CreationGrade").SelectedItem is ClassCreationGrade {Code: "G1"} &&
                Find<Button>(setup, "OpenClassBatchButton").IsEnabled, "class task offers the existing single and batch flows");
            setup.Close();
            SelectSchool(access.SchoolId);
            await Until(() => tasks.IsEffectivelyVisible, "restore the original school before the compact-window check");
            main.Width = 840;
            main.Height = 480;
            await Until(() => Find<Grid>(main, "Workspace").Classes.Contains("compact"), "condense side navigation in a small window");
            var firstTask = tasks.Items.OfType<OverviewTaskItem>().First(row => row.CanOpen);
            await Until(() => tasks.GetVisualDescendants().OfType<Button>().Any(button =>
                button.Tag is OverviewTaskItem item && item.AutomationId == firstTask.AutomationId && button.IsEffectivelyVisible &&
                button.TranslatePoint(default, main) is { } pos && pos.Y >= 0 && pos.Y + button.Bounds.Height <= main.Bounds.Height),
                "the first task's action fits in the compact overview without expanding or scrolling");
            await Capture(main, output, "09-compact-overview", includeFrame: true);
            Click(classesNav);
            await Until(() => classes.Items.Cast<Classroom>().Any(room => room.Id == access.ClassEightId), "the original classes finish loading");
            classes.SelectedItem = classes.Items.Cast<Classroom>().Single(room => room.Id == access.ClassEightId);
            var firstScreenEntry = main.GetVisualDescendants().OfType<Button>().Single(button =>
                AutomationProperties.GetAutomationId(button) == "ClassScreenDetails-" + access.ReadyScreenId);
            await Until(() => firstScreenEntry.TranslatePoint(default, main) is { } p &&
                p.Y > 0 && p.Y + firstScreenEntry.Bounds.Height <= main.Bounds.Height, "first classroom screen action fits on compact class home");
            Check(Find<Button>(main, "OpenClassScreenDirectoryButton").IsEffectivelyVisible, "screen directory stays available after reselecting the class");
            await Capture(main, output, "10-compact-class", includeFrame: true);
            foreach (var entry in new[] { rosterEntry, teacherEntry, Find<Button>(main, "OpenSubjectSetupButton") })
                Check(entry.IsEffectivelyVisible && entry.TranslatePoint(default, main) is { } pos &&
                    pos.X >= 0 && pos.X + entry.Bounds.Width <= main.Bounds.Width &&
                    pos.Y >= 0 && pos.Y + entry.Bounds.Height <= main.Bounds.Height,
                    "compact class home shows the complete " + entry.Name + " action");
            await Command("scale");
            var watch = System.Diagnostics.Stopwatch.StartNew();
            Click(devicesNav);
            await Until(() => screenDirectory.IsEffectivelyVisible && screens.ItemCount >= 204, "the full directory is available for filtering");
            var loadMs = watch.ElapsedMilliseconds;
            await Until(() => screens.GetVisualDescendants().OfType<ListBoxItem>().Any(), "large directory has visible rows");
            int realized = screens.GetVisualDescendants().OfType<ListBoxItem>().Count();
            Check(realized < screens.ItemCount / 2, "the directory virtualizes rows in a short window");
            watch.Restart();
            deviceSearch.Text = "同步教室综合展示大屏";
            await Until(() => screens.ItemCount == 2 && screens.GetVisualDescendants().OfType<Button>().Count(b =>
                b.IsEffectivelyVisible && b.Tag is OverviewScreenItem row && row.Title.Contains("同步教室")) == 2, "both same-name bindings are available");
            var filterMs = watch.ElapsedMilliseconds;
            var twins = screens.Items.Cast<OverviewScreenItem>().ToArray();
            Check(twins.All(row => row.Title.Contains(row.ScreenId)), "both rows identify their distinct binding");
            await Capture(main, output, "11-duplicate-screens");
            await OpenDirectoryScreen(twins[1].ScreenId);
            await Until(() => IsOnlyScreenVisible(twins[1].ScreenId) && Find<TextBlock>(main, "ClassContext").Text?.Contains(twins[1].ScreenId) == true,
                "detail retains the selected same-name screen ID");
            Click(Find<Button>(main, "ReturnToDeviceDirectoryButton"));
            await Until(() => screens.GetVisualDescendants().OfType<Button>().Any(b => b.IsFocused && b.Tag is OverviewScreenItem row && row.ScreenId == twins[1].ScreenId),
                "return restores focus to the same-name screen by ID");
            Console.WriteLine($"Directory measurement: load 204 bindings {loadMs} ms; filter to two visible bindings {filterMs} ms; {realized} realized list items; scale {main.RenderScaling}.");
            await Command("classlist");
            Click(classesNav);
            Click(Find<Button>(main, "RefreshClassDirectoryButton"));
            await Until(() => classes.ItemCount >= 105, "large current-term class directory");
            classQuery.Text = "东区实验班";
            await Until(() => classes.ItemCount == 2, "same-name classes are both available");
            classQuery.Text = "东区 g3-east";
            await Until(() => classes.ItemCount == 1, "search narrows the duplicate by class code");
            classQuery.RaiseEvent(new KeyEventArgs { RoutedEvent = InputElement.KeyDownEvent, Key = Key.Enter, Source = classQuery });
            await Until(() => classes.SelectedItem is Classroom { Code: "G3-EAST" } && classContext.Text?.Contains("高三") == true,
                "Enter selects the intended class by identity");
            classQuery.Text = "不存在的班";
            await Until(() => classes.ItemCount == 0 && classes.SelectedItem is null && !rosterEntry.IsEffectivelyVisible,
                "a no-match search removes actions for the previous class");
            classQuery.Text = "G3-PAUSE";
            inactive.IsChecked = true;
            await Until(() => classes.ItemCount == 1 && classes.Items.OfType<Classroom>().Single().Code == "G3-PAUSE",
                "the retired directory supports code search");
            classes.SelectedIndex = 0;
            await Until(() => classContext.Text?.Contains("已停用") == true && !rosterEntry.IsEffectivelyVisible &&
                Equals(Find<Button>(main, "OpenClassMaintenanceButton").Content, "重新启用"), "retired class exposes its recovery action only");
            await Capture(main, output, "class-retired");
            inactive.IsChecked = false;
            classQuery.Clear();
            await Until(() => classes.Items.OfType<Classroom>().Any(room => room.Id == access.ClassEightId),
                "restore current classes before checking a change of grant");
            Click(overviewNav);
            await Until(() => tasks.ItemCount > 0, "current school overview is ready");
            await Command("gatewaydenied");
            Click(refresh);
            await Until(() => View<TextBlock>("OverviewHeadline").Text == "学校状态待核对", "unverified gateway denial can be retried");
            Check(schools.SelectedItem is School original && original.Id == access.SchoolId, "a gateway error keeps the school selection");
            await Command("revoke");
            await Command("hold");
            Click(refresh);
            await Command("held");
            SelectSchool(access.OtherSchoolId);
            await Until(() => Has("TERM_WITHOUT_ADMIN_CLASS"), "second school remains available");
            await Command("release");
            await Command("restore");
            SelectSchool(access.SchoolId);
            await Until(() => tasks.Items.OfType<OverviewTaskItem>().Any() &&
                classes.Items.OfType<Classroom>().Any(room => room.Id == access.ClassEightId), "fresh original directory and overview");
            picker.Open();
            picker.SearchText = "后排";
            Check(picker.Results.Any(item => item.ScreenId == access.WaitingScreenId), "rear screen visible with the grant");
            await Command("revoke");
            Click(refresh);
            await Until(() => schools.SelectedItem is null && schools.Items.OfType<School>().All(row => row.Id != access.SchoolId),
                "confirmed loss of this school's management grant returns to the school picker");
            Check(!picker.IsOpen && picker.Results.Count == 0 && !picker.IsEnabled && tasks.ItemCount == 0 &&
                classes.ItemCount == 0 && screens.ItemCount == 0, "the revoked school has no searchable classes or screens");
            await Capture(main, output, "12-revoked-school-cleared", includeFrame: true);
            SelectSchool(access.OtherSchoolId);
            await Until(() => Has("TERM_WITHOUT_ADMIN_CLASS"), "same account can continue in its other school");
            Click(classesNav);
            await Until(() => Find<Button>(main, "RefreshClassDirectoryButton").IsEffectivelyVisible, "open the authorized class directory");
            await Command("revokeother");
            Click(Find<Button>(main, "RefreshClassDirectoryButton"));
            await Until(() => schools.SelectedItem is null && schools.ItemCount == 0, "class directory refresh also observes the lost school grant");
            Check(!Find<ProgressBar>(main, "WorkspaceProgress").IsVisible && !picker.IsEnabled, "no class load is pending after leaving the scope");
            Check(!schools.IsEnabled && Find<Button>(main, "LogoutButton").IsFocused &&
                Find<TextBlock>(main, "SchoolSelectionMessage").Text?.Contains("没有可选的学校") == true,
                "the final grant loss offers an actionable way to sign in again");
            await Capture(main, output, "13-no-remaining-school", includeFrame: true);
            Finish("PASS: Windows shell, cross-class dual-status filters, binding search, shared class and directory detail, independent dated Banjian and Tools evidence, filtered return and keyboard focus, registration → pairing → report, failed and late reads, legacy entries, compact and high-contrast views.", 0);
        }
        catch (Exception error) { Finish("FAIL: " + error, 1); }

        T View<T>(string name) where T : Control => view.FindControl<T>(name) ?? throw new InvalidDataException(name);
        static ContentPresenter OutlineOf(ListBox list, int index)
        {
            var item = list.ContainerFromIndex(index) ?? throw new InvalidDataException("Missing list item");
            return item.GetVisualDescendants().OfType<ContentPresenter>().First(presenter => presenter.TemplatedParent == item);
        }
        void SelectSchool(string id) => schools.SelectedItem = schools.Items.Cast<School>().Single(school => school.Id == id);
        bool Matches(OverviewTaskItem item, string code, string? room, string? screen) =>
            item.Task.Code == code && (room is null || item.Task.ClassId == room) && (screen is null || item.Task.ScreenId == screen);
        bool Has(string code, string? room = null, string? screen = null) =>
            tasks.Items.Cast<OverviewTaskItem>().Any(item => Matches(item, code, room, screen));
        async Task OpenTask(string code, string? room = null, string? screen = null)
        {
            var item = tasks.Items.Cast<OverviewTaskItem>().First(row => Matches(row, code, room, screen));
            tasks.ScrollIntoView(item);
            Button? action = null;
            await Until(() => (action = tasks.GetVisualDescendants().OfType<Button>().FirstOrDefault(button =>
                ReferenceEquals(button.Tag, item) && button.IsEffectivelyVisible)) is not null, "real task control " + code);
            Click(action!);
        }
        bool IsScreenVisible(string id) => main.GetVisualDescendants().OfType<Border>().Any(card =>
            card.IsEffectivelyVisible && AutomationProperties.GetAutomationId(card) == "SchoolScreen-" + id);
        bool IsOnlyScreenVisible(string id) => IsScreenVisible(id) &&
            main.GetVisualDescendants().OfType<Border>().Count(card =>
                card.IsEffectivelyVisible && AutomationProperties.GetAutomationId(card)?.StartsWith("SchoolScreen-", StringComparison.Ordinal) == true) == 1;
        bool OnlyDirectoryScreen(string id) => screens.Items.OfType<OverviewScreenItem>().ToArray() is [var row] && row.ScreenId == id;
        static void SelectStatus(ComboBox box, string status) =>
            box.SelectedItem = box.Items.OfType<ComboBoxItem>().Single(item => Equals(item.Tag, status));
        async Task OpenDirectoryScreen(string id)
        {
            var row = screens.Items.Cast<OverviewScreenItem>().Single(item => item.ScreenId == id);
            screens.ScrollIntoView(row);
            Button? action = null;
            await Until(() => (action = screens.GetVisualDescendants().OfType<Button>().FirstOrDefault(button =>
                ReferenceEquals(button.Tag, row) && button.IsEffectivelyVisible)) is not null, "open the exact directory screen");
            Click(action!);
        }
        async Task Command(string action)
        {
            using var reply = await control.PostAsync("/__school-overview/" + action, null);
            Check(reply.IsSuccessStatusCode, "isolated fixture command " + action);
        }
        async Task<ClassCreationView> CreationWindow()
        {
            return await AcademicPageAsync<ClassCreationView>(main);
        }
        void Finish(string message, int exitCode)
        {
            File.WriteAllText(Path.Combine(output, "result.txt"), message);
            Console.WriteLine(message);
            desktop.Shutdown(exitCode);
        }
    }

    private static Button DeviceDirectoryManagement(SchoolDeviceDirectoryView directory) =>
        Find<Button>(directory, "DeviceDirectoryManagement");

    private static async Task ClickDeviceDirectoryAction(SchoolDeviceDirectoryView directory, string id)
    {
        Button opener = DeviceDirectoryManagement(directory);
        await Until(() => opener.IsEffectivelyVisible && opener.IsEffectivelyEnabled, "the device management menu is available");
        var menu = (Flyout)opener.Flyout!;
        menu.ShowAt(opener);
        var panel = (Control)menu.Content!;
        Button? action = null;
        await Until(() => (action = panel.GetVisualDescendants().OfType<Button>().SingleOrDefault(button =>
            AutomationProperties.GetAutomationId(button) == id || button.Name == id)) is { IsEffectivelyVisible: true, IsEffectivelyEnabled: true },
            "device management action " + id);
        Click(action!);
    }

    private static void CheckDirectoryHeader(SchoolDeviceDirectoryView directory)
    {
        var title = Find<TextBlock>(directory, "DeviceDirectoryHeading");
        var menu = DeviceDirectoryManagement(directory);
        var refresh = Find<Button>(directory, "DeviceDirectoryRefresh");
        Check(title.Text == "教室设备" && title.IsEffectivelyVisible && title.TextLayout.TextLines.All(line => !line.HasCollapsed && !line.HasOverflowed) &&
            title.TextLayout.Width <= title.Bounds.Width + 1 && menu.IsEffectivelyVisible && refresh.IsEffectivelyVisible &&
            menu.Bounds.Height >= 40 && refresh.Bounds.Width >= 40 && refresh.Bounds.Height >= 40 &&
            menu.TranslatePoint(new Point(menu.Bounds.Width, 0), directory) is { } right && right.X <= directory.Bounds.Width,
            "the complete directory title, single management menu and refresh fit with touch-size actions");
    }

    private static void CheckDirectoryWideRow(ListBox screens)
    {
        var item = (ListBoxItem)screens.ContainerFromIndex(0)!;
        var actions = item.GetVisualDescendants().OfType<Button>().Where(button => button.IsEffectivelyVisible).ToArray();
        Check(actions is [var detail, var duty] && detail.Bounds.Height >= 40 && duty.Bounds.Height >= 40 &&
            detail.TranslatePoint(default, item) is { } first && duty.TranslatePoint(default, item) is { } second &&
            Math.Abs(first.Y - second.Y) <= 1 && first.X + detail.Bounds.Width <= second.X + 1 &&
            item.Bounds.Height < 92, "the directory's two wide-row actions share a compact row without overlap");
    }
}
