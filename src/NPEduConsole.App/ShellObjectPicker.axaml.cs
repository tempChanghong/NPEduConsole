using Avalonia;
using Avalonia.Automation;
using Avalonia.Controls;
using Avalonia.Controls.Primitives;
using Avalonia.Input;
using Avalonia.Interactivity;
using Avalonia.VisualTree;

namespace NPEduConsole.App;

internal enum ShellDestination { Overview, Classes, Devices, Study, People, Audit, Status, Transfer }

/// <summary>Authorized school objects and non-mutating navigation shortcuts.</summary>
public sealed record ShellSearchItem(string ClassId, string? ScreenId, string Title, string Detail, string? SearchText = null)
{
    internal string? SchoolId { get; init; }
    internal string? TermId { get; init; }
    internal ShellDestination? Destination { get; init; }
    public string Kind => Destination is not null ? "功能" : IsScreen ? "大屏" : "班级";
    public bool IsScreen => !string.IsNullOrEmpty(ScreenId);

    public override string ToString() => string.IsNullOrEmpty(Detail) ? Title : $"{Title}，{Detail}";
}

/// <summary>
/// Ctrl+K 或 F4 打开校内检索。仅匹配主窗口提供的目录和功能别名，不读取业务详情。
/// 选择结果后，由主窗口重新核对当前学校和目标并跳转。
/// </summary>
public sealed partial class ShellObjectPicker : UserControl
{
    /// <summary>结果区最多渲染多少行；超过时提示继续输入，避免 200 项以上目录一次性铺开。</summary>
    private const int MaxRendered = 50;

    private IReadOnlyList<ShellSearchItem> _items = Array.Empty<ShellSearchItem>();
    private List<ShellSearchItem> _rendered = [];
    private string _scopeMessage = "";
    private bool? _screensOnly;
    private string _renderedQuery = "";
    private int _matchCount;
    private TopLevel? _topLevel;

    public ShellObjectPicker()
    {
        InitializeComponent();
        AutomationProperties.SetName(this, "全校对象查找");
        PickerPopup.PlacementTarget = TriggerButton;
        // F4 只在本控件内生效，避免抢走其它下拉框的 F4。
        AddHandler(KeyDownEvent, OnPickerKeyDown, RoutingStrategies.Tunnel);
    }

    /// <summary>选择后回传真实 ClassId / ScreenId，由外壳负责跳转。</summary>
    public event Action<ShellSearchItem>? TargetChosen;

    /// <summary>弹层是否已展开。</summary>
    public bool IsOpen => PickerPopup.IsOpen;

    /// <summary>当前查询文字。设置后会立即重新过滤，但不会自动打开弹层。</summary>
    public string SearchText
    {
        get => SearchBox.Text ?? "";
        set => SearchBox.Text = value ?? "";
    }

    /// <summary>当前实际渲染的结果（最多 <see cref="MaxRendered"/> 项）。</summary>
    public IReadOnlyList<ShellSearchItem> Results => _rendered;

    /// <summary>当前高亮项。</summary>
    public ShellSearchItem? Selection => ResultsList.SelectedItem as ShellSearchItem;

    /// <summary>目录范围说明；为空表示目录被视为完整。</summary>
    public string ScopeMessage => _scopeMessage;

    /// <summary>最近一次展开时给弹层设定的宽度，便于外壳与回归断言窄窗约束。</summary>
    public double PopupWidth => PopupSurface.Width;

    /// <summary>
    /// 替换目录。切校时必须立刻调用空列表，这样旧学校的对象不会留在弹层里，
    /// 旧查询文字也会被清掉；本方法不会自行展开弹层。
    /// 必须在 UI 线程调用。
    /// </summary>
    public void SetCatalog(IReadOnlyList<ShellSearchItem> items, string scopeMessage)
    {
        var previous = _items.FirstOrDefault();
        _items = items?.ToArray() ?? Array.Empty<ShellSearchItem>();
        bool sameScope = previous is { SchoolId: not null, TermId: not null } && _items.FirstOrDefault() is { } next &&
            next.SchoolId == previous.SchoolId && next.TermId == previous.TermId;
        _scopeMessage = string.IsNullOrWhiteSpace(scopeMessage) ? "" : scopeMessage.Trim();

        if (!sameScope) _screensOnly = null;
        bool focusInside = IsKeyboardFocusWithin || SearchBox.IsKeyboardFocusWithin || ResultsList.IsKeyboardFocusWithin;
        if (PickerPopup.IsOpen)
        {
            // 切校后旧弹层内容已经失效，不能让它以旧结果继续停留。
            PickerPopup.IsOpen = false;
        }

        if (!sameScope) SearchBox.Text = "";
        ResultsList.SelectedIndex = -1;
        Refresh(selectFirst: false);

        if (focusInside) TriggerButton.Focus();
    }

    /// <summary>展开弹层并把焦点放到输入框。外壳的 Ctrl+K 可直接调用；重复调用只会重新聚焦。</summary>
    public void Open()
    {
        if (!IsEffectivelyVisible || !IsEffectivelyEnabled) return;

        UpdatePopupSize();
        if (PickerPopup.IsOpen)
        {
            SearchBox.Focus();
            SearchBox.SelectAll();
            return;
        }

        PickerPopup.IsOpen = true;
    }

    /// <summary>收起弹层。焦点在弹层内时回到触发器。</summary>
    public void Close() => Close(restoreFocus: true);

    private void Close(bool restoreFocus)
    {
        bool wasOpen = PickerPopup.IsOpen;
        if (wasOpen) PickerPopup.IsOpen = false;
        // 只有弹层开着或焦点本来就在控件里时才把焦点拉回触发器，避免切校等场景抢走外部焦点。
        if (restoreFocus && (wasOpen || IsKeyboardFocusWithin)) TriggerButton.Focus();
    }

    protected override void OnAttachedToVisualTree(VisualTreeAttachmentEventArgs e)
    {
        base.OnAttachedToVisualTree(e);
        // 控件可能被移出再挂回同一窗口，先摘掉旧处理器，避免 Ctrl+K 触发两次。
        _topLevel?.RemoveHandler(KeyDownEvent, OnTopLevelKeyDown);
        _topLevel = TopLevel.GetTopLevel(this);
        // Ctrl+K 是全校级入口：焦点在班级列表或表格里时也要能打开。
        _topLevel?.AddHandler(KeyDownEvent, OnTopLevelKeyDown, RoutingStrategies.Tunnel);
    }

    protected override void OnDetachedFromVisualTree(VisualTreeAttachmentEventArgs e)
    {
        _topLevel?.RemoveHandler(KeyDownEvent, OnTopLevelKeyDown);
        _topLevel = null;
        if (PickerPopup.IsOpen) PickerPopup.IsOpen = false;
        base.OnDetachedFromVisualTree(e);
    }

    private void OnTopLevelKeyDown(object? sender, KeyEventArgs e)
    {
        if (e.Key != Key.K || (e.KeyModifiers & KeyModifiers.Control) == 0) return;
        if (!IsEffectivelyVisible || !IsEffectivelyEnabled) return;
        e.Handled = true;
        Open();
    }

    private void OnPickerKeyDown(object? sender, KeyEventArgs e)
    {
        if (e.Key != Key.F4) return;
        e.Handled = true;
        Open();
    }

    private void TriggerClicked(object? sender, RoutedEventArgs e) => Open();

    private void PickerOpened(object? sender, EventArgs e)
    {
        TriggerButton.Classes.Set("open", true);
        UpdatePopupSize();
        Refresh();
        SearchBox.Focus();
        SearchBox.SelectAll();
    }

    private void PickerClosed(object? sender, EventArgs e) => TriggerButton.Classes.Set("open", false);

    private void KindClicked(object? sender, RoutedEventArgs args)
    {
        _screensOnly = sender == AllKind ? null : sender == ScreenKind;
        Refresh();
        SearchBox.Focus();
    }

    private void SearchChanged(object? sender, TextChangedEventArgs e)
    {
        if (_renderedQuery != SearchText) Refresh();
    }

    private void SearchKeyDown(object? sender, KeyEventArgs e)
    {
        if (_renderedQuery != SearchText) Refresh();
        switch (e.Key)
        {
            case Key.Down:
                Move(1);
                e.Handled = true;
                break;
            case Key.Up:
                Move(-1);
                e.Handled = true;
                break;
            case Key.Enter:
                e.Handled = true;
                Choose(Selection);
                break;
            case Key.Escape:
                e.Handled = true;
                Close(restoreFocus: true);
                break;
        }
    }

    private void ResultsKeyDown(object? sender, KeyEventArgs e)
    {
        switch (e.Key)
        {
            case Key.Enter:
                e.Handled = true;
                Choose(ResultsList.SelectedItem as ShellSearchItem);
                break;
            case Key.Escape:
                e.Handled = true;
                Close(restoreFocus: true);
                break;
        }
    }

    private void ResultsTapped(object? sender, TappedEventArgs e)
    {
        if (!PickerPopup.IsOpen || e.Source is not Visual source ||
            source.FindAncestorOfType<ListBoxItem>(includeSelf: true) is not { } row ||
            ResultsList.ItemFromContainer(row) is not ShellSearchItem item) return;
        e.Handled = true;
        Choose(item);
    }

    private void Move(int delta)
    {
        if (_rendered.Count == 0) return;
        int index = ResultsList.SelectedIndex + delta;
        if (index < 0) index = 0;
        if (index >= _rendered.Count) index = _rendered.Count - 1;
        ResultsList.SelectedIndex = index;
        ResultsList.ScrollIntoView(_rendered[index]);
    }

    private void Choose(ShellSearchItem? item)
    {
        if (item is null || _renderedQuery != SearchText || !_rendered.Any(row => ReferenceEquals(row, item))) return;
        // 先收起弹层并显式交回焦点，再通知外壳：外壳可能立刻切页，焦点不该留在已关闭的弹层里。
        Close(restoreFocus: true);
        TargetChosen?.Invoke(item);
    }

    private void UpdatePopupSize()
    {
        var top = TopLevel.GetTopLevel(this);
        double availableWidth = (top?.ClientSize.Width ?? 900) - 32;
        double max = Math.Min(560, Math.Max(240, availableWidth));
        double min = Math.Min(452, max);
        PopupSurface.Width = Math.Clamp(Math.Max(TriggerButton.Bounds.Width, min), min, max);
        if (top is not null) PopupSurface.MaxHeight = Math.Min(420, Math.Max(180, top.ClientSize.Height - 96));
    }

    private void Refresh(bool selectFirst = true)
    {
        _renderedQuery = SearchText;
        string query = _renderedQuery.Trim();
        string[] tokens = query.Split((char[]?)null, StringSplitOptions.RemoveEmptyEntries);

        var matched = new List<(ShellSearchItem Item, int Rank, int Order)>(_items.Count);
        int order = 0;
        foreach (var item in _items)
        {
            order++;
            // Leave the unfiltered directory and class/screen tabs exclusively for school objects.
            if (item.Destination is not null && tokens.Length == 0) continue;
            if (!Matches(item, tokens)) continue;
            matched.Add((item, Rank(item, tokens), order));
        }

        int screens = matched.Count(entry => entry.Item.IsScreen);
        int shortcuts = matched.Count(entry => entry.Item.Destination is not null);
        AllKind.Content = $"全部  {matched.Count}";
        ClassKind.Content = $"班级  {matched.Count - screens - shortcuts}";
        ScreenKind.Content = $"大屏  {screens}";
        AllKind.Classes.Set("current", _screensOnly is null);
        ClassKind.Classes.Set("current", _screensOnly == false);
        ScreenKind.Classes.Set("current", _screensOnly == true);
        if (_screensOnly is { } kind) matched.RemoveAll(entry => entry.Item.Destination is not null || entry.Item.IsScreen != kind);
        _matchCount = matched.Count;
        _rendered = matched
            .OrderBy(entry => entry.Rank)
            .ThenBy(entry => entry.Order)
            .Take(MaxRendered)
            .Select(entry => entry.Item)
            .ToList();

        ResultsList.ItemsSource = _rendered;
        ResultsList.IsVisible = _rendered.Count > 0;
        // A code can identify one class plus its screens. Repeated class or screen names require an explicit choice.
        bool ambiguous = _rendered.Count > 1 && matched.Count(entry =>
            entry.Item.IsScreen == _rendered[0].IsScreen &&
            string.Equals(entry.Item.Title, _rendered[0].Title, StringComparison.OrdinalIgnoreCase)) > 1;
        bool multipleDestinations = shortcuts > 0 && _screensOnly is null && _rendered.Count > 1;
        bool multipleScreens = _rendered.Count > 1 && _rendered[0].IsScreen;
        ResultsList.SelectedIndex = selectFirst && !ambiguous && !multipleDestinations && !multipleScreens && _rendered.Count > 0 ? 0 : -1;
        if (_rendered.Count > 0 && IsOpen) ResultsList.ScrollIntoView(0);

        ScopeText.Text = _scopeMessage;
        ScopeText.IsVisible = _scopeMessage.Length > 0;

        string empty = _items.Count == 0 ? "暂无可查找的对象。" :
            tokens.Length == 0 ? "输入关键词查找功能。" : "没有匹配的班级、大屏或功能。";
        EmptyText.Text = _screensOnly is not null && _items.Count > 0 ? "该分类没有匹配项，请切换分类或修改关键词。" : empty;
        EmptyText.IsVisible = _rendered.Count == 0;

        FooterHint.Text = _matchCount > MaxRendered
            ? $"仅显示前 {MaxRendered} 项（共 {_matchCount} 项匹配），继续输入可缩小范围。"
            : multipleDestinations ? $"共 {_matchCount} 项 · 请先选择要打开的结果"
            : ambiguous ? $"共 {_matchCount} 项 · 有同名结果，请先选择班级或大屏"
            : multipleScreens ? $"共 {_matchCount} 项 · 请先选择一台大屏"
            : _matchCount > 0
                ? $"共 {_matchCount} 项 · ↑↓ 选择 · Enter 打开 · Esc 关闭"
                : "↑↓ 选择 · Enter 打开 · Esc 关闭";
    }

    private static bool Matches(ShellSearchItem item, string[] tokens)
    {
        foreach (string token in tokens)
        {
            if (!Contains(item.Title, token) && !Contains(item.Detail, token) && !Contains(item.SearchText, token))
                return false;
        }

        return true;
    }

    private static bool Contains(string? text, string token) =>
        !string.IsNullOrEmpty(text) && text.Contains(token, StringComparison.CurrentCultureIgnoreCase);

    /// <summary>名称以首个词开头优先，其次是名称命中某个词，最后是只在详情里命中；同级保持目录原顺序。</summary>
    private static int Rank(ShellSearchItem item, string[] tokens)
    {
        if (tokens.Length == 0) return 0;
        if (item.Title.StartsWith(tokens[0], StringComparison.CurrentCultureIgnoreCase)) return 0;
        foreach (string token in tokens)
        {
            if (Contains(item.Title, token)) return 1;
        }

        return 2;
    }
}
