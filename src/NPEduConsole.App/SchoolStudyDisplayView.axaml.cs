using System.Globalization;
using System.Runtime.CompilerServices;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Interactivity;
using Avalonia.Threading;
using NPEduConsole.Core;

namespace NPEduConsole.App;

public sealed record StudyDisplayLine(string Title, string Detail, StudySeatingBinding? Registration = null)
{
    public bool CanOpenField => Registration?.DeviceId is not null;
}

public sealed partial class SchoolStudyDisplayView : SchoolWorkspacePage
{
    private sealed record Choice(string Id, string Label) { public override string ToString() => Label; }
    private sealed record Target(string Type, string Id, string Label, bool Independent, bool Editable)
    {
        public override string ToString() => Label;
    }
    private sealed record Operation(SchoolStudyEdit Edit, SchoolStudyReview Preview, Target Target, Guid Id);
    private sealed record ConfirmedSave(Target Target, Guid Id, int Revision);
    private static readonly ConditionalWeakTable<ConsoleClient, Dictionary<(string, string, string), Operation>> PendingByScope = new();
    private static readonly Choice[] NoiseStyles = [new("Status", "只显示状态"), new("StatusTrend", "状态与实时趋势"),
        new("StatusDbfs", "状态与当前单位数值")];
    private static readonly Choice[] SourceModes = [new("OwnClass", "各班自己的作业"), new("SelectedClasses", "指定一个或多个来源班")];
    private readonly ConsoleClient _client = null!;
    private readonly School _school = null!;
    private readonly StudyEvidenceScope _scope = null!;
    private readonly DateOnly _date;
    private readonly bool _legacy;
    private readonly CancellationTokenSource _lifetime = new();
    private readonly StudyDisplaySourcesView _sources = new();
    private SchoolStudyCatalog _catalog = null!;
    private StudyDisplayOptions _original = null!;
    private StudyDisplayOptions? _draftBeforeReview;
    private StudyDisplaySnapshot? _display;
    private SchoolStudyReview? _review;
    private SchoolStudyEdit? _edit;
    private DeviceFieldActionView? _fieldAction;
    private bool _busy, _sending, _filling, _closed, _scopeLost, _closeConfirmed, _showPreview, _compact, _sampleSignal = true, _checkedMissing;
    private ConfirmedSave? _confirmedSave;
    private bool _catalogStale;
    private int _page;
    private DisplayPage[] _pages = [];

    private Dictionary<(string, string, string), Operation> Operations => PendingByScope.GetOrCreateValue(_client);
    private (string, string, string) OperationKey => (_school.Id, _scope.TermId, _scope.ClassId);
    private Operation? Pending => Operations.GetValueOrDefault(OperationKey);
    private Target? Selected => DisplayScopeChoice.SelectedItem as Target;
    private bool Dirty => !_catalogStale && _original is not null && (ReadControls() is not { } value || !_original.SameSettings(value));
    internal bool Published { get; private set; }
    internal bool OpenSchedule { get; private set; }

    public SchoolStudyDisplayView()
    {
        InitializeComponent();
        DisplaySourceControl.Content = _sources;
        DisplayNoiseStyle.ItemsSource = NoiseStyles;
        DisplaySourceMode.ItemsSource = SourceModes;
        _sources.SelectionChanged += (_, _) => Changed();
    }

    internal SchoolStudyDisplayView(ConsoleClient client, School school, SchoolStudyCatalog catalog, string room, DateOnly date,
        bool legacy) : this()
    {
        _client = client;
        _school = school;
        _catalog = catalog;
        _date = date;
        _legacy = legacy;
        _scope = new(school.Id, catalog.TermId!, room);
        BindTargets();
        SizeChanged += (_, _) => Arrange();
        Render();
    }

    internal override Task StartAsync()
    {
        Arrange();
        return RunAsync(Pending is { } pending ? () => VerifyAsync(pending) : ReadDisplayAsync);
    }

    internal override bool CanClose()
    {
        if (_sending) return false;
        if (_scopeLost || _closed || !Dirty || Pending is not null || _discard) return true;
        _closeConfirmed = true;
        DisplayClose.Content = "放弃草稿并返回";
        Notice("设置尚未保存。请继续编辑，或选择放弃草稿并返回。");
        return false;
    }

    private bool _discard;
    internal override void End()
    {
        _closed = true;
        _lifetime.Cancel();
        _lifetime.Dispose();
    }

    private void BindTargets(Target? previous = null, StudyDisplayOptions? preserve = null)
    {
        var room = _catalog.Classes.First(row => row.Id == _scope.ClassId);
        var local = _catalog.Policy("CLASS", room.Id);
        var grade = _catalog.Grades.FirstOrDefault(row => row.Id == room.GradeId);
        var gradePolicy = grade is null ? null : _catalog.Policy("GRADE", grade.Id);
        bool inherited = local?.Mode is null or "Inherit" && gradePolicy?.Mode == "Override";
        var current = new Target("CLASS", room.Id, inherited ? $"仅为{room.Name}单独设置" : $"本班 · {room.Name}",
            inherited, inherited || local?.Mode == "Override");
        var options = new List<Target> { current };
        if (grade is not null && gradePolicy?.Mode == "Override") options.Add(new("GRADE", grade.Id, $"年级 · {grade.Name}", false, true));
        var target = options.FirstOrDefault(row => row.Type == previous?.Type && row.Id == previous.Id) ?? (inherited ? options[1] : current);
        _filling = true;
        DisplayScopeChoice.ItemsSource = options;
        DisplayScopeChoice.SelectedItem = target;
        _filling = false;
        BindTarget(target, preserve);
        string roomLabel = grade is null || room.Name.StartsWith(grade.Name, StringComparison.Ordinal) ? room.Name : $"{grade.Name} {room.Name}";
        DisplayHeading.Text = $"{_school.Name} · {_catalog.Terms.First(row => row.Id == _scope.TermId).Name} · " +
            $"{roomLabel} · {_date:M月d日}";
    }

    private void BindTarget(Target target, StudyDisplayOptions? preserve = null)
    {
        _original = StudyDisplayOptions.Read(_catalog.BasePolicy(target.Type, target.Id));
        var value = preserve ?? _original;
        _filling = true;
        DisplayNoiseStyle.SelectedItem = NoiseStyles.SingleOrDefault(row => row.Id == value.NoiseDisplay);
        DisplaySourceMode.SelectedItem = SourceModes.SingleOrDefault(row => row.Id == value.SourceMode);
        DisplayHomeworkEnabled.IsChecked = value.HomeworkEnabled;
        DisplayRotation.Text = value.RotationSeconds.ToString(CultureInfo.InvariantCulture);
        var grades = _catalog.Grades.ToDictionary(row => row.Id, row => row.Name);
        var available = _catalog.Classes.Select(room => new StudyDisplaySourceOption(room.Id, room.Name, room.Code ?? "",
            room.GradeId is { } grade ? grades.GetValueOrDefault(grade) ?? "" : "")).ToArray();
        var removed = value.SourceClassIds.Except(available.Select(row => row.Id)).Select((id, index) =>
            new StudyDisplaySourceOption(id, $"不可用来源 {index + 1}（取消勾选后可继续）", "", ""));
        _sources.SetOptions(available.Concat(removed).ToArray(), value.SourceClassIds);
        _filling = false;
        DisplayInheritance.Text = target.Independent
            ? "保存后，本班将单独维护放映设置及日常、考试排期、监测和照片设置，不再随年级调整。"
            : target.Type == "GRADE" ? "仅影响沿用年级设置的班级。选用本班作业时，各班分别显示自己的作业。"
            : target.Editable ? "只修改本班展示和作业选项。" :
                _catalog.BasePolicy("CLASS", _scope.ClassId)?.Mode == "Disabled" ? "本班学校自习已关闭。请先核对自习安排。"
                : _legacy ? "本班沿用旧定时噪音安排。启用学校自习请先办理排期。"
                : "本班还没有自习安排。请先设置时段。";
    }

    private StudyDisplayOptions? ReadControls()
    {
        if (DisplayNoiseStyle.SelectedItem is not Choice style || DisplaySourceMode.SelectedItem is not Choice source ||
            !int.TryParse(DisplayRotation.Text, out int seconds)) return null;
        return new(style.Id, DisplayHomeworkEnabled.IsChecked == true, source.Id,
            source.Id == "SelectedClasses" ? _sources.SelectedIds.ToArray() : [], seconds);
    }

    private void ScopeChanged(object? sender, SelectionChangedEventArgs args)
    {
        if (_filling || _client is null || Selected is not { } target) return;
        if (Dirty)
        {
            var prior = _targetWithDraft;
            if (prior is not null)
            {
                _filling = true;
                DisplayScopeChoice.SelectedItem = prior;
                _filling = false;
                Notice("本范围有草稿。先保存或放弃草稿，再切换范围。");
                return;
            }
        }
        _review = null; _edit = null; _draftBeforeReview = null;
        BindTarget(target);
        _targetWithDraft = target;
        DropDraftPreview();
        Render();
    }

    private Target? _targetWithDraft;
    private void FieldSelectionChanged(object? sender, SelectionChangedEventArgs args) => Changed();
    private void FieldToggled(object? sender, RoutedEventArgs args) => Changed();
    private void FieldChanged(object? sender, TextChangedEventArgs args) => Changed();
    private void Changed()
    {
        if (_filling || _busy || _closed || _client is null) return;
        _targetWithDraft = Selected;
        _closeConfirmed = false;
        _review = null; _edit = null; _draftBeforeReview = null;
        DropDraftPreview();
        Render();
    }

    private StudyDisplaySnapshot? _savedDisplay;
    private void DropDraftPreview()
    {
        if (_display != _savedDisplay) SetDisplay(_savedDisplay);
        Notice(Dirty ? "草稿未保存。选择「预览放映效果」核对作业来源和影响范围。" : "");
    }

    private async Task RunAsync(Func<Task> work)
    {
        if (_busy || _closed) return;
        _busy = true;
        _closeConfirmed = false;
        DisplayClose.Content = "返回";
        Render();
        try { await work(); }
        catch (OperationCanceledException) when (_closed) { }
        catch (ArgumentException error) { if (!_closed) Notice(error.Message); }
        catch (ConsoleApiException error)
        {
            if (_closed) return;
            if (error.StatusCode == 401 || error.Code == "SCHOOL_ADMIN_REQUIRED")
            {
                SessionExpired?.Invoke(error);
                return;
            }
            if (_closed) return;
            if (IsDisplayScopeLost(error))
            {
                if (error.StatusCode is 401 or 403 || error.Code is "STUDY_RECEIPT_SESSION_CHANGED") _confirmedSave = null;
                _scopeLost = true;
                _savedDisplay = null;
                SetDisplay(null);
                DisplayScreenRows.ItemsSource = null;
                DisplayScopeChoice.ItemsSource = null;
            }
            Notice(error.Message);
        }
        finally { _busy = false; if (!_closed) Render(); }
    }

    private static bool IsDisplayScopeLost(ConsoleApiException error) =>
        error.StatusCode is 401 or 403 || error.Code is "TERM_NOT_ACTIVE" or "STUDY_RECEIPT_SESSION_CHANGED";

    private void Notice(string text)
    {
        DisplayNotice.Text = text;
        DisplayNotice.IsVisible = text.Length > 0;
    }

    private void Render()
    {
        var target = Selected;
        var pending = Pending;
        var canChange = !_scopeLost && !_catalogStale && !_busy && pending is null;
        var editable = canChange && target?.Editable == true;
        DisplaySavedReceipt.Text = _confirmedSave is { } saved
            ? $"学校已保存 v{saved.Revision} · {saved.Target.Label}\n操作编号 {saved.Id:D}" : null;
        DisplaySavedReceipt.IsVisible = _confirmedSave is not null;
        DisplayScopeChoice.IsEnabled = canChange;
        DisplayFields.IsEnabled = editable;
        DisplayFields.IsVisible = !_scopeLost && target?.Editable == true;
        DisplayOpenSchedule.IsVisible = !_scopeLost && target is { Type: "CLASS", Editable: false };
        DisplayOpenSchedule.IsEnabled = canChange;
        DisplaySourcePane.IsVisible = DisplaySourceMode.SelectedItem is Choice { Id: "SelectedClasses" };
        DisplayPlan.IsVisible = !_scopeLost && _review is null && pending is null;
        DisplayPlan.IsEnabled = editable && (Dirty || target?.Independent == true);
        DisplaySave.IsVisible = !_scopeLost && _review is not null && pending is null;
        DisplaySave.IsEnabled = editable && _review is not null;
        DisplaySave.Content = target?.Independent == true ? "确认本班独立并保存" : "确认保存";
        DisplayReload.IsEnabled = !_scopeLost && !_busy && pending is null;
        DisplayDiscard.IsVisible = editable && Dirty;
        DisplayCheckReceipt.IsVisible = !_scopeLost && pending is not null;
        DisplayRetry.IsVisible = DisplayCheckReceipt.IsVisible && _checkedMissing;
        DisplayCheckReceipt.IsEnabled = DisplayRetry.IsEnabled = !_busy;
        DisplayClose.IsEnabled = !_sending;
        DisplayImpactPanel.IsVisible = _review is not null;
        DisplayRefreshScreens.IsEnabled = !_scopeLost && !_catalogStale && !_busy;
        DisplayScreenRows.IsEnabled = DisplayRefreshScreens.IsEnabled;
        RenderSample();
    }

    private void Arrange()
    {
        _compact = Bounds.Width is > 0 and < 900;
        ShowDisplaySettings.IsVisible = ShowDisplayPreview.IsVisible = _compact;
        DisplayColumns.ColumnDefinitions[0].Width = new(1, GridUnitType.Star);
        DisplayColumns.ColumnDefinitions[1].Width = _compact ? new(0) : new(1, GridUnitType.Star);
        DisplayColumns.ColumnSpacing = _compact ? 0 : 8;
        DisplaySettingsPane.IsVisible = !_compact || !_showPreview;
        DisplayPreviewPane.IsVisible = !_compact || _showPreview;
        Grid.SetColumn(DisplayPreviewPane, _compact ? 0 : 1);
        ShowDisplaySettings.Classes.Set("accent", !_showPreview);
        ShowDisplayPreview.Classes.Set("accent", _showPreview);
    }

    private void ShowSettings(object? sender, RoutedEventArgs args) { _showPreview = false; Arrange(); }
    private void ShowPreview(object? sender, RoutedEventArgs args) { _showPreview = true; Arrange(); }
    private void OpenScheduleClicked(object? sender, RoutedEventArgs args)
    {
        if (!CanClose()) return;
        OpenSchedule = true;
        Close();
    }
    private void BackClicked(object? sender, RoutedEventArgs args)
    {
        if (_sending) return;
        _discard = _closeConfirmed;
        Close();
    }
}
