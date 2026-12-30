using Avalonia;
using Avalonia.Controls;
using Avalonia.Interactivity;
using Avalonia.Input;
using Avalonia.Automation;
using Avalonia.Styling;
using Avalonia.Threading;
using Avalonia.VisualTree;
using NPEduConsole.Core;

namespace NPEduConsole.App;

public sealed partial class MainWindow
{
    private enum ShellPage { Overview, Classes, Devices, Screen, Audit }

    private bool _schoolAffairsSelected;
    private SchoolOverviewTerm? _overviewTerm;
    private ShellPage _page;
    private ShellPage _pageBeforeAudit;
    private string? _detailScreenId;
    private sealed record DeviceOrigin(string School, string Term, string ClassId, string? ScreenId);
    private DeviceOrigin? _deviceOrigin;
    private IReadOnlyList<Classroom> _searchRooms = [];
    private sealed record ClassOrigin(string School, string Term, string? ClassId, string Query, string? Grade, Vector Offset);
    private ClassOrigin? _classOrigin;

    private bool _showSchoolOverview => _page == ShellPage.Overview;
    private bool _showSchoolAudit => _page == ShellPage.Audit;

    private bool _expandedNavigation;

    private void ShellSizeChanged(object? sender, SizeChangedEventArgs args) => LayoutShell(args.NewSize);

    private void NavigationClicked(object? sender, RoutedEventArgs args)
    {
        _expandedNavigation = !_expandedNavigation;
        LayoutShell(Workspace.Bounds.Size);
    }

    private void LayoutShell(Size size)
    {
        bool compact = size.Width < 1000;
        bool rail = compact || !_expandedNavigation;
        Workspace.Classes.Set("compact", compact);
        Workspace.Classes.Set("rail", rail);
        Workspace.Classes.Set("tall", size.Height >= 560);
        Workspace.Classes.Set("condensed", size.Width < 1150);
        Workspace.ColumnDefinitions[0].Width = new GridLength(compact ? 61 : rail ? 76 : 184);
        ShellBrand.IsVisible = size.Width >= 1000;
        SchoolPicker.MaxWidth = size.Width < 800 ? 166 : 218;
        LayoutTermCaption(size.Width);
        ToggleNavigation.IsVisible = !compact;
        var hint = rail ? "展开导航" : "收起导航";
        ToolTip.SetTip(ToggleNavigation, hint);
        AutomationProperties.SetName(ToggleNavigation, hint);
        UpdateClassLayout();
    }

    private void SyncThemeMenu()
    {
        var theme = Application.Current?.RequestedThemeVariant;
        ThemeButton.IsEnabled = theme != ConsoleHighContrast.Dark && theme != ConsoleHighContrast.Light;
        if (!ThemeButton.IsEnabled) ThemeButton.Flyout?.Hide();
        ThemeLight.IsChecked = theme == ThemeVariant.Light;
        ThemeDark.IsChecked = theme == ThemeVariant.Dark;
        ThemeSystem.IsChecked = theme == ThemeVariant.Default || theme is null;
    }

    private void ThemeClicked(object? sender, RoutedEventArgs args)
    {
        if (Application.Current is not { } app || !ThemeButton.IsEnabled) return;
        app.RequestedThemeVariant = sender == ThemeDark ? ThemeVariant.Dark :
            sender == ThemeLight ? ThemeVariant.Light : ThemeVariant.Default;
        ThemeButton.Flyout?.Hide();
    }

    private void ApplyLoginLayout(Size size)
    {
        bool compact = size.Height < 575;
        LoginCard.Margin = new Thickness(18, compact ? 6 : 20);
        LoginForm.Margin = new Thickness(30, compact ? 10 : 30);
        LoginForm.Spacing = compact ? 7 : 16;
    }

    private void UpdateClassLayout()
    {
        bool directory = _page != ShellPage.Screen;
        ClassDirectoryPanel.IsVisible = directory;
        ClassWorkspaceLayout.ColumnDefinitions[0].Width = new GridLength(
            directory ? Workspace.Classes.Contains("compact") ? 183 : 218 : 0);
    }

    private static string SchoolLabel(School? school) => school?.ManagementRole switch
    {
        "OWNER" => $"{school.Name} · 所有者",
        "ADMIN" => $"{school.Name} · 管理员",
        _ => school?.Name ?? "尚未选择学校"
    };

    private bool EnterSection()
    {
        if (_client is null || _school is null || !LeaveAcademicWorkspace()) return false;
        if (_overviewNavigation is not null)
        {
            _overviewNavigation = null;
            CancelRequest();
        }
        return true;
    }

    private async void OpenPeopleWorkspaceClicked(object? sender, RoutedEventArgs args)
    {
        if (_academicPages.TryPeek(out var top) && top.Content is TeacherAccountsView) return;
        if (!EnterSection() || _client is not { } client || _school is not { } school) return;
        if (await ShowTeacherAccountsAsync(client, school, null) && _academicPages.Count == 0)
            FocusCurrentSection();
    }

    private void FocusCurrentSection()
    {
        var entry = _page switch
        {
            ShellPage.Classes => OpenClassWorkspaceButton,
            ShellPage.Devices or ShellPage.Screen => OpenDeviceDirectoryButton,
            ShellPage.Audit => OpenSchoolAuditButton,
            _ => OpenSchoolOverviewButton
        };
        entry.Focus(NavigationMethod.Tab);
    }

    private void UpdateShellPage()
    {
        bool scoped = _school is not null && _client is not null;
        bool academicPage = _academicPages.Count > 0;
        SchoolSelectionNotice.IsVisible = !scoped && !academicPage;
        SchoolOverviewPanel.IsVisible = scoped && !academicPage && _showSchoolOverview;
        UpdateFirstClassSetup();
        ScopeSchool.Text = SchoolLabel(_school);
        UpdateScopeDescription();
        SchoolAuditWorkspace.IsVisible = scoped && !academicPage && _showSchoolAudit;
        ClassWorkspaceLayout.IsVisible = scoped && !academicPage && _page is ShellPage.Classes or ShellPage.Screen;
        DeviceDirectory.IsVisible = scoped && !academicPage && _page == ShellPage.Devices;
        AcademicWorkspace.IsVisible = academicPage;
        // Keep the query, results and selection while inspecting system pages in the same school.
        bool keepAudit = scoped && _showSchoolAudit && (!academicPage ||
            _academicPages.Last().Content is ServerStatusView or SchoolTransferExportView);
        SchoolAuditWorkspace.SetScope(keepAudit ? _client : null, keepAudit ? _school : null);
        SchoolOverviewWorkspace.SetScope(_client, _school);
        ReturnToSchoolOverviewButton.IsVisible = _overviewJourney && ClassWorkspaceLayout.IsVisible;
        ReturnToSchoolOverviewButton.Content = _openingDeviceReturn is null ? "返回总览" : "返回开学配置";
        ReturnToClassDirectoryButton.IsVisible = _classOrigin is not null && ClassWorkspaceLayout.IsVisible;
        ReturnToDeviceDirectoryButton.IsVisible = _deviceOrigin is not null && ClassWorkspaceLayout.IsVisible;
        OpenSchoolOverviewButton.IsEnabled = OpenClassWorkspaceButton.IsEnabled = OpenDeviceDirectoryButton.IsEnabled =
            OpenPeopleWorkspaceButton.IsEnabled = OpenStudyWorkspaceButton.IsEnabled = OpenSchoolAuditButton.IsEnabled = scoped;
        OpenSchoolManagementAccountsButton.IsEnabled = scoped && !academicPage;
        OpenSchoolServerStatusButton.IsEnabled = _client is not null && !academicPage;
        ObjectPicker.IsEnabled = scoped && !academicPage;
        var root = _academicPages.LastOrDefault()?.Content;
        bool people = root is TeacherAccountsView or SchoolManagementAccountsView;
        bool study = root is SchoolStudyView or HomeworkSettingsView;
        bool status = root is ServerStatusView;
        OpenSchoolServerStatusButton.Classes.Set("current", status);
        bool basePage = scoped && !people && !study && !status;
        OpenStudyWorkspaceButton.Classes.Set("current", study);
        OpenPeopleWorkspaceButton.Classes.Set("current", people);
        OpenSchoolOverviewButton.Classes.Set("current", basePage && _showSchoolOverview);
        OpenClassWorkspaceButton.Classes.Set("current", basePage && _page == ShellPage.Classes);
        OpenDeviceDirectoryButton.Classes.Set("current", basePage && _page is ShellPage.Devices or ShellPage.Screen);
        OpenSchoolAuditButton.Classes.Set("current", basePage && _showSchoolAudit);
        bool screen = _page == ShellPage.Screen;
        OpenSchoolStudyButton.IsVisible = scoped && _page == ShellPage.Classes;
        OpenTermPreparationButton.IsVisible = OpenGradeTeachingPlanButton.IsVisible = OpenCourseGroupsButton.IsVisible = OpenTeacherAccountsButton.IsVisible = OpenSchoolSubjectsButton.IsVisible = scoped && _page == ShellPage.Classes;
        OpenStaffReviewButton.IsVisible = scoped && _page == ShellPage.Classes;
        OpenHomeworkSettingsButton.IsVisible = scoped && _page == ShellPage.Classes;
        OpenOrganizationImportButton.IsVisible = scoped && _page == ShellPage.Classes;
        OpenScreenClassButton.IsVisible = screen && _classroom is not null;
        OpenTeachingButton.IsVisible = OpenSubjectSetupButton.IsVisible =
            !screen && _classroom is { IsActive: true, TermId: not null };
        OpenClassRosterButton.IsVisible = !screen && _classroom?.IsActive != false;
        OpenClassMaintenanceButton.IsVisible = !screen && _classroom?.TermId is not null;
        UpdateClassLayout();
        UpdateClassPane();
    }

    private void UpdateClassPane()
    {
        var showAffairs = _page == ShellPage.Classes && (_schoolAffairsSelected || _classroom is null);
        ClassManagementWorkspace.IsVisible = !showAffairs;
        SchoolAffairsPage.IsVisible = showAffairs;
        OpenSchoolAffairsButton.Classes.Set("accent", showAffairs);
        ClassPicker.Classes.Set("school-affairs", showAffairs);
        OpenClassScreenDirectoryButton.IsVisible = _page == ShellPage.Classes && !_showClassStudy && _classroom?.IsActive == true;
        ClassSecurityShortcut.IsVisible = ClassWebsiteShortcut.IsVisible =
            OpenClassScreenDirectoryButton.IsVisible && _classroom?.TermId is not null;
        UpdateAffairsScope();
        ReturnToClassHomeButton.IsVisible = showAffairs && _classroom is not null;
        RefreshButton.IsVisible = _page == ShellPage.Screen;
        ReturnFromClassStudyButton.IsVisible = _page == ShellPage.Classes && _showClassStudy;
        ClassReturnActions.IsVisible = ReturnToClassDirectoryButton.IsVisible || RefreshButton.IsVisible || ReturnToSchoolOverviewButton.IsVisible ||
            ReturnToDeviceDirectoryButton.IsVisible || ReturnFromClassStudyButton.IsVisible;
    }

    private void UpdateAffairsScope() => SchoolAffairsScope.Text = _overviewTerm is { } term
            ? $"{_school?.Name}  ·  {term.Name}" : _school?.Name;

    private void ArrangeAffairs(object? sender, SizeChangedEventArgs e)
    {
        bool wide = e.NewSize.Width >= 540;
        var groups = new[] { CourseAffairs, StaffAffairs, TermAffairs, StudyAffairs };
        for (int i = 0; i < groups.Length; i++)
        {
            Grid.SetRow(groups[i], wide ? i / 2 : i);
            Grid.SetColumn(groups[i], wide ? i % 2 : 0);
            Grid.SetColumnSpan(groups[i], wide ? 1 : 2);
        }
    }

    private void OpenSchoolAffairsClicked(object? sender, RoutedEventArgs e)
    {
        if (_page != ShellPage.Classes || _school is null || _academicPages.Count != 0) return;
        if (_showClassStudy)
        {
            _showClassStudy = false;
            UpdateStudyWorkspace();
        }
        _schoolAffairsSelected = true;
        UpdateClassPane();
        SchoolAffairsScroll.Offset = default;
        AffairsStaffingButton.Focus(NavigationMethod.Tab);
    }

    private void ReturnToClassHomeClicked(object? sender, RoutedEventArgs e)
    {
        if (_page != ShellPage.Classes || _classroom is null || _academicPages.Count != 0) return;
        _schoolAffairsSelected = false;
        UpdateClassPane();
        OpenClassMaintenanceButton.Focus();
    }

    private void ClassListTapped(object? sender, TappedEventArgs e)
    {
        if (_schoolAffairsSelected && e.Source is Visual item &&
            item.FindAncestorOfType<ListBoxItem>(includeSelf: true) is not null)
            ReturnToClassHomeClicked(sender, e);
    }

    private void ClassListKeyDown(object? sender, KeyEventArgs e)
    {
        if (_schoolAffairsSelected && e.Key == Key.Enter && _classroom is not null)
        {
            e.Handled = true;
            ReturnToClassHomeClicked(sender, e);
        }
    }

    private void OverviewSnapshotChanged(SchoolOverview? snapshot, string status)
    {
        _overviewTerm = snapshot?.School.Id == _school?.Id ? snapshot?.Term : null;
        UpdateAffairsScope();
        if (snapshot?.School.Id == _firstClassSetup?.SchoolId && snapshot is { Counts.AdministrativeClasses: > 0 })
            _firstClassSetup = null;
        UpdateFirstClassSetup();
        if (_page == ShellPage.Classes && !_showClassStudy) UpdateClassContext();
        SetTermCaption(snapshot?.Term?.Name ?? (snapshot is not null ? "暂无启用学期" :
            _school is null ? "登录身份" : "学期待核对"));
        DeviceDirectory.SetSnapshot(snapshot, status);
        UpdateScreenEvidence();
    }

    private void SetTermCaption(string term)
    {
        ScopeTerm.Text = term;
        LayoutTermCaption(Workspace.Bounds.Width);
        UpdateScopeDescription();
    }

    private void LayoutTermCaption(double width)
    {
        var text = ScopeTerm.Text ?? "";
        int year = text.IndexOf("学年", StringComparison.Ordinal);
        ShellTermName.Text = width is > 0 and < 800 && year > 0 && year + 2 < text.Length
            ? text[..(year + 2)] + "\n" + text[(year + 2)..].TrimStart() : text;
    }

    private void UpdateScopeDescription()
    {
        var description = $"{ScopeSchool.Text} · {ScopeTerm.Text}";
        AutomationProperties.SetName(ScopeDetailsButton, $"查看学校、学期和登录身份 · {description}");
        ToolTip.SetTip(ScopeDetailsButton, description);
    }

    private void SetSearchRooms(IReadOnlyList<Classroom> rooms, string message)
    {
        _searchRooms = rooms;
        SchoolOverviewWorkspace.SetClassLinks(rooms);
        var items = new List<ShellSearchItem>();
        string? schoolId = _school?.Id;
        foreach (var room in rooms)
        {
            if (string.IsNullOrWhiteSpace(room.TermId)) continue;
            string label = ClassroomName(room);
            string code = string.IsNullOrWhiteSpace(room.Code) ? room.Id : room.Code;
            string detail = $"{code} · {room.Screens.Count} 台大屏";
            items.Add(new(room.Id, null, label, detail, room.Id) { SchoolId = schoolId, TermId = room.TermId });
            foreach (var screen in room.Screens)
                items.Add(new(room.Id, screen.Id, screen.Name, $"{label} · {code} · 绑定 {screen.Id}", room.Id)
                    { SchoolId = schoolId, TermId = room.TermId });
        }
        if (schoolId is not null && _client is not null)
        {
            void Add(ShellDestination destination, string title, string detail, string aliases) =>
                items.Add(new("", null, title, detail, aliases) { SchoolId = schoolId, Destination = destination });

            Add(ShellDestination.Overview, "学校总览", "查看校务和设备待办", "首页 工作台 风险");
            Add(ShellDestination.Classes, "教务管理", "班级目录与全校教务", "教学 班级管理");
            Add(ShellDestination.Devices, "教室设备", "大屏目录与接入管理", "设备目录 大屏互联 设备配对");
            Add(ShellDestination.Study, "自习与作业", "学校自习周历与场次", "自习安排 自习报告 座位图 自习周历 大屏放映 当天作业");
            Add(ShellDestination.People, "人员与权限", "教师账号与岗位管理", "师资 账号管理 管理账号");
            Add(ShellDestination.Audit, "操作记录", "系统与审计 · 本校操作记录", "审计记录 日志 操作日志 审计日志 历史记录");
            Add(ShellDestination.Status, "服务状态", "当前账号可查看的服务与备份状态", "服务器状态 运维诊断 KV 数据库 服务器健康");
            Add(ShellDestination.Transfer, "学校移交", "系统与审计 · 核对迁出资料", "学校迁移 换服 搬迁 迁移包 导出学校");
        }
        ObjectPicker.SetCatalog(items, message.Length > 0 ? message : $"{_school?.Name} · 当前启用学期");
        DeviceDirectory.SetClassIndex(schoolId, rooms);
    }

    private async void ReturnToClassDirectoryClicked(object? sender, RoutedEventArgs args)
    {
        if (_classOrigin is not { } origin || _school is not { } school || school.Id != origin.School ||
            _client is not { } client || _academicPages.Count != 0 || _overviewNavigation is not null) return;
        if (_directoryClasses is null || _directoryTermId != origin.Term || InactiveClassesFilter.IsChecked == true)
        {
            ChangePage(ShellPage.Classes);
            await LoadSchoolAsync(school);
            return;
        }
        ChangePage(ShellPage.Classes);
        _settingSelection = true;
        try
        {
            DirectoryGrade.SelectedItem = DirectoryGrade.Items.OfType<GradeChoice>().FirstOrDefault(g => g.Key == origin.Grade)
                ?? DirectoryGrade.Items[0];
            ClassSearch.Text = origin.Query;
        }
        finally { _settingSelection = false; }
        var restored = FilterClassDirectory(origin.ClassId);
        await SelectClassroomAsync(restored, selectDefaultDevice: false);
        Dispatcher.UIThread.Post(() =>
        {
            if (_school != school || _client != client || _page != ShellPage.Classes || !ClassPicker.IsEffectivelyVisible ||
                _directoryTermId != origin.Term || !ReferenceEquals(_classroom, restored)) return;
            if (ClassPicker.GetVisualDescendants().OfType<ScrollViewer>().FirstOrDefault() is { } scroll)
                scroll.Offset = origin.Offset;
            if (ClassPicker.SelectedItem is not null) FocusClassRow();
            else ClassSearch.Focus();
        }, DispatcherPriority.Loaded);
    }

    private async void OpenClassWorkspaceClicked(object? sender, RoutedEventArgs args)
    {
        if (LeaveAcademicWorkspace()) await OpenClassDirectoryAsync();
    }

    private void OpenScreenClassClicked(object? sender, RoutedEventArgs args)
    {
        if (_page != ShellPage.Screen || _classroom is null) return;
        var fromOverview = _overviewJourney;
        var fromDirectory = _deviceOrigin;
        var origin = _classOrigin;
        var screenId = _detailScreenId;
        var room = _classroom;
        ChangePage(ShellPage.Classes);
        _overviewJourney = fromOverview;
        _deviceOrigin = fromDirectory;
        _classOrigin = origin;
        UpdateShellPage();
        if (screenId is not null && _overviewScreenCards.TryGetValue(screenId, out var card))
            Dispatcher.UIThread.Post(() =>
            {
                if (_page != ShellPage.Classes || room != _classroom) return;
                var action = card.GetVisualDescendants().OfType<Button>().FirstOrDefault(b => b.Classes.Contains("class-screen-entry"));
                if (action is not null) { action.BringIntoView(); action.Focus(); }
                else ClassPicker.Focus();
            }, DispatcherPriority.Loaded);
        else ClassPicker.Focus();
    }

    private async Task OpenClassDirectoryAsync()
    {
        if (_school is not { } school || _client is null) return;
        if (_page == ShellPage.Classes)
        {
            _schoolAffairsSelected = false;
            UpdateClassPane();
            return;
        }
        bool interrupted = _overviewNavigation is not null;
        ChangePage(ShellPage.Classes);
        if (interrupted) await LoadSchoolAsync(school);
    }

    private async void OpenDeviceDirectoryClicked(object? sender, RoutedEventArgs args) => await OpenDeviceDirectoryAsync();

    private async Task OpenDeviceDirectoryAsync()
    {
        if (_school is null || _client is not { } client || !LeaveAcademicWorkspace()) return;
        var school = _school;
        var previous = _deviceOrigin;
        ChangePage(ShellPage.Devices);
        await SchoolOverviewWorkspace.RefreshAsync();
        if (_page != ShellPage.Devices || _client != client || _school != school || previous is null) return;
        if (school.Id != previous.School || _overviewTerm?.Id != previous.Term || previous.ScreenId is null)
            DeviceDirectory.FocusSearch();
        else DeviceDirectory.RestorePosition(previous.ScreenId, previous.ClassId);
    }

    private void ChangePage(ShellPage page)
    {
        _classOrigin = null;
        _openingDeviceReturn = null;
        bool navigating = _overviewNavigation is not null;
        _overviewNavigation = null;
        if (navigating) CancelRequest();
        _overviewJourney = false;
        _deviceOrigin = null;
        _detailScreenId = null;
        _schoolAffairsSelected = false;
        _showClassStudy = false;
        CloseClassAdmission();
        CloseScreenReplacement();
        CloseSoftwareMaintenance();
        _page = page;
        UpdateShellPage();
        ApplyScreenVisibility();
        UpdateStudyWorkspace();
    }

    private void ApplyScreenVisibility()
    {
        foreach (var (id, card) in _overviewScreenCards)
        {
            card.IsVisible = _page != ShellPage.Screen || id == _detailScreenId;
            card.Classes.Set("single-screen", _page == ShellPage.Screen);
            if (_admissionButtons.TryGetValue(id, out var configure)) configure.Classes.Set("accent", _page == ShellPage.Screen);
        }

        ScreensHeading.IsVisible = _page == ShellPage.Classes && _overviewScreenCards.Count > 0;
        ScreensHeading.Text = $"教室大屏  ·  {_overviewScreenCards.Count} 台";
        UpdateScreenEvidence();
        if (_page == ShellPage.Screen && _detailScreenId is { } expectedScreen && _classroom is not null)
        {
            if (_overviewScreenCards.ContainsKey(expectedScreen))
            {
                SetWorkspaceMessage("");
                return;
            }
            ScreensHeading.IsVisible = false;
            SetWorkspaceMessage("当前班级已找不到这台大屏。请返回并刷新核对。", isError: true);
        }
    }

    private void UpdateScreenEvidence()
    {
        OtherScreensCard.IsVisible = false;
        OtherScreens.ItemsSource = null;
        ScreenClassPolicies.IsVisible = false;
        OpenScreenFieldButton.IsEnabled = false;
        OpenScreenReportsButton.IsEnabled = false;
        if (_page != ShellPage.Screen || _detailScreenId is not { } id || _classroom is not { } room ||
            !_overviewScreenCards.ContainsKey(id))
        {
            ScreenEvidenceCard.IsVisible = false;
            return;
        }
        var row = DeviceDirectory.FindEvidence(_school?.Id, room.TermId, room.Id, id);
        ScreenEvidenceCard.IsVisible = true;
        ScreenClassPolicies.IsVisible = room.IsActive && room.TermId is not null;
        ScreenPolicyScope.Text = $"{room.Name} · 适用于全班大屏";
        var screen = room.Screens.Single(s => s.Id == id);
        OpenScreenFieldButton.Content = screen.Devices.Count > 0 ? "现场处置" : "核对原申请";
        OpenScreenFieldButton.IsEnabled = !screen.DeviceOverviewUnavailable && room.TermId is not null;
        OpenScreenReportsButton.IsEnabled = OpenScreenFieldButton.IsEnabled && screen.Devices.Count > 0;
        ScreenNativeEvidence.Content = row?.Native ?? DeviceEvidence.Unknown;
        ScreenBrowserEvidence.Content = row?.Banjian ?? DeviceEvidence.Unknown;
        ScreenEvidenceTime.Text = DeviceDirectory.EvidenceStatus(row is not null);
        bool deviceKnown = !screen.DeviceOverviewUnavailable;
        ScreenBindingState.Text = screen.DeviceOverviewPending ? "正在读取设备状态…" :
            room.DeviceOverviewFailedPage is { } page ? $"设备第 {page} 页读取失败，请刷新" :
            !deviceKnown ? "绑定待核对" : screen.Devices.Count == 0 ? "暂无绑定设备" : $"已绑定 {screen.Devices.Count} 台设备";
        ScreenEmblem.Classes.Set("attention", row?.Attention == true);
        ScreenEmblem.Classes.Set("pending", row?.Pending == true);
        bool pairing = row?.Native.State is "AWAITING_PAIRING" or "REPAIR_REQUIRED";
        OpenScreenApprovalButton.IsVisible = room.IsActive && deviceKnown && screen.Devices.Count == 0 && pairing;
        OpenScreenDutyButton.Classes.Set("accent", !pairing && row?.Banjian.State == "NOT_CONFIGURED");
        ScreenNextStep.Text = row switch
        {
            null => "暂时无法核对接入记录，请刷新后再查看。",
            _ when !deviceKnown => "绑定设备暂时无法读取，请刷新后核对。",
            _ when pairing && screen.Devices.Count > 0 => "接入记录与设备绑定不一致，请刷新核对。",
            _ when pairing => "现场已发起接入申请时，请核对这块大屏上显示的 8 位短码。",
            { Native.State: "AWAITING_REPORT" } => "等待 NPEduTools 首次上报。请在教室端确认学校、班级和大屏。",
            { Banjian.State: "NOT_CONFIGURED" } => "如需使用班笺，可在大屏账号中配置短账号和 PIN。",
            { Banjian.State: "CONFIGURED" } => "已配置班笺账号，请在教室设备上登录班笺。",
            { Banjian.State: "BOUND" } => "设备已绑定，暂无可核对的班笺登录记录。",
            { Unknown: true } => "部分接入记录待核对，请刷新后再查看。",
            _ => ""
        };
        ScreenGuidance.IsVisible = !string.IsNullOrEmpty(ScreenNextStep.Text);
        var others = room.Screens.Where(s => s.Id != id).Select(s =>
            DeviceDirectory.FindEvidence(_school?.Id, room.TermId, room.Id, s.Id) ??
            new OverviewScreenItem(new(room.Id, room.Name, s.Id, s.Name, new("UNKNOWN", null), new("UNKNOWN", null)), true)).ToArray();
        OtherScreens.ItemsSource = others;
        OtherScreensCard.IsVisible = others.Length > 0;
    }

    private bool EditingScreen => _admissionTarget is not null || _replacementOpener is not null ||
        SoftwareMaintenanceCard.IsVisible || MicrophoneEditor.IsVisible || LocalAuthorizationEditor.IsVisible;

    private async void SwitchScreenClicked(object? sender, RoutedEventArgs args)
    {
        if (sender is not Button { Tag: OverviewScreenItem row } || _page != ShellPage.Screen ||
            _classroom is not { TermId: { } term } room || room.Id != row.ClassId || !OtherScreens.Items.Contains(row) ||
            _academicPages.Count != 0 || _overviewNavigation is not null || _detailScreenId == row.ScreenId) return;
        if (EditingScreen)
        {
            SetWorkspaceMessage("请先完成或关闭当前大屏的编辑，再切换大屏。", isError: true);
            return;
        }
        await OpenShellTargetAsync(room.Id, row.ScreenId, term);
    }

    private async Task OpenSearchTargetAsync(ShellSearchItem item)
    {
        if (_client is null || _school is null || _school.Id != item.SchoolId || _academicPages.Count != 0) return;
        if (item.Destination is { } destination)
        {
            var args = new RoutedEventArgs(Button.ClickEvent);
            switch (destination)
            {
                case ShellDestination.Overview: SchoolOverviewClicked(OpenSchoolOverviewButton, args); break;
                case ShellDestination.Classes: OpenClassWorkspaceClicked(OpenClassWorkspaceButton, args); break;
                case ShellDestination.Devices: OpenDeviceDirectoryClicked(OpenDeviceDirectoryButton, args); break;
                case ShellDestination.Study: OpenStudyWorkspaceClicked(OpenStudyWorkspaceButton, args); break;
                case ShellDestination.People: OpenPeopleWorkspaceClicked(OpenPeopleWorkspaceButton, args); break;
                case ShellDestination.Status: OpenSchoolServerStatusClicked(OpenSchoolServerStatusButton, args); break;
                case ShellDestination.Audit:
                case ShellDestination.Transfer:
                    SchoolAuditClicked(OpenSchoolAuditButton, args);
                    if (destination == ShellDestination.Transfer && _showSchoolAudit)
                        OpenSchoolTransferClicked(SchoolAuditWorkspace.OpenSchoolTransferButton, args);
                    break;
            }
            return;
        }
        if (_searchRooms.FirstOrDefault(room => room.Id == item.ClassId) is not { TermId: { } termId } target ||
            termId != item.TermId || (item.ScreenId is { } binding && !target.Screens.Any(screen => screen.Id == binding))) return;
        await OpenShellTargetAsync(item.ClassId, item.ScreenId, termId, fromSearch: true);
    }

    private async Task OpenDeviceDirectoryTargetAsync(SchoolOverview snapshot, OverviewScreenItem row)
    {
        if (_page != ShellPage.Devices || snapshot.Term is not { } term || !SchoolOverviewWorkspace.Shows(snapshot)) return;
        await OpenShellTargetAsync(row.ClassId, row.ScreenId, term.Id);
    }

    private async Task OpenShellTargetAsync(string classId, string? screenId, string termId, bool fromSearch = false,
        GradeStaffingView? matrix = null)
    {
        if (_client is not { } client || _school is not { } school || _overviewNavigation is not null) return;
        var source = _page;
        var origin = _classOrigin;
        if (fromSearch && source == ShellPage.Classes && !_overviewJourney && _deviceOrigin is null &&
            _directoryTermId == termId && InactiveClassesFilter.IsChecked != true && _classroom?.Id != classId)
            origin ??= new(school.Id, termId, _classroom?.Id, ClassSearch.Text ?? "",
                (DirectoryGrade.SelectedItem as GradeChoice)?.Key,
                ClassPicker.GetVisualDescendants().OfType<ScrollViewer>().FirstOrDefault()?.Offset ?? default);
        var navigation = new object();
        _overviewNavigation = navigation;
        bool Current() => _client == client && _school == school && _page == source &&
            _overviewNavigation == navigation && (matrix is null ? _academicPages.Count == 0 : ShowsAcademicPage(matrix));
        void NavigationError(string message)
        {
            if (matrix is not null) matrix.MatrixNotice.Text = message;
            else if (source == ShellPage.Devices) DeviceDirectory.ShowNavigationMessage(message);
            else if (source == ShellPage.Overview) SchoolOverviewWorkspace.ShowNavigationMessage(message);
            else if (source == ShellPage.Classes && _classroom is null)
            {
                ClassListMessage.Text = message;
                ClassListMessage.IsVisible = ClassPicker.ItemCount == 0;
                SchoolAffairsNotice.Text = message;
                SchoolAffairsNotice.IsVisible = true;
            }
            else SetWorkspaceMessage(message, isError: true);
        }
        try
        {
            if (source == ShellPage.Screen && EditingScreen)
            {
                NavigationError("请先完成或关闭当前大屏的编辑，再切换大屏。");
                return;
            }
            // Read first, so a stale binding or revoked grant cannot select another class or clear the source filters.
            using var request = StartRequest();
            ClassroomDirectory directory;
            try
            {
                directory = await client.GetClassroomDirectoryAsync(school.Id, request.Token);
                if (!IsCurrent(request) || !Current()) return;
            }
            catch (OperationCanceledException) when (request.IsCancellationRequested) { return; }
            catch (Exception error) when (IsServiceError(error))
            {
                if (!IsCurrent(request) || !Current() || ReturnToLoginIfExpired(error)) return;
                if (error is ConsoleApiException { StatusCode: 403, Code: "SCHOOL_ADMIN_REQUIRED" } denied)
                    AcademicScopeUnavailable(denied, client, school);
                else NavigationError(error is ConsoleApiException { StatusCode: 409 } ? error.Message : "班级目录读取失败，请刷新后重试。");
                return;
            }
            finally { FinishRequest(request); }
            if (source == ShellPage.Screen && EditingScreen)
            {
                NavigationError("请先完成或关闭当前大屏的编辑，再切换大屏。");
                return;
            }
            if (directory.Rooms.Count(room => room.Id == classId && room.TermId == termId &&
                (screenId is null || room.Screens.Count(screen => screen.Id == screenId) == 1)) != 1)
            {
                NavigationError("班级、大屏或启用学期已变化，请刷新后重新查找。");
                return;
            }

            if (matrix is not null)
            {
                ReturnFromAcademicPage(matrix);
                matrix = null;
                if (!Current()) return;
            }
            SetInactiveClassesFilter(false);
            await LoadSchoolAsync(school, classId, selectDefaultDevice: false, verifiedDirectory: directory);
            if (!Current() || _classroom?.Id != classId || _classroom.TermId != termId ||
                (screenId is not null && !_overviewScreenCards.ContainsKey(screenId))) return;
            if (fromSearch && source == ShellPage.Devices) DeviceDirectory.ForgetPosition();
            if (fromSearch && source == ShellPage.Overview) SchoolOverviewWorkspace.ForgetReturnTarget();
            var returnScreen = source == ShellPage.Devices
                ? new DeviceOrigin(school.Id, termId, classId, screenId) : _deviceOrigin;
            bool fromOverview = source == ShellPage.Overview || _overviewJourney;
            var openingReturn = source == ShellPage.Screen ? _openingDeviceReturn : null;
            ChangePage(screenId is null ? ShellPage.Classes : ShellPage.Screen);
            _detailScreenId = screenId;
            _openingDeviceReturn = openingReturn;
            _deviceOrigin = returnScreen;
            _classOrigin = origin;
            _overviewJourney = fromOverview;
            UpdateShellPage();
            ApplyScreenVisibility();
            UpdateStudyWorkspace();
            if (screenId is not null && ScreenEvidenceCard.IsVisible)
            {
                FocusScreenTarget(ScreenEvidenceCard, client, school);
                if (source is ShellPage.Classes or ShellPage.Screen) await SchoolOverviewWorkspace.RefreshAsync();
            }
            else if (screenId is null) FocusClassRow();
            else OpenScreenClassButton.Focus();
        }
        finally
        {
            if (_overviewNavigation == navigation) _overviewNavigation = null;
        }
    }

    private void FocusScreenTarget(Control target, ConsoleClient client, School school)
    {
        var page = _page;
        var screen = _detailScreenId;
        var room = _classroom;
        Dispatcher.UIThread.Post(() =>
        {
            if (_client != client || _school != school || page != _page || screen != _detailScreenId ||
                !ReferenceEquals(room, _classroom) || !target.IsEffectivelyVisible || _admissionTarget is not null) return;
            target.BringIntoView();
            target.Focus();
        }, DispatcherPriority.Loaded);
    }
}
