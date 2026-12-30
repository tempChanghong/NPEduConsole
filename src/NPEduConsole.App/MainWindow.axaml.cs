using System.Globalization;
using System.Net.Http;
using Avalonia;
using Avalonia.Automation;
using Avalonia.Controls;
using Avalonia.Controls.Templates;
using Avalonia.Input;
using Avalonia.Interactivity;
using Avalonia.Media;
using Avalonia.Threading;
using NPEduConsole.Core;
using CoreScreen = NPEduConsole.Core.Screen;

namespace NPEduConsole.App;

public sealed partial class MainWindow : Window
{
    private readonly Dictionary<Button, DeviceSelection> _deviceButtons = new();
    private readonly DeviceOperationJournal _deviceOperationJournal;
    private readonly AccountOperationJournal _accountOperationJournal;
    private readonly PolicyPendingReceiptStore _policyPendingReceipts;
    private ConsoleClient? _client;
    private CancellationTokenSource? _request;
    private School? _school;
    private Classroom? _classroom;
    private DeviceSelection? _device;
    private bool _settingSelection;
    private bool _signingOut;
    private bool _allowClose;
    private bool _closeAfterSignOut;
    private bool _showClassStudy;
    private bool _serverStatusOpen => LoginDiagnosticsHost.Content is not null;

    private sealed record DeviceSelection(string ScreenId, string ScreenName, Device Device);

    public MainWindow() : this(null) { }

    internal MainWindow(string? lastServerFile, string? operationProfilePath = null)
    {
        _lastServerFile = lastServerFile;
        string? profilePath = operationProfilePath ??
            (lastServerFile is null ? null : System.IO.Path.GetDirectoryName(lastServerFile));
        _deviceOperationJournal = new DeviceOperationJournal(profilePath);
        _accountOperationJournal = new AccountOperationJournal(profilePath);
        _policyPendingReceipts = new PolicyPendingReceiptStore(profilePath);
        InitializeComponent();
        SyncThemeMenu();
        ActualThemeVariantChanged += (_, _) => SyncThemeMenu();
        ThemeButton.Flyout!.Opened += (_, _) => SyncThemeMenu();
        SchoolPicker.ItemTemplate = new FuncDataTemplate<School>((school, _) =>
            new TextBlock { Text = SchoolLabel(school), TextTrimming = Avalonia.Media.TextTrimming.CharacterEllipsis });
        ConnectBrowserLogin();
        ClassSearch.TextChanged += ClassSearchChanged;
        ClassSearch.KeyDown += ClassSearchKeyDown;
        MicrophonePicker.ItemTemplate = new FuncDataTemplate<MicrophoneChoice>((choice, _) =>
        {
            var label = new TextBlock { Text = choice?.Label };
            if (choice is not null && choice.Label != choice.Microphone.Name)
                ToolTip.SetTip(label, choice.Microphone.Id);
            return label;
        });
        _equipmentPoll.Tick += PollEquipment;
        _softwarePoll.Tick += PollSoftware;
        _schoolStatusTimer.Tick += PollSchoolServerStatus;
        StudyWorkspace.SessionExpired += error => ReturnToLoginIfExpired(error);
        ScreenReplacementWorkspace.SessionExpired += error => ReturnToLoginIfExpired(error);
        ScreenReplacementWorkspace.CloseRequested += () => CloseScreenReplacement(restoreFocus: true);
        ScreenReplacementWorkspace.HandoverObserved += RetireReplacedDevice;
        SchoolAuditWorkspace.ServerStatusButton.Click += OpenSchoolServerStatusClicked;
        SchoolAuditWorkspace.OpenSchoolTransferButton.Click += OpenSchoolTransferClicked;
        SchoolAuditWorkspace.SessionExpired += error => ReturnToLoginIfExpired(error);
        SchoolAuditWorkspace.BackRequested += async () =>
        {
            _page = _pageBeforeAudit;
            UpdateShellPage();
            if (_showSchoolOverview) await SchoolOverviewWorkspace.RefreshAsync();
            if (_showSchoolOverview) OpenSchoolOverviewButton.Focus();
            else if (_page == ShellPage.Classes) OpenClassWorkspaceButton.Focus();
            else OpenDeviceDirectoryButton.Focus();
        };
        SchoolOverviewWorkspace.SessionExpired += error => ReturnToLoginIfExpired(error);
        SchoolOverviewWorkspace.AuthorizationLost += AcademicScopeUnavailable;
        SchoolOverviewWorkspace.TaskRequested += async (overview, task) => await OpenSchoolOverviewTaskAsync(overview, task);
        SchoolOverviewWorkspace.SnapshotChanged += OverviewSnapshotChanged;
        SchoolOverviewWorkspace.OpeningRequested += async () => await OpenSchoolOpeningAsync();
        SchoolOverviewWorkspace.DeviceDirectoryRequested += async () => await OpenDeviceDirectoryAsync();
        SchoolOverviewWorkspace.ClassDirectoryRequested += async () => await OpenClassDirectoryAsync();
        SchoolOverviewWorkspace.ClassRequested += async room =>
        {
            if (_showSchoolOverview && room.TermId is { } termId) await OpenShellTargetAsync(room.Id, null, termId);
        };
        DeviceDirectory.RefreshRequested += async () => await SchoolOverviewWorkspace.RefreshAsync();
        DeviceDirectory.DiagnosticsRequested += async (search, anchor) => await ShowDeviceDiagnosticsAsync(search, anchor);
        DeviceDirectory.ConnectionsRequested += async anchor => await ShowDeviceConnectionsAsync(anchor);
        DeviceDirectory.SchoolPresetRequested += async anchor => await ShowSchoolPresetAsync(anchor);
        DeviceDirectory.ActionPolicyRequested += async anchor => await ShowClassroomActionPolicyAsync(anchor);
        DeviceDirectory.WebsitePolicyRequested += async anchor => await ShowWebsitePolicyAsync(anchor);
        DeviceDirectory.ScreenRequested += async (snapshot, row) => await OpenDeviceDirectoryTargetAsync(snapshot, row);
        DeviceDirectory.DutyRequested += async (binding, room, term, anchor) =>
        {
            if (_page == ShellPage.Devices && _client is { } client && _school is { } school)
                await ShowScreenDutyAsync(client, school, binding, room, anchor, scopeTermId: term);
        };
        ObjectPicker.TargetChosen += async item => await OpenSearchTargetAsync(item);
        SizeChanged += (_, args) => ApplyLoginLayout(args.NewSize);
        UpdateShellPage();
        Activated += (_, _) => RefreshAfterWebOverviewTask();
        LoginView.AddHandler(KeyDownEvent, OnLoginKeyDown, RoutingStrategies.Tunnel);
        ConnectSchoolSetup();
        OwnerRecovery.ReturnRequested += ReturnFromOwnerRecovery;
        RestoreLoginServer();
        Opened += (_, _) => (KnownServerRow.IsVisible ? SchoolCode : ServerAddress).Focus();
        Closing += OnClosing;
    }

    private async void LoginClicked(object? sender, RoutedEventArgs args) => await LoginAsync();

    private void OpenServerStatusClicked(object? sender, RoutedEventArgs args)
    {
        if (_serverStatusOpen || _request is not null || _signingOut || _desktopLogin is not null ||
            _client is not null || !LoginView.IsVisible) return;
        StopBrowserDiscovery();
        Password.Clear();
        var view = new ServerStatusView(ServerAddress.Text);
        view.ReturnRequested += () => CloseLoginDiagnostics(restore: true);
        LoginView.IsVisible = OpenFirstSchoolSetup.IsVisible = OpenServerStatusButton.IsVisible = false;
        LoginDiagnosticsHost.Content = view;
        LoginDiagnosticsHost.IsVisible = true;
    }

    private void CloseLoginDiagnostics(bool restore)
    {
        if (LoginDiagnosticsHost.Content is not ServerStatusView page) return;
        page.End();
        page.IsVisible = LoginDiagnosticsHost.IsVisible = false;
        LoginDiagnosticsHost.Content = null;
        if (!restore) return;
        LoginView.IsVisible = OpenFirstSchoolSetup.IsVisible = OpenServerStatusButton.IsVisible = true;
        _ = DiscoverBrowserLoginAsync();
        OpenServerStatusButton.Focus();
    }

    private async void OnLoginKeyDown(object? sender, KeyEventArgs args)
    {
        if (args.Key != Key.Enter || !LoginView.IsVisible || !LoginButton.IsEffectivelyEnabled) return;
        if (args.Source == ServerAddress)
        {
            args.Handled = true;
            try
            {
                ShowKnownLoginServer(ConsoleClient.NormalizeKvAddress(ServerAddress.Text ?? ""));
                SchoolCode.Focus();
            }
            catch (ConsoleApiException error) { ServerField.ReportError(error.Message); }
            return;
        }
        if (args.Source != SchoolCode && args.Source != Username && args.Source != Password) return;
        args.Handled = true;
        await LoginAsync();
    }

    private async Task LoginAsync()
    {
        if (_request is not null || _signingOut || _client is not null || _desktopLogin is not null || !LoginView.IsVisible) return;
        string address = (ServerAddress.Text ?? "").Trim();
        string schoolCode = (SchoolCode.Text ?? "").Trim();
        string username = (Username.Text ?? "").Trim();
        string password = Password.Text ?? "";
        if (address.Length == 0)
        {
            SetLoginMessage("");
            ServerField.ReportError("请输入完整的服务地址，例如 https://school.example.edu。");
            return;
        }

        if (schoolCode.Length == 0 || username.Length == 0 || password.Length == 0)
        {
            SetLoginMessage("");
            var missing = schoolCode.Length == 0 ? SchoolField : username.Length == 0 ? AccountField : LocalPasswordLoginFields;
            missing.ReportError($"请输入{missing.Header}。");
            return;
        }

        using var request = StartRequest();
        SetLoginMessage("");
        SetLoginBusy(true);
        ConsoleClient? candidate = null;
        try
        {
            candidate = new ConsoleClient(address);
            Password.Clear();
            var schools = await candidate.LoginAsync(schoolCode, username, password, request.Token);
            if (!IsCurrent(request)) return;
            ShowSignedIn(candidate, schools, username);
            candidate = null;
        }
        catch (Exception error) when (IsServiceError(error))
        {
            if (IsCurrent(request))
            {
                if (candidate is null) ServerField.ReportError(ServiceMessage(error));
                else SetLoginMessage(ServiceMessage(error));
            }
        }
        finally
        {
            if (candidate is not null) await ReleaseLoginClientAsync(candidate);
            if (FinishRequest(request))
            {
                SetLoginBusy(false);
                if (_client is not null)
                {
                    FocusSchoolSelection();
                }
                else (candidate is null ? ServerAddress : Password).Focus();
            }
        }
    }

    private void ShowSignedIn(ConsoleClient candidate, IReadOnlyList<School> schools, string accountName)
    {
        _client = candidate;
        ShowKnownLoginServer(candidate.ServerUri);
        RememberLoginServer(candidate.ServerUri);
        StopBrowserDiscovery();
        _settingSelection = true;
        SchoolPicker.ItemsSource = schools;
        _settingSelection = false;
        SchoolPicker.IsEnabled = true;
        AccountName.Text = accountName;
        LoginShell.IsVisible = LoginView.IsVisible = false;
        UpdateShellPage();
        SchoolSelectionMessage.Text = "请在顶部选择有权管理的学校。";
        Workspace.IsVisible = AccountBar.IsVisible = true;
        _ = RefreshSchoolServerStatusAsync();
        ClassListMessage.Text = "请先选择学校。";
        SetWorkspaceMessage("请选择学校和班级。");
    }

    private void FocusSchoolSelection()
    {
        SchoolPicker.Focus();
        if (SchoolPicker.ItemCount == 1) SchoolPicker.SelectedIndex = 0;
    }

    private async void SchoolChanged(object? sender, SelectionChangedEventArgs args)
    {
        if (!_settingSelection && _client is not null)
        {
            if (!CanLeaveAcademicWorkspace())
            {
                _settingSelection = true;
                SchoolPicker.SelectedItem = _school;
                _settingSelection = false;
                return;
            }
            await ChangeSchoolAsync(SchoolPicker.SelectedItem as School);
        }
    }

    private Task<bool> ChangeSchoolAsync(School? school)
    {
        _showClassStudy = false;
        _page = ShellPage.Overview;
        _openingDeviceReturn = null;
        CloseScreenReplacement();
        CloseSchoolProfile();
        CloseScreenDuty();
        CloseScreenExam();
        CloseDeviceRunReports();
        CloseTermPreparation();
        _classOrigin = null;
        _deviceOrigin = null;
        _detailScreenId = null;
        SetInactiveClassesFilter(false);
        DeviceDirectory.ResetSearch();
        SetSearchRooms([], school is null ? "请先选择学校。" : "正在读取该学校的班级和大屏。");
        _overviewJourney = false;
        _overviewNavigation = null;
        _overviewWebReturn = null;
        return LoadSchoolAsync(school);
    }

    private async Task<bool> LoadSchoolAsync(School? school, string? restoredClass = null,
        DeviceSelection? restoredDevice = null, bool selectDefaultDevice = true, bool requireDeviceEvidence = false, ClassroomDirectory? verifiedDirectory = null)
    {
        if (_client is not { } client) return false;
        using var request = StartRequest();
        if (_firstScreen is { } preparation && (preparation.State == FirstScreenState.Finished ||
            preparation.School != school || preparation.ClassId != restoredClass)) ResetFirstScreen();
        if (_school != school)
        {
            _schoolAffairsSelected = false;
            _overviewTerm = null;
            SchoolAffairsNotice.IsVisible = false;
            _directoryTermId = null;
            _directoryClasses = null;
            ClassSearch.Clear();
            ChangeClassCreationSchool(school);
            ResetClassMaintenance();
        }
        _school = school;
        InactiveClassesFilter.IsEnabled = school is not null;
        ClassSearch.IsEnabled = school is not null;
        var originalGrade = DirectoryGrade.SelectedItem;
        string? originalSearch = ClassSearch.Text;
        bool inactiveOnly = InactiveClassesFilter.IsChecked == true;
        OpenClassCreationButton.IsEnabled = school is not null;
        UpdateShellPage();
        RefreshButton.IsEnabled = school is not null;
        ClearClassDirectory();
        SetClassroom(null);
        ClassListMessage.Text = school is null ? "请先选择学校。" : "正在读取班级…";
        ClassListMessage.IsVisible = true;
        if (school is null)
        {
            WorkspaceProgress.IsVisible = false;
            SetWorkspaceMessage("请选择学校和班级。");
            FinishRequest(request);
            return false;
        }

        if (inactiveOnly) SetSearchRooms([], "仅显示已停用班级。请切回启用班级后查找大屏。");
        else if (verifiedDirectory is null) SetSearchRooms([], "正在读取该学校的班级和大屏。");
        WorkspaceProgress.IsVisible = true;
        SetWorkspaceMessage("正在读取该学校的班级…");
        Classroom? selected = null;
        ClassroomDirectory? directory = null;
        bool loaded = false;
        try
        {
            IReadOnlyList<Classroom> rooms = inactiveOnly
                ? (await client.GetInactiveCurrentClassesAsync(school.Id, request.Token)).Select(row =>
                    new Classroom(row.Id, row.Name, row.GradeName, []) { TermId = row.TermId, Code = row.Code, IsActive = false }).ToArray()
                : (directory = verifiedDirectory ?? await client.GetClassroomDirectoryAsync(school.Id, request.Token)).Rooms;
            if (!IsCurrent(request)) return false;
            var termId = directory?.TermId ?? rooms.FirstOrDefault()?.TermId;
            bool termChanged = _directoryTermId != termId;
            if (_directoryTermId is not null && termChanged) ClassSearch.Clear();
            _directoryTermId = termId;
            bool reveal = originalSearch == ClassSearch.Text && originalGrade == DirectoryGrade.SelectedItem;
            BindDirectoryGrades(rooms, termChanged || _directoryTermId is null);
            _directoryClasses = rooms;
            selected = FilterClassDirectory(restoredClass, revealTarget: reveal);
            SetWorkspaceMessage(rooms.Count == 0 ? ClassListMessage.Text : "请选择班级。");
            if (!inactiveOnly) SetSearchRooms(rooms, rooms.Count == 0 ? "当前学期没有可检索的行政班。" : "");
            loaded = true;
        }
        catch (Exception error) when (IsServiceError(error))
        {
            if (IsCurrent(request) && !ReturnToLoginIfExpired(error))
            {
                if (error is ConsoleApiException { StatusCode: 403, Code: "SCHOOL_ADMIN_REQUIRED" } denied)
                {
                    AcademicScopeUnavailable(denied, client, school);
                    return false;
                }
                if (!inactiveOnly) SetSearchRooms([], "班级目录读取失败，请刷新后重试。");
                ClassListMessage.Text = "读取失败，可点击刷新重试。";
                SetWorkspaceMessage(ServiceMessage(error), isError: true);
            }
        }
        finally
        {
            if (FinishRequest(request)) WorkspaceProgress.IsVisible = false;
        }

        if (selected is not null && _client == client && _school == school)
            await SelectClassroomAsync(selected, restoredDevice, userRefresh: restoredDevice is not null, selectDefaultDevice: selectDefaultDevice);
        if (directory is { Rooms.Count: > 0 } && _client == client && _school == school && ReferenceEquals(_directoryClasses, directory.Rooms))
        {
            var evidence = LoadClassroomDeviceEvidenceAsync(client, school, directory);
            if (requireDeviceEvidence) await evidence;
        }
        return loaded;
    }

    private async void ClassChanged(object? sender, SelectionChangedEventArgs args)
    {
        if (!_settingSelection && _client is not null)
        {
            var room = ClassPicker.SelectedItem as Classroom;
            if (room is { } selected && _directoryClasses is { } directory)
                room = directory.FirstOrDefault(candidate => candidate.Id == selected.Id && candidate.TermId == selected.TermId);
            if (room is not null) _schoolAffairsSelected = false;
            if (_firstScreen is { } preparation && !preparation.Matches(room)) ResetFirstScreen();
            await SelectClassroomAsync(room);
        }
    }

    private async Task SelectClassroomAsync(Classroom? room, DeviceSelection? restoredDevice = null, bool userRefresh = false, bool selectDefaultDevice = true)
    {
        CancelRequest();
        WorkspaceProgress.IsVisible = false;
        SetClassroom(room);
        if (room is null)
        {
            SetWorkspaceMessage("请选择班级。");
            return;
        }
        if (!room.IsActive)
        {
            SetWorkspaceMessage("该班已停用。可重新启用原班，再查看学生名单与大屏。");
            return;
        }

        foreach (var screen in room.Screens)
            ScreenCards.Children.Add(BuildScreenCard(screen));
        ScreensHeading.IsVisible = room.Screens.Count > 0;
        ShowClassroomScreenStatus(room);
        ApplyScreenVisibility();
        if (room.DeviceOverviewPending)
        {
            _pendingClassroomDeviceSelection = new(room, restoredDevice, userRefresh, selectDefaultDevice);
            return;
        }
        await SelectPreferredClassroomDeviceAsync(restoredDevice, userRefresh, selectDefaultDevice);
    }

    private void ShowClassroomScreenStatus(Classroom room) =>
        SetWorkspaceMessage(room.Screens.Count > 0 || room.CanPrepareFirstScreen ? "" : room.HasInactiveScreens
            ? "本班有停用的大屏记录，请核对原有大屏。" : room.DeviceOverviewPending
                ? "本班尚无已登记大屏，正在核对设备状态。"
                : room.DeviceOverviewFailedPage is not null ? "设备目录不完整，请刷新班级后再办理首次接入。"
                : "本班暂无可用大屏。可刷新班级，核对当前大屏状态。");

    private Task SelectPreferredClassroomDeviceAsync(DeviceSelection? restoredDevice, bool userRefresh, bool selectDefaultDevice)
    {
        var previous = restoredDevice is null ? null : _deviceButtons.Values.FirstOrDefault(device =>
            device.ScreenId == restoredDevice.ScreenId && device.Device.Id == restoredDevice.Device.Id);
        var available = _page == ShellPage.Screen
            ? _deviceButtons.Values.Where(device => device.ScreenId == _detailScreenId)
            : _deviceButtons.Values;
        var candidates = selectDefaultDevice && (_classroom?.Screens.Count == 1 || _page == ShellPage.Screen)
            ? available.Take(2).ToArray() : [];
        var selected = previous ?? (candidates is [var only] ? only : null);
        return selected is not null ? LoadDeviceAsync(selected, userRefresh: userRefresh) : Task.CompletedTask;
    }

    private Control BuildScreenCard(CoreScreen screen)
    {
        var list = new StackPanel { Spacing = 8 };
        var card = new Border { Child = list, Padding = new Thickness(17, 13), Classes = { "card" }, Focusable = true };
        AutomationProperties.SetAutomationId(card, "SchoolScreen-" + screen.Id);
        _overviewScreenCards[screen.Id] = card;
        var summary = new Grid { ColumnDefinitions = new("*,Auto,Auto"), ColumnSpacing = 8 };
        summary.Children.Add(new TextBlock { Text = ScreenDisplayName(screen), Classes = { "class-screen-name" }, FontSize = ConsoleType.Emphasis, FontWeight = FontWeight.SemiBold,
            TextWrapping = TextWrapping.Wrap, VerticalAlignment = Avalonia.Layout.VerticalAlignment.Center });
        summary.Children.Add(new TextBlock { Text = "绑定设备", Classes = { "screen-devices-heading", "label" }, FontSize = ConsoleType.Section,
            VerticalAlignment = Avalonia.Layout.VerticalAlignment.Center });
        var details = new Button { Content = "查看大屏", Classes = { "action", "class-screen-entry" } };
        AutomationProperties.SetAutomationId(details, "ClassScreenDetails-" + screen.Id);
        AutomationProperties.SetName(details, $"查看大屏：{ScreenDisplayName(screen)}");
        details.Click += async (_, _) =>
        {
            if (_page == ShellPage.Classes && _classroom is { TermId: { } termId } room && IsCurrentCard())
                await OpenShellTargetAsync(room.Id, screen.Id, termId);
        };
        Grid.SetColumn(details, 1);
        summary.Children.Add(details);
        var replacement = BuildScreenReplacementButton(screen);
        Grid.SetColumn(replacement, 2);
        summary.Children.Add(replacement);
        list.Children.Add(summary);
        var web = new Button { Content = "班笺账号", Classes = { "class-link" } };
        AutomationProperties.SetAutomationId(web, "ClassScreenDuty-" + screen.Id);
        web.Click += async (_, _) =>
        {
            if (_client is { } client && _school is { } school && _classroom is { } room && IsCurrentCard())
                await ShowScreenDutyAsync(client, school, screen.Id, room.Id, web, scopeTermId: room.TermId);
        };
        var screenActions = new WrapPanel { ItemSpacing = 7, LineSpacing = 5, Classes = { "class-screen-actions" } };
        screenActions.Children.Add(web);
        var exam = new Button { Content = "考试与放映", Classes = { "class-link" } };
        AutomationProperties.SetAutomationId(exam, "ClassScreenExam-" + screen.Id);
        AutomationProperties.SetName(exam, $"考试与放映 · {ScreenDisplayName(screen)}");
        exam.Click += async (_, _) =>
        {
            if (_classroom is { } room && IsCurrentCard()) await ShowScreenExamAsync(room, screen.Id, exam);
        };
        screenActions.Children.Add(exam);
        list.Children.Add(screenActions);
        var deviceContent = new StackPanel { Spacing = 8 };
        list.Children.Add(deviceContent);
        var parts = new ClassroomScreenParts(screenActions, deviceContent, replacement);
        _classroomScreenParts[screen.Id] = parts;
        RenderClassroomDeviceCard(screen, parts);
        return card;

        bool IsCurrentCard() => ReferenceEquals(_overviewScreenCards.GetValueOrDefault(screen.Id), card);
    }

    private void RenderClassroomDeviceCard(CoreScreen screen, ClassroomScreenParts parts)
    {
        parts.Replacement.Tag = screen;
        var list = parts.Devices;
        list.Children.Clear();
        if (screen.Devices.Count > 0)
        {
            var action = new Button { Content = "现场处置", Classes = { "class-link", "class-screen-entry" } };
            AutomationProperties.SetAutomationId(action, "ClassScreenField-" + screen.Id);
            action.Click += async (_, _) =>
            {
                if (_classroom is { } room && room.Screens.Contains(screen)) await ShowScreenFieldAsync(room, screen, action);
            };
            parts.Actions.Children.Add(action);
        }
        if (screen.DeviceOverviewUnavailable)
        {
            list.Children.Add(new TextBlock { Text = screen.DeviceOverviewPending ? "正在读取设备状态…" :
                _classroom?.DeviceOverviewFailedPage is { } page ? $"设备状态暂不可用 · 第 {page} 页读取失败，请刷新重试。" : "设备状态暂不可用，请刷新核对绑定。",
                TextWrapping = TextWrapping.Wrap, Classes = { "muted" } });
            return;
        }
        if (screen.Devices.Count == 0)
        {
            list.Children.Add(new TextBlock { Text = "该大屏暂无有效绑定设备。", Classes = { "muted" } });
            var configure = new Button { Content = "配置口令接入", Classes = { "action" }, Tag = screen };
            AutomationProperties.SetName(configure, $"配置口令接入：{screen.Name}");
            AutomationProperties.SetAutomationId(configure, "ConfigureClassAdmission-" + screen.Id);
            configure.Click += OpenAdmissionClicked;
            _admissionButtons[screen.Id] = configure;
            list.Children.Add(configure);
        }
        foreach (var device in screen.Devices)
        {
            var row = new StackPanel { Spacing = 4 };
            var heading = new Grid { ColumnDefinitions = new("*,Auto"), ColumnSpacing = 12 };
            heading.Children.Add(new TextBlock { Text = device.Name, TextWrapping = TextWrapping.Wrap, Classes = { "label" } });
            var link = new TextBlock { Text = "设备详情  ›", Classes = { "muted" }, FontSize = ConsoleType.Secondary };
            Grid.SetColumn(link, 1);
            heading.Children.Add(link);
            row.Children.Add(heading);
            row.Children.Add(new TextBlock
            {
                Text = $"{ConnectivityText(device.Connectivity)}  ·  最后上报 {FormatTime(device.LastSeenAt)}",
                Classes = { "muted" },
                FontSize = ConsoleType.Caption
            });
            var button = new Button
            {
                Content = row, HorizontalAlignment = Avalonia.Layout.HorizontalAlignment.Stretch,
                HorizontalContentAlignment = Avalonia.Layout.HorizontalAlignment.Stretch,
                Classes = { "action", "device" }
            };
            AutomationProperties.SetName(button, $"查看设备 {device.Name}");
            AutomationProperties.SetAutomationId(button, $"Equipment-{screen.Id}-{device.Id}");
            ToolTip.SetTip(button, $"设备编号  {device.Id}");
            _deviceButtons.Add(button, new(screen.Id, screen.Name, device));
            button.Click += DeviceClicked;
            list.Children.Add(button);
        }

    }

    private async void DeviceClicked(object? sender, RoutedEventArgs args)
    {
        if (sender is Button button && _deviceButtons.TryGetValue(button, out var selection))
        {
            CloseClassAdmission();
            CloseScreenReplacement();
            await LoadDeviceAsync(selection, scrollIntoView: true);
        }
    }

    private async Task LoadDeviceAsync(DeviceSelection selection, bool scrollIntoView = false,
        bool userRefresh = false, bool background = false)
    {
        if (_client is not { } client || _school is not { } school) return;
        if (!background)
        {
            if (_device != selection) CloseSoftwareMaintenance();
            ResetEquipmentView();
            EquipmentDetails.IsVisible = false;
            WorkspaceProgress.IsVisible = true;
            SetEquipmentStatus("正在读取设备策略和回执…");
        }
        using var request = StartRequest();
        _device = selection;
        foreach (var (button, device) in _deviceButtons)
            button.Classes.Set("selected", device == selection);
        EquipmentCard.IsVisible = true;
        EquipmentDevice.Text = selection.Device.Name;
        RenderMicrophoneActions();
        try
        {
            var equipment = await client.GetEquipmentAsync(school.Id, selection.Device.Id, request.Token);
            if (!IsCurrent(request)) return;
            _equipment = equipment;
            ObserveMicrophoneChange(equipment, userRefresh);
            SetEquipmentStatus(equipment.StatusText);
            SchoolPolicy.Text = equipment.Locked ? "要求锁定" : "未要求锁定";
            MicrophoneName.Text = equipment.MicrophoneName ?? "未指定";
            PublishedVersion.Text = equipment.PublishedRevision.ToString(CultureInfo.InvariantCulture);
            AppliedVersion.Text = equipment.ReceivedAt.HasValue && equipment.AppliedRevision is { } revision
                ? revision.ToString(CultureInfo.InvariantCulture) : "待确认";
            EquipmentReceipt.Text = FormatTime(equipment.ReceivedAt);
            ReportedMicrophone.Text = equipment.ReportedMicrophoneName ?? "暂无具体输入上报";
            EquipmentEditingStatus.Text = equipment.EditingStatusText;
            EquipmentDetails.IsVisible = true;
        }
        catch (Exception error) when (IsServiceError(error))
        {
            if (IsCurrent(request) && !ReturnToLoginIfExpired(error))
            {
                _equipmentReadFailed = true;
                SetEquipmentStatus(ServiceMessage(error), isError: true);
            }
        }
        finally
        {
            if (FinishRequest(request))
            {
                WorkspaceProgress.IsVisible = false;
                RenderMicrophoneActions();
                if (scrollIntoView)
                    Dispatcher.UIThread.Post(() =>
                    {
                        if (_device == selection && EquipmentCard.IsVisible) EquipmentCard.BringIntoView();
                    }, DispatcherPriority.Loaded);
            }
        }
    }

    private async void RefreshClicked(object? sender, RoutedEventArgs args)
    {
        if (_firstScreen is { } preparation && preparation.State != FirstScreenState.Finished)
        {
            await RefreshFirstScreenAsync(preparation);
            return;
        }
        if (_createdClassToOpen is { } created && _client is { } client && _school is { } school)
            await OpenCreatedClassRosterAsync(client, school, created);
        else if (_page == ShellPage.Screen)
            await Task.WhenAll(SchoolOverviewWorkspace.RefreshAsync(), LoadSchoolAsync(_school, _classroom?.Id, _device));
        else await LoadSchoolAsync(_school, _classroom?.Id, _device);
    }

    private async void LogoutClicked(object? sender, RoutedEventArgs args)
    {
        if (CanLeaveAcademicWorkspace()) await SignOutAsync();
    }

    private async void OnClosing(object? sender, WindowClosingEventArgs args)
    {
        if (_allowClose) return;
        if (!CanExitSchoolSetup() || !OwnerRecovery.CanExit) { args.Cancel = true; return; }
        if (!CanLeaveAcademicWorkspace()) { args.Cancel = true; return; }
        if (_desktopLogin is not null || _closingBrowserLogin)
        {
            args.Cancel = true;
            if (_closingBrowserLogin) return;
            _closingBrowserLogin = true;
            await CancelBrowserLoginAsync(restoreFocus: false);
            _closingBrowserLogin = false;
            Close();
            return;
        }
        StopBrowserDiscovery();
        CloseLoginDiagnostics(restore: false);
        OwnerRecovery.Deactivate();
        SchoolConnectionSetup.ClearCheck();
        CloseSchoolSetupView();
        CancelRequest();
        if (_client is null && !_signingOut) return;
        args.Cancel = true;
        _closeAfterSignOut = true;
        if (!_signingOut) await SignOutAsync();
    }

    private async Task SignOutAsync()
    {
        if (_client is not { } client) return;
        _signingOut = true;
        ResetSession();
        SetLoginBusy(true);
        try
        {
            using var deadline = new CancellationTokenSource(TimeSpan.FromSeconds(4));
            await client.LogoutAsync(deadline.Token);
            SetLoginMessage("");
        }
        catch (Exception error) when (IsServiceError(error))
        {
            SetLoginMessage("本机已退出，服务器注销暂未确认。");
        }
        finally
        {
            client.Dispose();
            _signingOut = false;
            SetLoginBusy(false);
            if (_closeAfterSignOut)
            {
                _allowClose = true;
                Dispatcher.UIThread.Post(Close);
            }
            else (string.IsNullOrEmpty(Username.Text) ? Username : Password).Focus();
        }
    }

    private bool ReturnToLoginIfExpired(Exception error)
    {
        if (error is not ConsoleApiException { StatusCode: 401 }) return false;
        var client = _client;
        ResetSession();
        client?.Dispose();
        SetLoginMessage("登录已失效，请重新登录。");
        Password.Focus();
        return true;
    }

    private void ResetSession()
    {
        if (_client is { } endingClient)
        {
            TeachingView.EndSession(endingClient);
            OrganizationImportView.EndSession(endingClient);
            TeacherAllocationView.EndSession(endingClient);
        }
        CancelRequest();
        ResetSchoolServerStatus();
        CloseClassRoster();
        CloseSchoolProfile();
        CloseScreenDuty();
        CloseScreenExam();
        CloseDeviceRunReports();
        CloseTermPreparation();
        ResetClassCreation();
        ResetClassMaintenance();
        ResetFirstScreen();
        _client = null;
        _showClassStudy = false;
        _page = ShellPage.Overview;
        _overviewJourney = false;
        _classOrigin = null;
        _deviceOrigin = null;
        _detailScreenId = null;
        DeviceDirectory.ResetSearch();
        SetSearchRooms([], "");
        _overviewWebReturn = null;
        _overviewNavigation = null;
        CancelMicrophoneChanges();
        CancelSoftwareSession();
        _firstClassSetup = null;
        _openingWebsite = null;
        _openingDeviceReturn = null;
        _school = null;
        _directoryTermId = null;
        ClearClassDirectory();
        ClassSearch.Clear();
        UpdateShellPage();
        _settingSelection = true;
        SchoolPicker.ItemsSource = null;
        _settingSelection = false;
        SetClassroom(null);
        AccountName.Text = null;
        WorkspaceProgress.IsVisible = Workspace.IsVisible = AccountBar.IsVisible = false;
        LoginShell.IsVisible = true;
        LoginView.IsVisible = true;
        Password.Clear();
        _ = DiscoverBrowserLoginAsync();
    }

    private void SetClassroom(Classroom? room)
    {
        if (_classroom?.Id != room?.Id || _classroom?.TermId != room?.TermId) CloseClassRoster();
        OpenTeachingButton.IsVisible = _page != ShellPage.Screen && room?.IsActive == true && room.TermId is not null;
        OpenSubjectSetupButton.IsVisible = OpenTeachingButton.IsVisible;
        OpenClassRosterButton.IsEnabled = room?.IsActive == true;
        OpenClassRosterButton.IsVisible = _page != ShellPage.Screen && room?.IsActive != false;
        OpenClassMaintenanceButton.IsVisible = _page != ShellPage.Screen && room?.TermId is not null;
        OpenClassMaintenanceButton.Content = room?.IsActive == false ? "重新启用" : "编辑班级资料";
        CloseClassAdmission();
        CloseScreenReplacement();
        CloseSoftwareMaintenance();
        ResetEquipmentView();
        _classroom = room;
        _pendingClassroomDeviceSelection = null;
        OpenScreenFieldButton.IsEnabled = false;
        OpenScreenReportsButton.IsEnabled = false;
        ScreenClassPolicies.IsVisible = ScreenEvidenceCard.IsVisible = false;
        _device = null;
        _deviceButtons.Clear();
        _admissionButtons.Clear();
        _overviewScreenCards.Clear();
        _classroomScreenParts.Clear();
        ScreenCards.Children.Clear();
        ScreensHeading.IsVisible = EquipmentCard.IsVisible = EquipmentDetails.IsVisible = false;
        EquipmentDevice.Text = EquipmentStatus.Text = null;
        UpdateStudyWorkspace();
        RenderFirstScreen();
    }

    private void ClassStudyClicked(object? sender, RoutedEventArgs args)
    {
        if (_classroom is null) return;
        _showClassStudy = !_showClassStudy;
        UpdateStudyWorkspace();
    }

    private void SchoolAuditClicked(object? sender, RoutedEventArgs args)
    {
        if (!LeaveAcademicWorkspace()) return;
        if (_showSchoolAudit) return;
        _pageBeforeAudit = _page;
        if (_overviewNavigation is not null)
        {
            _overviewNavigation = null;
            CancelRequest();
        }
        CloseScreenReplacement();
        _page = ShellPage.Audit;
        UpdateShellPage();
    }

    private void UpdateStudyWorkspace()
    {
        bool show = _showClassStudy && _classroom?.IsActive == true;
        if (show) CloseScreenReplacement();
        OpenClassStudyButton.IsVisible = _page != ShellPage.Screen && _classroom?.IsActive == true;

        var screen = _page == ShellPage.Screen ? _classroom?.Screens.FirstOrDefault(item => item.Id == _detailScreenId) : null;
        bool classHome = _page == ShellPage.Classes;
        OpenGradeResponsibilityButton.IsVisible = classHome && !show && _school is not null;
        ClassEmblem.IsVisible = classHome;
        ScreenEmblem.IsVisible = ScreenClassTag.IsVisible = screen is not null;
        ScreenRoomName.Text = screen is null ? "" : ClassroomName(_classroom);
        ToolTip.SetTip(ScreenRoomName, ScreenRoomName.Text);
        ClassHeader.Classes.Set("class-home", classHome && _classroom is not null && !show);
        ClassHeader.Classes.Set("active-class", classHome && _classroom?.IsActive == true);
        ClassTeachingActions.IsVisible = classHome && !show && _classroom?.IsActive == true;
        if (classHome && !show) UpdateClassContext();
        else ClassContext.Text = _classroom is null ? _school?.Name : $"{_school?.Name} / {ClassroomName(_classroom)}";
        if (screen is not null)
            ClassContext.Text = $"{_school?.Name} / {_classroom?.Code ?? _classroom?.Id} / 绑定 {screen.Id}";
        ClassWorkspaceTitle.Text = show ? "本班学校自习" : _page == ShellPage.Screen
            ? screen?.Name ?? "大屏详情" : _classroom?.Name ?? "教务管理";
        ToolTip.SetTip(ClassWorkspaceTitle, ClassWorkspaceTitle.Text);
        ClassDeviceWorkspace.IsVisible = !show;
        StudyWorkspace.IsVisible = show;
        if (show) StudyWorkspace.SetScope(_client, _school?.Id, _classroom?.TermId, _classroom);
        else StudyWorkspace.SetScope(null, null, null, null);
        UpdateClassPane();
        ClassWorkspaceScroll.Offset = default;
    }

    private void UpdateClassContext()
    {
        var room = _classroom;
        string? term = room?.TermId is null ? null :
            _overviewTerm is null ? "当前学期" : _overviewTerm.Id == room.TermId ? _overviewTerm.Name : "学期待核对，请刷新";
        ClassContext.Text = string.Join("  /  ", new[] { _school?.Name, term, room?.GradeName, room?.Code,
            room?.IsActive == false ? "已停用" : null }.Where(value => !string.IsNullOrWhiteSpace(value)));
    }

    private CancellationTokenSource StartRequest()
    {
        CancelRequest();
        return _request = new CancellationTokenSource();
    }

    private bool IsCurrent(CancellationTokenSource request) => ReferenceEquals(_request, request) && !request.IsCancellationRequested;

    private bool FinishRequest(CancellationTokenSource request)
    {
        if (!IsCurrent(request)) return false;
        _request = null;
        return true;
    }

    private void CancelRequest()
    {
        var request = _request;
        _request = null;
        request?.Cancel();
    }

    private void SetLoginBusy(bool busy)
    {
        LoginButton.IsEnabled = ServerAddress.IsEnabled = SchoolCode.IsEnabled = Username.IsEnabled = Password.IsEnabled = !busy;
        BrowserLogin.IsEnabled = !busy || _desktopLogin is not null;
        ChangeLoginServer.IsEnabled = OpenServerStatusButton.IsEnabled = !busy;
        OpenFirstSchoolSetup.IsEnabled = OpenOwnerRecoveryButton.IsEnabled = !busy;
        LoginProgress.IsVisible = busy;
        LoginButton.Content = busy ? (_signingOut ? "正在退出…" : "正在登录…") : "登录";
    }

    private void SetLoginMessage(string message, bool recoveryAdvice = false)
    {
        LoginFeedback.Classes.Set("recovery-advice", recoveryAdvice);
        LoginMessage.Text = message;
        LoginFeedback.IsVisible = message.Length > 0;
    }

    private void SetWorkspaceMessage(string message, bool isError = false)
    {
        WorkspaceNotice.IsVisible = message.Length > 0;
        WorkspaceMessage.Text = message;
        WorkspaceMessage.Classes.Set("school-server-warning", isError);
    }

    private void SetEquipmentStatus(string message, bool isError = false)
    {
        EquipmentStatus.Text = message;
        EquipmentStatus.Classes.Set("school-server-warning", isError);
    }

    private static string ClassroomName(Classroom? room) =>
        room is null ? "" :
        string.IsNullOrWhiteSpace(room.GradeName) || room.Name.StartsWith(room.GradeName, StringComparison.Ordinal)
            ? room.Name : $"{room.GradeName} · {room.Name}";

    private static string ConnectivityText(string status) => status switch
    {
        "ONLINE" => "最近观测在线",
        "OFFLINE" => "最近观测离线",
        _ => "连接状态未知"
    };

    private static string FormatTime(DateTimeOffset? time) =>
        time?.ToLocalTime().ToString("yyyy-MM-dd HH:mm:ss", CultureInfo.InvariantCulture) ?? "暂无";

    private static bool IsServiceError(Exception error) =>
        error is ConsoleApiException or HttpRequestException or OperationCanceledException or ArgumentException or System.Text.Json.JsonException;

    private static string ServiceMessage(Exception error) => error switch
    {
        ConsoleApiException service => service.Message,
        OperationCanceledException => "请求超时，请稍后重试。",
        HttpRequestException => "无法连接学校服务，请核对地址和网络。",
        ArgumentException => "服务地址或登录信息格式不正确。",
        _ => "学校服务返回的数据无法读取，请稍后重试。"
    };
}
