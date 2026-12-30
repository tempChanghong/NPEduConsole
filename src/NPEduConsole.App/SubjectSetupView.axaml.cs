using System.ComponentModel;
using Avalonia.Automation;
using Avalonia.Controls;
using Avalonia.Interactivity;
using Avalonia.Input;
using Avalonia.Threading;
using Avalonia.VisualTree;
using NPEduConsole.Core;

namespace NPEduConsole.App;

internal sealed record UnconfirmedSubjectSetup(SubjectSetupRow[] PreviewRows, SubjectSetupTarget[] Submitted);

public sealed class SubjectSetupCell(SubjectSetupRow row, bool included, bool canExclude, Action<SubjectSetupCell> changed,
    string? previousState = null)
    : INotifyPropertyChanged
{
    private bool _included = included;
    public SubjectSetupRow Row { get; } = row;
    public bool CanExclude { get; } = canExclude;
    public bool Included
    {
        get => _included;
        set
        {
            if (_included == value) return;
            _included = value;
            foreach (string property in new[] { nameof(Included), nameof(IsExcluded), nameof(IsConflict),
                         nameof(IsPresent), nameof(IsNew), nameof(StateText) })
                PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(property));
            changed(this);
        }
    }
    public string Title => $"{Row.ClassName} · {Row.SubjectName}";
    public bool IsExcluded => CanExclude && !Included;
    public bool IsConflict => Included && !Row.CanApply && CanExclude;
    public bool IsPresent => !IsExcluded && Row.State == "PRESENT";
    public bool IsNew => !IsExcluded && Row.State is "ADD" or "ADDED";
    public string StateText => IsExcluded ? "已排除" : StateLabel(Row.State);
    public string Detail => previousState is null ? Row.Message
        : $"预览：{StateLabel(previousState)} · 当前：{StateLabel(Row.State)}" +
            (Row.CanApply ? "" : $" · {Row.Message}");
    public bool HasDetail => previousState is not null || Row.State is "WALKING_CONFLICT" or "INVALID";

    private static string StateLabel(string state) => state switch
    {
        "ADD" => "将新增",
        "ADDED" => "已新增",
        "PRESENT" => "已随班开设",
        "WALKING_CONFLICT" => "走班冲突",
        _ => "待核对"
    };

    public event PropertyChangedEventHandler? PropertyChanged;
    public string ToggleLabel => $"包含 {Title}";
    public string ToggleId => $"SubjectSetupPair-{Row.ClassId}-{Row.SubjectId}";
    public override string ToString() => Title;
}

public sealed partial class SubjectSetupView : SchoolWorkspacePage
{
    private readonly ConsoleClient _client = null!;
    private readonly School _school = null!;
    private readonly string _termId = "", _classId = "";
    private readonly string[] _initialClasses = [];
    private readonly CancellationTokenSource _lifetime = new();
    private readonly Dictionary<string, CheckBox> _rooms = new(StringComparer.Ordinal);
    private readonly Dictionary<string, CheckBox> _subjects = new(StringComparer.Ordinal);
    private readonly HashSet<SubjectSetupTarget> _excluded = [];
    private SubjectSetupCell[] _cells = [];
    private SubjectSetupCatalog? _catalog;
    private SchoolSubjectCatalogView? _catalogPage;
    private SchoolSubject? _confirmedSubject;
    private bool _directoryUnsupported;
    private bool _choicesOpen = true;
    internal UnconfirmedSubjectSetup? Pending { get; private set; }
    private bool _validPreview, _busy, _saving, _closed, _scopeChanged;
    internal SubjectSetupTarget? NextTeaching { get; private set; }
    internal Action<UnconfirmedSubjectSetup?>? RememberPending { get; init; }
    private MainWindow Owner => (MainWindow)TopLevel.GetTopLevel(this)!;
    private bool _dirty, _discard;

    public SubjectSetupView() => InitializeComponent();

    internal SubjectSetupView(ConsoleClient client, School school, string termId, string classId, string[] initialClasses,
        UnconfirmedSubjectSetup? pending) : this()
    {
        _client = client;
        _school = school;
        _termId = termId;
        _classId = classId;
        _initialClasses = initialClasses;
        SubjectSetupScope.Text = school.Name;
        if (pending is not null)
        {
            Pending = pending;
            _excluded.UnionWith(pending.PreviewRows.Select(row => row.Target).Except(pending.Submitted));
            _choicesOpen = false;
            ShowRows(pending.PreviewRows, true);
        }
        KeyDown += (_, e) =>
        {
            if (e.Key != Key.Escape || SubjectSetupTeachingPicker.IsDropDownOpen) return;
            e.Handled = true;
            if (SetupExit.IsVisible) ContinueSetup();
            else if (SetupSubjectSearch.IsFocused && !string.IsNullOrEmpty(SetupSubjectSearch.Text)) SetupSubjectSearch.Clear();
            else Close();
        };
        Render();
    }

    internal override async Task StartAsync()
    {
        await RunAsync(ReadCatalogAsync);
        if (_closed || !IsEffectivelyVisible) return;
        Control focus = Pending is not null || _catalog is null ? SubjectSetupReadButton :
            _subjects.Values.FirstOrDefault() is { } first ? first : SubjectSetupNewSubjectButton;
        focus.Focus(NavigationMethod.Tab);
    }

    internal override bool CanClose()
    {
        if (_saving) return false;
        if (!_dirty || _discard || Pending is not null || _scopeChanged) return true;
        SetupExit.IsVisible = true;
        SetupContinue.Focus(NavigationMethod.Tab);
        return false;
    }

    private void ContinueSetup()
    {
        SetupExit.IsVisible = false;
        SubjectSetupCloseButton.Focus(NavigationMethod.Tab);
    }

    private void ContinueSetupClicked(object? sender, RoutedEventArgs args) => ContinueSetup();

    private void DiscardSetupClicked(object? sender, RoutedEventArgs args)
    {
        if (_saving) return;
        _discard = true;
        Close();
    }

    internal override void End()
    {
        if (_closed) return;
        _closed = true;
        RememberPending?.Invoke(Pending);
        _lifetime.Cancel();
        _lifetime.Dispose();
    }

    private async Task ReadCatalogAsync()
    {
        bool first = _catalog is null;
        var selectedRooms = (first ? Pending?.PreviewRows.Select(row => row.ClassId) ?? _initialClasses : CheckedIds(_rooms))
            .ToHashSet(StringComparer.Ordinal);
        var selectedSubjects = (first && Pending is { } pending ? pending.PreviewRows.Select(row => row.SubjectId) : CheckedIds(_subjects))
            .ToHashSet(StringComparer.Ordinal);
        var catalog = await _client.GetSubjectSetupAsync(_school.Id, _termId, _classId, _lifetime.Token);
        if (_closed) return;
        if (_confirmedSubject is { } created && catalog.Subjects.Any(subject => subject.Id == created.Id))
            selectedSubjects.Add(created.Id);
        _catalog = catalog;
        _scopeChanged = false;
        var entryClass = catalog.Classes.Single(room => room.Id == _classId);
        SubjectSetupScope.Text = $"{_school.Name} · 当前学期 · 从{entryClass.Name}进入";
        BindChoices(SubjectSetupClasses, _rooms, catalog.Classes.Select(room => (room.Id, room.Name)), selectedRooms, "SubjectSetupClass-");
        BindChoices(SubjectSetupSubjects, _subjects, catalog.Subjects.Select(subject => (subject.Id, subject.ToString())),
            selectedSubjects, "SubjectSetupSubject-");
        SetupSubjectSearch.IsVisible = _subjects.Count >= 8;
        if (!SetupSubjectSearch.IsVisible || _confirmedSubject is not null) SetupSubjectSearch.Clear();
        FilterSubjects();
        if (Pending is not null)
        {
            SubjectSetupFeedback.Text = "已恢复上次待核对的选择。请先读取服务器规则。";
            return;
        }
        _choicesOpen = true;
        InvalidatePreview();
        if (_confirmedSubject is { } confirmed)
        {
            if (_subjects.TryGetValue(confirmed.Id, out var checkbox))
            {
                _confirmedSubject = null;
                _dirty = true;
                SubjectSetupFeedback.Text = $"已加入全校学科目录并选中 {confirmed.Name}。核对班级和学科后预览。";
                Dispatcher.UIThread.Post(() =>
                {
                    if (_closed || !IsEffectivelyVisible || !_subjects.TryGetValue(confirmed.Id, out var current) || current != checkbox) return;
                    checkbox.BringIntoView();
                    checkbox.Focus();
                }, DispatcherPriority.Loaded);
            }
            else
            {
                _scopeChanged = true;
                SubjectSetupFeedback.Text = $"已确认创建 {confirmed.Name}，当前学科目录还未读到这门学科，请刷新核对。";
            }
        }
        else SubjectSetupFeedback.Text = catalog.Subjects.Length == 0
            ? "学校还没有学科。可先勾选班级，再新建所需学科。"
            : "选择班级和学科后预览。已有授课规则保持不变。";
    }

    private void BindChoices(Panel panel, Dictionary<string, CheckBox> checks, IEnumerable<(string Id, string Title)> choices,
        HashSet<string> selected, string prefix)
    {
        checks.Clear();
        panel.Children.Clear();
        foreach (var (id, title) in choices)
        {
            var check = new CheckBox { Content = title, IsChecked = selected.Contains(id) };
            ToolTip.SetTip(check, title);
            AutomationProperties.SetAutomationId(check, prefix + id);
            check.IsCheckedChanged += (_, _) => { _dirty = true; InvalidatePreview(); };
            panel.Children.Add(check);
            checks.Add(id, check);
        }
    }

    private void SearchSubjects(object? sender, TextChangedEventArgs args)
    {
        if (_closed || _catalog is null) return;
        FilterSubjects();
        SetupSubjectScroll.Offset = default;
        Render();
    }

    private void FilterSubjects()
    {
        var query = SetupSubjectSearch.Text?.Trim() ?? "";
        foreach (var check in _subjects.Values)
            check.IsVisible = query.Length == 0 || check.Content?.ToString()?.Contains(query, StringComparison.OrdinalIgnoreCase) == true;
        SubjectSetupEmptySubjects.Text = _subjects.Count == 0 ? "全校学科目录为空。" : "未找到匹配的学科。";
        SubjectSetupEmptySubjects.IsVisible = !_subjects.Values.Any(c => c.IsVisible);
    }

    private static IEnumerable<string> CheckedIds(Dictionary<string, CheckBox> choices) =>
        choices.Where(row => row.Value.IsChecked == true).Select(row => row.Key);

    private void InvalidatePreview()
    {
        if (_validPreview) SubjectSetupFeedback.Text = "选择已变化，请重新预览。";
        _validPreview = false;
        _choicesOpen = true;
        ShowRows([], false);
        ClearTeaching();
        Render();
    }

    private void ClearTeaching()
    {
        SubjectSetupTeachingPicker.ItemsSource = null;
        SubjectSetupTeachingRow.IsVisible = SubjectSetupTeachingButton.IsVisible = false;
    }

    private void ShowRows(IEnumerable<SubjectSetupRow> rows, bool canExclude,
        IReadOnlyDictionary<SubjectSetupTarget, string>? previousStates = null)
    {
        _cells = rows.Select(row => new SubjectSetupCell(row, !_excluded.Contains(row.Target), canExclude, ChoiceChanged,
            previousStates?.GetValueOrDefault(row.Target))).ToArray();
        if (!_cells.Any(cell => cell.HasDetail) && SubjectSetupConflictFilter.IsChecked == true)
            SubjectSetupConflictFilter.IsChecked = false;
        FilterRows();
    }

    private void FilterRows()
    {
        SubjectSetupRows.ItemsSource = SubjectSetupConflictFilter.IsChecked == true
            ? _cells.Where(cell => cell.HasDetail).ToArray() : _cells;
    }

    private void ConflictFilterChanged(object? sender, RoutedEventArgs args)
    {
        if (SubjectSetupRows is not null) FilterRows();
    }

    private void ToggleChoicesClicked(object? sender, RoutedEventArgs args)
    {
        if (_cells.Length == 0) return;
        _choicesOpen = !_choicesOpen;
        Render();
    }

    private void FocusRow(SubjectSetupCell? target)
    {
        if (target is null) return;
        Dispatcher.UIThread.Post(() =>
        {
            if (_closed || !_cells.Contains(target)) return;
            SubjectSetupRows.SelectedItem = target;
            SubjectSetupRows.ScrollIntoView(target);
            Dispatcher.UIThread.Post(() =>
            {
                if (_closed || !ReferenceEquals(SubjectSetupRows.SelectedItem, target)) return;
                var toggle = SubjectSetupRows.GetVisualDescendants().OfType<CheckBox>().FirstOrDefault(control =>
                    AutomationProperties.GetAutomationId(control) == target.ToggleId && control.IsEffectivelyVisible);
                toggle?.Focus(NavigationMethod.Tab);
            }, DispatcherPriority.Background);
        }, DispatcherPriority.Loaded);
    }

    private void ChoiceChanged(SubjectSetupCell cell)
    {
        _dirty = true;
        if (cell.Included) _excluded.Remove(cell.Row.Target); else _excluded.Add(cell.Row.Target);
        if (_validPreview) UpdatePreviewMessage();
        Render();
    }

    private void UpdatePreviewMessage()
    {
        SubjectSetupFeedback.Text = _cells.Any(cell => cell.Included && !cell.Row.CanApply)
            ? "含走班或失效安排。可逐行排除冲突项，本次保存只补设随班授课科目。"
            : "请核对逐班逐科的安排，再确认保存。";
    }

    private void Render()
    {
        bool editable = !_busy && !_closed && !_scopeChanged && _catalog is not null && Pending is null;
        int selectedClasses = CheckedIds(_rooms).Count();
        int selectedSubjects = CheckedIds(_subjects).Count();
        long count = (long)selectedClasses * selectedSubjects;
        var included = _cells.Where(cell => cell.Included).ToArray();
        SubjectSetupInputs.IsVisible = _choicesOpen && _catalog is not null;
        SetupReview.IsVisible = !SubjectSetupInputs.IsVisible && _cells.Length > 0;
        SubjectSetupInputs.IsEnabled = editable;
        SubjectSetupNewSubjectButton.IsEnabled = editable && _catalogPage is null;
        SubjectSetupChoiceButton.IsVisible = _cells.Length > 0 && _catalog is not null && Pending is null;
        SubjectSetupChoiceButton.Content = _choicesOpen ? "查看结果" : "更改班级与学科";
        SubjectSetupChoiceButton.IsEnabled = editable;
        SubjectSetupConflictFilter.IsVisible = SetupReview.IsVisible && _cells.Any(cell => cell.HasDetail);
        SubjectSetupConflictFilter.IsEnabled = !_busy;
        SubjectSetupPreviewButton.Classes.Set("accent", !_validPreview);
        SubjectSetupApplyButton.Classes.Set("accent", _validPreview);
        SubjectSetupCloseButton.IsEnabled = !_saving;
        SubjectSetupCloseButton.Content = Pending is null ? "返回" : "返回，稍后核对";
        SubjectSetupRows.Classes.Set("locked", _busy || Pending is not null || _scopeChanged);
        SubjectSetupRows.IsVisible = _cells.Length > 0;
        SubjectSetupReadButton.IsEnabled = !_busy;
        SubjectSetupReadButton.Content = Pending is null ? "刷新目录" : "核对保存结果";
        SubjectSetupPreviewButton.IsVisible = SubjectSetupApplyButton.IsVisible = Pending is null && !SubjectSetupTeachingRow.IsVisible;
        SubjectSetupPreviewButton.IsEnabled = editable && count > 0;
        SubjectSetupApplyButton.IsEnabled = editable && SetupReview.IsVisible && _validPreview && included.Length > 0 && included.All(cell => cell.Row.CanApply);
        SubjectSetupTeachingButton.IsVisible = SetupReview.IsVisible && SubjectSetupTeachingRow.IsVisible;
        SubjectSetupTeachingButton.IsEnabled = editable && SetupReview.IsVisible && SubjectSetupTeachingPicker.SelectedItem is SubjectSetupCell;
        SubjectSetupTeachingPicker.IsEnabled = editable;
        SubjectSetupReadButton.Classes.Set("accent", Pending is not null);
        SubjectSetupWebButton.IsVisible = Pending is null;
        SubjectSetupWebButton.IsEnabled = !_busy && _catalogPage is null;
        SubjectSetupWebButton.Content = _directoryUnsupported ? "网页学科目录" : "打开学科目录";
        SubjectSetupCount.IsVisible = !_scopeChanged && (_cells.Length > 0 || _catalog is { Subjects.Length: > 0 });
        SubjectSetupCount.Text = Pending is { } pending ? $"待核对 {pending.Submitted.Length} 项 · 已保留本次选择"
            : SubjectSetupTeachingRow.IsVisible ? "选择班级和学科，继续分配任课教师。"
            : _cells.Length > 0 ? $"纳入 {included.Select(cell => cell.Row.ClassId).Distinct().Count()} 个班级（已选 {selectedClasses} 个）" +
                $"  ·  将新增 {included.Count(cell => cell.Row.State == "ADD")} 项" +
                $"  ·  已随班 {included.Count(cell => cell.Row.State == "PRESENT")} 项  ·  冲突 {included.Count(cell => cell.IsConflict)} 项" +
                $"  ·  已排除 {_cells.Length - included.Length} 项"
            : $"已选 {selectedClasses} 个班级 · {selectedSubjects} 门学科" + (count > 0 ? $" · 共 {count} 项" : "");
        if (SubjectSetupInputs.IsVisible && !string.IsNullOrWhiteSpace(SetupSubjectSearch.Text))
        {
            int hidden = _subjects.Values.Count(c => !c.IsVisible && c.IsChecked == true);
            if (hidden > 0) SubjectSetupCount.Text += $" · 其中 {hidden} 门已选学科未显示";
        }
    }

    private async void PreviewClicked(object? sender, RoutedEventArgs args) => await RunAsync(async () =>
    {
        _validPreview = false;
        ClearTeaching();
        var rooms = CheckedIds(_rooms).ToArray();
        var subjects = CheckedIds(_subjects).ToArray();
        if ((long)rooms.Length * subjects.Length > 4000)
        {
            SubjectSetupFeedback.Text = "每次最多配置 4000 个班级与学科组合，请减少本次选择。";
            return;
        }
        var targets = rooms.SelectMany(room => subjects.Select(subject => new SubjectSetupTarget(room, subject))).ToArray();
        SubjectSetupFeedback.Text = "正在核对所选班级和学科…";
        var preview = await _client.PreviewSubjectSetupAsync(_school.Id, _termId, _classId, targets, _lifetime.Token);
        if (_closed) return;
        _validPreview = true;
        _choicesOpen = false;
        ShowRows(preview.Rows, true);
        UpdatePreviewMessage();
        FocusRow(_cells.FirstOrDefault(cell => cell.IsConflict));
    });

    private async void ApplyClicked(object? sender, RoutedEventArgs args)
    {
        if (!SubjectSetupApplyButton.IsEffectivelyVisible || !SubjectSetupApplyButton.IsEffectivelyEnabled) return;
        await RunAsync(async () =>
        {
            var selected = _cells.Where(cell => cell.Included).Select(cell => cell.Row).ToArray();
            _validPreview = false;
            _saving = true;
            Render();
            SubjectSetupFeedback.Text = "正在保存随班授课科目…";
            SubjectSetupResult result;
            try { result = await _client.SaveSubjectSetupAsync(_school.Id, _termId, _classId, selected, _lifetime.Token); }
            catch (ConsoleApiException error) when (error.StatusCode is 0 or 408 or >= 500)
            {
                Pending = new(_cells.Select(cell => cell.Row).ToArray(), selected.Select(row => row.Target).ToArray());
                await VerifyAsync();
                return;
            }
            finally { _saving = false; }
            if (_closed) return;
            if (result.State == "APPLIED")
            {
                var changed = result.Rows.Count(row => row.State == "ADDED");
                ShowResult(result.Rows, changed > 0 ? $"已保存 {changed} 项新增授课科目。"
                    : "所选学科已随班开设，无需修改。");
                return;
            }
            var updated = result.Rows.ToDictionary(row => row.Target);
            var previous = _cells.Where(cell => updated.ContainsKey(cell.Row.Target))
                .ToDictionary(cell => cell.Row.Target, cell => cell.Row.State);
            ShowRows(_cells.Select(cell => updated.GetValueOrDefault(cell.Row.Target, cell.Row)).ToArray(), true, previous);
            SubjectSetupFeedback.Text = result.State == "STALE"
                ? $"本批未写入。下列安排已变化：{string.Join("、", result.Rows.Take(3).Select(row => $"{row.ClassName} · {row.SubjectName}"))}。请重新预览。"
                : "本批未写入。请取消冲突项后重新预览。";
            FocusRow(_cells.FirstOrDefault(cell => cell.Row.Target == result.Rows[0].Target));
        });
    }

    private async Task VerifyAsync()
    {
        if (Pending is not { } pending) return;
        SubjectSetupFeedback.Text = "保存回执未确认，正在只读核对服务器规则…";
        var preview = await _client.PreviewSubjectSetupAsync(_school.Id, _termId, _classId, pending.Submitted, _lifetime.Token);
        if (_closed) return;
        Pending = null;
        if (preview.Rows.All(row => row.State == "PRESENT"))
        {
            ShowResult(preview.Rows, "已核对，服务器当前规则与本次选择一致。");
            return;
        }
        var current = preview.Rows.ToDictionary(row => row.Target);
        var different = preview.Rows.Where(row => row.State != "PRESENT").Select(row => row.Target).ToHashSet();
        var previous = _cells.Where(cell => different.Contains(cell.Row.Target)).ToDictionary(cell => cell.Row.Target, cell => cell.Row.State);
        ShowRows(_cells.Select(cell => current.GetValueOrDefault(cell.Row.Target, cell.Row)).ToArray(), true, previous);
        SubjectSetupFeedback.Text = "已核对，服务器规则与本次选择有差异。请核对后重新预览。";
        FocusRow(_cells.FirstOrDefault(cell => different.Contains(cell.Row.Target)));
    }

    private void ShowResult(SubjectSetupRow[] rows, string message)
    {
        _dirty = false;
        _choicesOpen = false;
        ShowRows(rows, false);
        SubjectSetupTeachingPicker.ItemsSource = _cells.OrderByDescending(cell => cell.Row.State == "ADDED")
            .ThenByDescending(cell => cell.Row.ClassId == _classId).ToArray();
        SubjectSetupTeachingPicker.SelectedIndex = 0;
        SubjectSetupTeachingRow.IsVisible = SubjectSetupTeachingButton.IsVisible = true;
        SubjectSetupFeedback.Text = message;
    }

    private async void ReadClicked(object? sender, RoutedEventArgs args) =>
        await RunAsync(() => Pending is null ? ReadCatalogAsync() : VerifyAsync());

    private async void NewSchoolSubjectClicked(object? sender, RoutedEventArgs args)
    {
        if (_closed || !SubjectSetupNewSubjectButton.IsEffectivelyEnabled || _catalogPage is not null) return;
        var window = new SchoolSubjectCatalogView(_client, _school, returnToSetup: true)
        {
            SessionExpired = error => { if (!_closed) SessionExpired?.Invoke(error); }
        };
        _catalogPage = window;
        Render();
        try { await window.ShowInShellAsync(Owner); }
        finally { if (_catalogPage == window) _catalogPage = null; }
        if (_closed) return;
        if (window.CreatedSubject is { } subject)
        {
            _confirmedSubject = subject;
            await RunAsync(ReadCatalogAsync);
        }
        else
        {
            Render();
            SubjectSetupNewSubjectButton.Focus();
        }
    }

    private async void OpenSubjectDirectoryClicked(object? sender, RoutedEventArgs args)
    {
        if (_busy || _closed || Pending is not null || _catalogPage is not null) return;
        if (_directoryUnsupported)
        {
            SubjectSetupFeedback.Text = SchoolAdminBrowser.Link(_catalog?.AdminUrl, _school.Id, _termId, "structure") is { } url && SchoolAdminBrowser.Open(url) ?
                "已打开网页学科目录。修改后请回到这里刷新班级和学科。" : "请在网页的「组织与班级 → 学校与学科」继续。";
            return;
        }
        var window = new SchoolSubjectCatalogView(_client, _school) { SessionExpired = error => { if (!_closed) SessionExpired?.Invoke(error); } };
        _catalogPage = window;
        Render();
        try { await window.ShowInShellAsync(Owner); }
        finally { _catalogPage = null; }
        if (_closed) return;
        _directoryUnsupported = window.DirectoryUnsupported;
        if (_directoryUnsupported)
            SubjectSetupFeedback.Text = "当前服务器仅支持网页学科目录。已选班级和学科已保留。";
        else if (window.DirectoryChanged)
            await RunAsync(ReadCatalogAsync);
        Render();
        SubjectSetupWebButton.Focus();
    }

    private void TeachingSelectionChanged(object? sender, SelectionChangedEventArgs args) => Render();

    private void TeachingClicked(object? sender, RoutedEventArgs args)
    {
        if (!SubjectSetupTeachingButton.IsEffectivelyVisible || !SubjectSetupTeachingButton.IsEffectivelyEnabled || SubjectSetupTeachingPicker.SelectedItem is not SubjectSetupCell selected) return;
        NextTeaching = selected.Row.Target;
        Close();
    }

    private async Task RunAsync(Func<Task> work)
    {
        if (_busy || _closed) return;
        _busy = true;
        Render();
        try { await work(); }
        catch (OperationCanceledException) when (_closed) { }
        catch (ConsoleApiException error)
        {
            if (_closed) return;
            _scopeChanged = _confirmedSubject is not null || error.Code is "SUBJECT_SETUP_TERM_CHANGED" or "SUBJECT_SETUP_CLASS_CHANGED" || error.StatusCode == 403;
            SubjectSetupFeedback.Text = Pending is null ? error.Message : $"保存回执仍未确认。{error.Message}";
            if (_confirmedSubject is { } saved && error.StatusCode is not (401 or 403))
                SubjectSetupFeedback.Text = $"{saved.Name} 已加入全校学科目录。{error.Message}";
            if (error.StatusCode is 401 or 403)
            {
                Pending = null;
                _excluded.Clear();
                ShowRows([], false);
            }
            if (error.StatusCode == 401) SessionExpired?.Invoke(error);
        }
        finally { _busy = false; if (!_closed) Render(); }
    }

    private void CloseClicked(object? sender, RoutedEventArgs args) => Close();
}
