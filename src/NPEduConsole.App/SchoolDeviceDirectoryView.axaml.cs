using Avalonia;
using Avalonia.Automation;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Interactivity;
using Avalonia.Threading;
using Avalonia.VisualTree;
using NPEduConsole.Core;

namespace NPEduConsole.App;

public sealed partial class SchoolDeviceDirectoryView : UserControl
{
    private const double TableLayoutWidth = 760;
    private SchoolOverview? _snapshot;
    private IReadOnlyList<OverviewScreenItem> _rows = [];
    private IReadOnlyList<OverviewScreenItem> _filteredRows = [];
    private string _status = "";
    private sealed record ReturnPosition(string School, string Term, string ClassId, string ScreenId, Vector Offset, bool Duty);
    private bool _grouped;
    private ReturnPosition? _returnPosition;
    private IReadOnlyDictionary<string, Classroom> _classes = new Dictionary<string, Classroom>();
    private string? _indexSchool;
    private Button? _quickFilter;
    private (string School, string? Term)? _filterScope;

    public event Action? RefreshRequested;
    public event Action<SchoolOverview, OverviewScreenItem>? ScreenRequested;
    public event Action<string?, string?, string?, Control?>? DutyRequested;
    public event Action<string, Control>? DiagnosticsRequested;
    public event Action<Control>? ConnectionsRequested;
    internal event Action<Control>? SchoolPresetRequested;

    private void OpenSchoolPresetClicked(object? sender, RoutedEventArgs args)
    {
        SchoolPresetRequested?.Invoke(CloseManagement());
    }

    public event Action<Control>? ActionPolicyRequested;
    public event Action<Control>? WebsitePolicyRequested;

    private void ConnectionShortcutClicked(object? sender, RoutedEventArgs args) => ConnectionsRequested?.Invoke(ConnectionShortcut);

    private void SecurityShortcutClicked(object? sender, RoutedEventArgs args) => ActionPolicyRequested?.Invoke(SecurityShortcut);

    private void WebsiteShortcutClicked(object? sender, RoutedEventArgs args) => WebsitePolicyRequested?.Invoke(WebsiteShortcut);

    private void OpenActionPolicyClicked(object? sender, RoutedEventArgs args)
    {
        ActionPolicyRequested?.Invoke(CloseManagement());
    }

    private void OpenWebsitePolicyClicked(object? sender, RoutedEventArgs args)
    {
        WebsitePolicyRequested?.Invoke(CloseManagement());
    }

    private void OpenConnectionsClicked(object? sender, RoutedEventArgs args)
    {
        ConnectionsRequested?.Invoke(CloseManagement());
    }

    public SchoolDeviceDirectoryView()
    {
        InitializeComponent();
        SetChoices(NativeFilter, "AWAITING_PAIRING", "AWAITING_REPORT", "REPAIR_REQUIRED", "REPORTED", "UNKNOWN", "NOT_APPLICABLE");
        SetChoices(BrowserFilter, "LOGIN_RECORDED", "BOUND", "CONFIGURED", "NOT_CONFIGURED", "UNKNOWN");
        DeviceSearch.TextChanged += (_, _) => Render();
        NativeFilter.SelectionChanged += (_, _) => Render();
        BrowserFilter.SelectionChanged += (_, _) => Render();
        AddHandler(KeyDownEvent, DirectoryKeyDown, RoutingStrategies.Tunnel);
        DirectoryLayout.SizeChanged += (_, args) => UpdateDirectoryLayout(args.NewSize.Width);
        Render();
    }

    private void UpdateDirectoryLayout(double contentWidth)
    {
        bool compact = contentWidth < TableLayoutWidth;
        if (compact == Classes.Contains("compact-directory")) return;
        var focus = TopLevel.GetTopLevel(this)?.FocusManager?.GetFocusedElement() as Control;
        if (compact && focus?.GetSelfAndVisualAncestors().Any(control => control == NativeFilter ||
                control == BrowserFilter || control == ClearFilters) == true)
            SetFiltersOpen(true);
        Classes.Set("compact-directory", compact);
        if (!compact && ReferenceEquals(focus, DeviceDirectoryFilterButton)) DeviceSearch.Focus();
    }

    private void ToggleFiltersClicked(object? sender, RoutedEventArgs args) =>
        SetFiltersOpen(!Classes.Contains("filters-open"));

    private void SetFiltersOpen(bool open)
    {
        Classes.Set("filters-open", open);
        AutomationProperties.SetHelpText(DeviceDirectoryFilterButton, open ? "收起状态筛选" : "展开状态筛选");
    }

    private Control CloseManagement()
    {
        DeviceDirectoryManagement.Flyout?.Hide();
        return DeviceDirectoryManagement;
    }

    private static void SetChoices(ComboBox filter, params string[] states)
    {
        filter.Items.Add(new ComboBoxItem { Content = "全部状态" });
        foreach (var state in states)
            filter.Items.Add(new ComboBoxItem { Content = DeviceEvidence.LabelFor(state), Tag = state });
        filter.SelectedIndex = 0;
    }

    public void ResetSearch()
    {
        _returnPosition = null;
        _filterScope = null;
        _grouped = false;
        DeviceDirectoryManagement.Flyout?.Hide();
        SetFiltersOpen(false);
        ClearSelection();
    }

    private void ClearSelection()
    {
        // The focused row may be taller than the compact viewport. Release its
        // scroll anchor when the user explicitly resets the result set.
        DeviceDirectoryRows.SelectedIndex = ClassScreenGroups.SelectedIndex = -1;
        _quickFilter = null;
        DeviceSearch.Clear();
        NativeFilter.SelectedIndex = BrowserFilter.SelectedIndex = 0;
        Render();
        ActiveList.GetVisualDescendants().OfType<ScrollViewer>().FirstOrDefault()?.ScrollToHome();
    }

    public void SetSnapshot(SchoolOverview? snapshot, string status)
    {
        _snapshot = snapshot;
        _status = status;
        _rows = [];
        if (snapshot is not null)
        {
            var scope = (snapshot.School.Id, snapshot.Term?.Id);
            if (_filterScope is { } previous && previous != scope) ResetSearch();
            _filterScope = scope;
        }
        BindRows();
    }

    internal void SetClassIndex(string? schoolId, IReadOnlyList<Classroom> rooms, bool devicesOnly = false)
    {
        _indexSchool = schoolId;
        _classes = rooms.GroupBy(room => room.Id, StringComparer.Ordinal).Where(group => group.Count() == 1)
            .ToDictionary(group => group.Key, group => group.Single(), StringComparer.Ordinal);
        if (devicesOnly && _snapshot is { } snapshot)
        {
            // Preserve the focused row while the optional device pages finish loading.
            foreach (var row in _rows) row.UpdateDeviceSearch(IndexedRoom(snapshot, row.ClassId));
            if (!string.IsNullOrWhiteSpace(DeviceSearch.Text)) Render();
        }
        else BindRows();
    }

    private Classroom? IndexedRoom(SchoolOverview snapshot, string classId) =>
        snapshot.School.Id == _indexSchool && _classes.TryGetValue(classId, out var indexed) &&
        snapshot.Term is { } term && indexed.TermId == term.Id ? indexed : null;

    private void BindRows()
    {
        if (_snapshot is { } snapshot)
        {
            var multi = snapshot.Screens.GroupBy(s => s.ClassId).Where(g => g.Count() > 1)
                .Select(g => g.Key).ToHashSet(StringComparer.Ordinal);
            var sameNames = snapshot.Screens.GroupBy(s => s.ClassName, StringComparer.OrdinalIgnoreCase)
                .Where(g => g.Select(s => s.ClassId).Distinct().Skip(1).Any())
                .Select(g => g.Key).ToHashSet(StringComparer.OrdinalIgnoreCase);
            _rows = snapshot.Screens.Select(screen =>
            {
                string caption = screen.ClassName;
                var room = IndexedRoom(snapshot, screen.ClassId);
                if (!string.IsNullOrWhiteSpace(room?.Code))
                    caption += $" · {room.Code}";
                else if (sameNames.Contains(screen.ClassName)) caption += $" · {screen.ClassId}";
                return new OverviewScreenItem(screen, multi.Contains(screen.ClassId) || sameNames.Contains(screen.ClassName), caption, room);
            }).ToArray();
        }
        Render();
    }

    public void ShowNavigationMessage(string message) => DeviceDirectoryFeedback.Text = message;

    public OverviewScreenItem? FindEvidence(string? schoolId, string? termId, string classId, string screenId) =>
        _snapshot is { Term: { } term } && _snapshot.School.Id == schoolId && term.Id == termId
            ? _rows.FirstOrDefault(row => row.ClassId == classId && row.ScreenId == screenId) : null;

    public string EvidenceStatus(bool found) => found || _snapshot is null
        ? _status : "本次核对未找到这台大屏的接入记录。";

    internal void ForgetPosition() => _returnPosition = null;

    internal void FocusSearch()
    {
        ForgetPosition();
        if (DeviceSearch.IsEffectivelyVisible) DeviceSearch.Focus(NavigationMethod.Tab);
    }

    public void RestorePosition(string screenId, string? classId = null)
    {
        var snapshot = _snapshot;
        var previous = _returnPosition;
        _returnPosition = null;
        Dispatcher.UIThread.Post(() =>
        {
            if (!IsEffectivelyVisible || !ReferenceEquals(_snapshot, snapshot)) return;
            var list = ActiveList;
            var scroll = list.GetVisualDescendants().OfType<ScrollViewer>().FirstOrDefault();
            if (previous is not null && (previous.School != snapshot?.School.Id || previous.Term != snapshot.Term?.Id ||
                previous.ScreenId != screenId)) { DeviceSearch.Focus(); return; }
            var matches = _filteredRows.Where(item => item.ScreenId == screenId &&
                (classId is null || classId == item.ClassId) && (previous is null || item.ClassId == previous.ClassId)).Take(2).ToArray();
            if (matches is not [var row]) { DeviceSearch.Focus(); return; }
            if (scroll is not null && previous is not null) scroll.Offset = previous.Offset;
            object? target = _grouped ? ClassScreenGroups.Items.OfType<ClassroomScreenGroup>().FirstOrDefault(g => g.ClassId == row.ClassId) : row;
            if (target is null) { DeviceSearch.Focus(); return; }
            list.SelectedItem = target;
            if (list.ContainerFromItem(target) is null) list.ScrollIntoView(target);
            Dispatcher.UIThread.Post(() =>
            {
                if (!IsEffectivelyVisible || !ReferenceEquals(_snapshot, snapshot)) return;
                if (list != ActiveList || !ReferenceEquals(list.SelectedItem, target)) return;
                bool duty = previous?.Duty == true;
                var action = list.ContainerFromItem(target)?.GetVisualDescendants().OfType<Button>()
                    .FirstOrDefault(button => ReferenceEquals(button.DataContext, row) &&
                        button.Classes.Contains(duty ? "screen-duty-entry" : "screen-detail-entry"));
                if (action is not null) action.Focus();
                else DeviceSearch.Focus();
            }, DispatcherPriority.Background);
        }, DispatcherPriority.Loaded);
    }

    private void ClearClicked(object? sender, RoutedEventArgs args)
    {
        ClearSelection();
        DeviceSearch.Focus();
    }

    private void DirectoryKeyDown(object? sender, KeyEventArgs args)
    {
        if (args.Key != Key.F || args.KeyModifiers != KeyModifiers.Control) return;
        DeviceSearch.Focus();
        DeviceSearch.SelectAll();
        args.Handled = true;
    }

    private ListBox ActiveList => _grouped ? ClassScreenGroups : DeviceDirectoryRows;

    private void SwitchLayout(object? sender, RoutedEventArgs args)
    {
        if (_grouped == (sender == ByClass)) return;
        _grouped = sender == ByClass;
        _returnPosition = null;
        Render();
    }

    private void QuickFilterClicked(object? sender, RoutedEventArgs args)
    {
        _quickFilter = sender == AllDevices || sender == _quickFilter ? null : sender as Button;
        Render();
    }

    private static bool Pending(OverviewScreenItem row) => row.Pending;
    private static bool Problem(OverviewScreenItem row) => row.Attention;
    private static bool Unknown(OverviewScreenItem row) => row.Unknown;

    private void Render()
    {
        var words = (DeviceSearch.Text ?? "").Split((char[]?)null, StringSplitOptions.RemoveEmptyEntries);
        string? native = (NativeFilter.SelectedItem as ComboBoxItem)?.Tag as string;
        string? browser = (BrowserFilter.SelectedItem as ComboBoxItem)?.Tag as string;
        int activeStates = (native is null ? 0 : 1) + (browser is null ? 0 : 1);
        DeviceDirectoryFilterButton.Content = activeStates == 0 ? "筛选" : $"筛选 · {activeStates}";
        bool filtered = words.Length != 0 || native is not null || browser is not null;
        QuickFilters.IsVisible = _rows.Count != 0;
        var candidates = !filtered ? _rows : _rows.Where(row =>
            (native is null || row.Native.State == native) && (browser is null || row.Banjian.State == browser) &&
            words.All(word => row.SearchText.Contains(word, StringComparison.OrdinalIgnoreCase))).ToArray();
        AllDevices.Content = $"全部 {candidates.Count}";
        PendingDevices.Content = $"待接入 {candidates.Count(Pending)}";
        ProblemDevices.Content = $"异常 {candidates.Count(Problem)}";
        UnknownDevices.Content = $"待核对 {candidates.Count(Unknown)}";
        foreach (var button in new[] { AllDevices, PendingDevices, ProblemDevices, UnknownDevices })
            button.Classes.Set("current", button == (_quickFilter ?? AllDevices));
        var rows = _quickFilter == PendingDevices ? candidates.Where(Pending).ToArray()
            : _quickFilter == ProblemDevices ? candidates.Where(Problem).ToArray()
            : _quickFilter == UnknownDevices ? candidates.Where(Unknown).ToArray() : candidates;
        filtered |= _quickFilter is not null;
        _filteredRows = rows;
        DeviceDirectoryRows.ItemsSource = rows;
        ByClass.Classes.Set("current", _grouped);
        ByScreen.Classes.Set("current", !_grouped);
        DeviceTable.IsVisible = !_grouped && rows.Count > 0;
        ClassScreenGroups.IsVisible = _grouped && rows.Count > 0;
        ClassScreenGroups.ItemsSource = _grouped ? rows.GroupBy(row => row.ClassId).Select(group =>
        {
            var first = group.First();
            string info = string.Join("  ·  ", new[] { first.GradeName, string.IsNullOrWhiteSpace(first.ClassCode) ? group.Key : first.ClassCode, $"{group.Count()} 台" }
                .Where(text => !string.IsNullOrWhiteSpace(text)));
            return new ClassroomScreenGroup(group.Key, first.Screen.ClassName, info, group.ToArray());
        }).ToArray() : null;
        DirectorySummary.Text = _snapshot?.Term is null ? "" :
            $"共 {_rows.Count} 台大屏  ·  {_rows.Count(row => row.Attention || row.Pending || row.Unknown)} 台待关注";
        DirectorySummary.IsVisible = _snapshot?.Term is not null;
        NoScreens.IsVisible = rows.Count == 0;
        NoScreensText.Text = _snapshot is null ? _status : _snapshot.Term is null ? "暂无启用学期" :
            _rows.Count == 0 ? "本学期尚未登记大屏" : "没有符合条件的大屏";
        ResetDirectory.IsVisible = filtered;
        DeviceDirectoryFeedback.IsVisible = rows.Count > 0;
        ClearFilters.IsEnabled = filtered;
        DeviceDirectoryFeedback.Text = _snapshot is null ? _status
            : _snapshot.Term is null ? "暂无启用学期。"
            : _rows.Count == 0 ? "当前学期暂无已登记大屏。"
            : rows.Count == 0 ? $"共 {_rows.Count} 台大屏，当前筛选无结果。"
            : filtered ? $"找到 {rows.Count} 台，共 {_rows.Count} 台 · {_status}" : _status;
    }

    private void RefreshClicked(object? sender, RoutedEventArgs args) => RefreshRequested?.Invoke();

    private void OpenDiagnosticsClicked(object? sender, RoutedEventArgs args)
    {
        DiagnosticsRequested?.Invoke(DeviceSearch.Text ?? "", CloseManagement());
    }

    private void OpenDutyDirectoryClicked(object? sender, RoutedEventArgs args) => DutyRequested?.Invoke(null, null, null, CloseManagement());

    private void OpenDutyClicked(object? sender, RoutedEventArgs args)
    {
        if (_snapshot is { Term: { } term } snapshot && sender is Button { DataContext: OverviewScreenItem row } button && _filteredRows.Contains(row))
        {
            var scroll = ActiveList.GetVisualDescendants().OfType<ScrollViewer>().FirstOrDefault();
            _returnPosition = new(snapshot.School.Id, term.Id, row.ClassId, row.ScreenId, scroll?.Offset ?? default, true);
            DutyRequested?.Invoke(row.ScreenId, row.ClassId, term.Id, button);
        }
    }

    private void OpenClicked(object? sender, RoutedEventArgs args)
    {
        if (_snapshot is { Term: { } term } snapshot && sender is Button { Tag: OverviewScreenItem row } && _filteredRows.Contains(row))
        {
            var scroll = ActiveList.GetVisualDescendants().OfType<ScrollViewer>().FirstOrDefault();
            _returnPosition = new(snapshot.School.Id, term.Id, row.ClassId, row.ScreenId, scroll?.Offset ?? default, false);
            ScreenRequested?.Invoke(snapshot, row);
        }
    }
}
