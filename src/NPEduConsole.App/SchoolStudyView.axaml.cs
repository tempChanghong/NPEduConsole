using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Interactivity;
using Avalonia.Threading;
using NPEduConsole.Core;

namespace NPEduConsole.App;

public sealed record SchoolStudyDayOption(DateOnly Date, string Start = "", string End = "", string Note = "")
{
    public string Weekday => "周" + "一二三四五六日"[((int)Date.DayOfWeek + 6) % 7];
    public string Day => Date.Day.ToString();
    public string ShortDate => $"{Weekday} {Date.Day}";
    public string Description => $"{Date:M月d日} {Weekday} {Note}";
    public override string ToString() => Description;
}
public sealed record SchoolStudyRoomRow(SchoolStudyCalendarRoom Room, string Name, string Source, string Daily, string Exam)
{
    public override string ToString() => Name;
}

public sealed partial class SchoolStudyView : UserControl
{
    private readonly ConsoleClient _client = null!;
    private readonly School _school = null!;
    private readonly CancellationTokenSource _lifetime = new();
    private SchoolStudyCatalog? _catalog;
    private SchoolStudyCalendar? _calendar;
    private CancellationTokenSource? _read;
    private Control? _child;
    private CancellationTokenSource? _recordLookup;
    private DateOnly _week, _date;
    private string? _gradeId, _roomId;
    private SchoolStudyCalendarRoom? _weekRoom;
    private bool _examWeek;
    private bool _filling, _busy, _closed;

    internal Action<ConsoleApiException>? ScopeUnavailable { get; set; }
    internal Action? CloseRequested { get; set; }

    public SchoolStudyView() => InitializeComponent();

    internal SchoolStudyView(ConsoleClient client, School school, string? initialRoom) : this()
    {
        _client = client;
        _school = school;
        _roomId = initialRoom;
        _date = SchoolToday();
        _week = Monday(_date);
        SchoolStudyScope.Text = school.Name;
        Loaded += Start;

        async void Start(object? sender, RoutedEventArgs args)
        {
            Loaded -= Start;
            if (_closed) return;
            ArrangeStudyWindow(force: true);
            await LoadAsync(readCatalog: true);
        }
        SizeChanged += (_, _) => Dispatcher.UIThread.Post(() => { if (!_closed) ArrangeStudyWindow(); }, DispatcherPriority.Loaded);
        BindWeek();
        UpdateControls();
    }

    internal void End()
    {
        if (_closed) return;
        _closed = true;
        _lifetime.Cancel();
        _read?.Cancel();
        _lifetime.Dispose();
    }

    internal static DateOnly SchoolToday() => DateOnly.FromDateTime(DateTimeOffset.UtcNow.ToOffset(TimeSpan.FromHours(8)).DateTime);
    private static readonly DateOnly Earliest = new(2000, 1, 1), Latest = new(9998, 12, 31);
    private static DateOnly Monday(DateOnly value)
    {
        var week = value.AddDays(-(((int)value.DayOfWeek + 6) % 7));
        return week < Earliest ? Earliest : week > Latest.AddDays(-6) ? Latest.AddDays(-6) : week;
    }
    private SchoolStudyRoomRow? Room => StudyRooms.SelectedItem as SchoolStudyRoomRow;

    private async Task LoadAsync(bool readCatalog = false)
    {
        _read?.Cancel();
        using var read = _read = CancellationTokenSource.CreateLinkedTokenSource(_lifetime.Token);
        _busy = true;
        _calendar = null;
        BindRooms();
        SchoolStudyStatus.Text = "正在读取学校安排…";
        try
        {
            if (_catalog is null || readCatalog)
            {
                var catalog = await _client.ReadSchoolStudyAsync(_school.Id, read.Token);
                if (_read != read || _closed) return;
                _catalog = catalog;
                _gradeId = catalog.Grades.FirstOrDefault(row => row.Id == _gradeId)?.Id ??
                    catalog.Classes.FirstOrDefault(row => row.Id == _roomId)?.GradeId ?? catalog.Grades.FirstOrDefault()?.Id;
                SchoolStudyScope.Text = $"{_school.Name} · {catalog.Terms.FirstOrDefault(row => row.Id == catalog.TermId)?.Name ?? "暂无启用学期"}";
                _filling = true;
                SchoolStudyGrade.ItemsSource = catalog.Grades;
                SchoolStudyGrade.SelectedItem = catalog.Grades.FirstOrDefault(row => row.Id == _gradeId);
                _filling = false;
            }
            if (_catalog.TermId is not { } term) { SchoolStudyStatus.Text = "请先在学期管理启用学期。"; return; }
            if (_gradeId is not { } grade) { SchoolStudyStatus.Text = "当前学期暂无年级。"; return; }
            var calendar = await _client.ReadSchoolStudyCalendarAsync(_school.Id, term, grade, _week, 7, read.Token);
            if (_read != read || _closed) return;
            _calendar = calendar;
            SchoolStudyStatus.Text = calendar.Classes.Length == 0 ? "该年级暂无启用的行政班。" : "";
        }
        catch (OperationCanceledException) when (read.IsCancellationRequested) { }
        catch (ConsoleApiException error)
        {
            if (_read != read || _closed) return;
            if (error.StatusCode == 401 || (error.StatusCode == 403 && error.Code == "SCHOOL_ADMIN_REQUIRED"))
                ScopeUnavailable?.Invoke(error);
            if (_closed) return;
            SchoolStudyStatus.Text = error.Code == "TERM_NOT_ACTIVE" ? "启用学期已变化，请刷新后查看新学期。" : error.Message;
        }
        finally
        {
            if (_read == read)
            {
                _read = null;
                _busy = false;
                if (!_closed) BindRooms();
            }
        }
    }

    private void BindWeek()
    {
        _filling = true;
        StudyJumpDate.SelectedDate = _date.ToDateTime(TimeOnly.MinValue);
        _filling = false;
        StudyWeekLabel.Text = $"{_week:yyyy/M/d} – {_week.AddDays(6):M/d} · 学校时间";
    }

    private void BindWeekTiles(bool force = false)
    {
        var room = Room?.Room;
        if (!force && ReferenceEquals(_weekRoom, room) &&
            StudyDays.SelectedItem is SchoolStudyDayOption current && current.Date == _date) return;
        _weekRoom = room;
        var options = Enumerable.Range(0, 7).Select(i =>
        {
            var date = _week.AddDays(i);
            if (room is null) return new SchoolStudyDayOption(date, "—");
            var mode = _examWeek ? room.Dates[i].Exam : room.Dates[i].Daily;
            return WeekTile(date, mode, room.Source);
        }).ToArray();
        _filling = true;
        StudyDays.ItemsSource = options;
        StudyDays.SelectedIndex = _date.DayNumber - _week.DayNumber;
        _filling = false;
        StudyDailyWeek.Classes.Set("selected", !_examWeek);
        StudyExamWeek.Classes.Set("selected", _examWeek);
        Avalonia.Automation.AutomationProperties.SetName(StudyDays,
            $"{room?.Name} · {(_examWeek ? "考试" : "日常")}自习周历");
    }

    internal static SchoolStudyDayOption WeekTile(DateOnly date, SchoolStudyDayMode mode, string source)
    {
        var description = DescribeDay(mode, date);
        if (mode.Windows.Length == 0)
        {
            var state = mode.Exception == "Skip" ? "停排" : source == "Disabled" ? "已关闭" : "无时段";
            return new(date, state, mode.Exception == "UseWeekday" ? "按周" + "一二三四五六日"[mode.Weekday - 1] : "", description);
        }
        var first = mode.Windows[0];
        if (mode.Windows.Length > 1)
            return new(date, $"{mode.Windows.Length} 个时段", mode.Exception == "Skip" ? "含跨夜" : $"首场 {first.Start:HH:mm}", description);
        string start = DateOnly.FromDateTime(first.Start) < date ? $"昨 {first.Start:HH:mm}" : $"{first.Start:HH:mm}";
        string end = DateOnly.FromDateTime(first.End) > date ? $"次日 {first.End:HH:mm}" : $"{first.End:HH:mm}";
        return new(date, start, end, description);
    }

    private void WeekModeClicked(object? sender, RoutedEventArgs args)
    {
        _examWeek = sender == StudyExamWeek;
        BindRoom(refreshWeek: true);
    }

    private void PickStudyRoom(object? sender, SelectionChangedEventArgs args)
    {
        if (_filling || StudyRoomPicker.SelectedItem is not SchoolStudyRoomRow row || ReferenceEquals(Room, row)) return;
        StudyRooms.SelectedItem = row;
        StudyRooms.ScrollIntoView(row);
    }

    private void BindRooms()
    {
        int index = _date.DayNumber - _week.DayNumber;
        var rows = _calendar?.Classes.Select(room =>
        {
            var day = room.Dates[index];
            return new SchoolStudyRoomRow(room, room.Name, SourceText(room.Source, room.LegacyNoise),
                "日常 · " + DescribeDay(day.Daily, day.Date), "考试 · " + DescribeDay(day.Exam, day.Date));
        }).ToArray() ?? [];
        _filling = true;
        StudyRooms.ItemsSource = rows;
        StudyRoomPicker.ItemsSource = rows;
        var match = rows.FirstOrDefault(row => row.Room.ClassId == _roomId);
        if (!_busy && _roomId is not null && match is null)
        {
            // A refresh must never silently retarget a class action.
            _compactDetail = false;
            ArrangeStudyWindow(force: true);
            if (rows.Length > 0) SchoolStudyStatus.Text = "原班级已不在当前列表中，请重新选择班级。";
        }
        StudyRooms.SelectedItem = _roomId is null ? rows.FirstOrDefault() : match;
        _filling = false;
        if (Room is { } selected) _roomId = selected.Room.ClassId;
        StudyDateSummary.Text = $"{_date:M 月 d 日} · {rows.Length} 个班";
        StudyGradeSummary.Text = rows.Length == 0 ? "" :
            $"沿用年级 {rows.Count(r => r.Room.Source == "Grade")}　独立 {rows.Count(r => r.Room.Source == "Class")}　关闭 {rows.Count(r => r.Room.Source == "Disabled")}";
        StudyRoomPicker.IsEnabled = rows.Length > 0;
        if (Room is { } current) StudyRooms.ScrollIntoView(current);
        BindRoom();
    }

    private void BindRoom(bool refreshWeek = false)
    {
        CancelRecordLookup();
        _filling = true;
        StudyRoomPicker.SelectedItem = Room;
        _filling = false;
        BindWeekTiles(refreshWeek);
        StudyRoomTitle.Text = Room?.Name ?? (_busy ? "正在读取班级…" : "请选择班级");
        StudyRoomSource.Text = Room?.Source ?? "";
        StudySelectedDate.Text = $"{_date:M 月 d 日} · {(_examWeek ? "考试" : "日常")}自习";
        StudyRoomDay.IsVisible = Room is not null;
        StudyDetailActions.IsVisible = Room is not null;
        StudyRoomDay.Text = Room is { } selected ? selected.Daily + "\n" + selected.Exam : "";
        if (_arranged) AnnounceDetail();
        UpdateControls();
    }

    private void UpdateControls()
    {
        bool hasRoom = !_busy && _child is null && Room is not null;
        SchoolStudyEditGrade.IsEnabled = !_busy && _child is null && _catalog?.TermId is not null && _gradeId is not null && _calendar is not null;
        StudyRoomOpenButton.IsEnabled = StudyEditClassButton.IsEnabled = StudySeatingButton.IsEnabled = StudyReportsButton.IsEnabled = hasRoom;
        StudyClassMonitoring.IsEnabled = StudyClassDisplay.IsEnabled = hasRoom;
        StudyClassRecords.IsEnabled = hasRoom && _recordLookup is null;
        SchoolStudyRefresh.IsEnabled = !_busy;
    }

    private async void GradeChanged(object? sender, SelectionChangedEventArgs args)
    {
        if (_filling || _client is null || SchoolStudyGrade.SelectedItem is not StudyTargetLabel grade) return;
        _gradeId = grade.Id;
        _roomId = null;
        _compactDetail = false;
        ArrangeStudyWindow(force: true);
        await LoadAsync();
    }

    private void DayChanged(object? sender, SelectionChangedEventArgs args)
    {
        if (_filling || StudyDays.SelectedItem is not SchoolStudyDayOption day) return;
        _date = day.Date;
        _filling = true;
        StudyJumpDate.SelectedDate = _date.ToDateTime(TimeOnly.MinValue);
        _filling = false;
        BindRooms();
    }

    private void RoomChanged(object? sender, SelectionChangedEventArgs args)
    {
        if (_filling || _client is null) return;
        if (Room is { } selected) _roomId = selected.Room.ClassId;
        BindRoom();
    }

    private async Task BrowseAsync(DateOnly date)
    {
        if (date < Earliest || date > Latest) { SchoolStudyStatus.Text = "请选择学校日历支持的 2000 至 9998 年日期。"; return; }
        _date = date;
        var week = Monday(date);
        bool changed = _week != week;
        _week = week;
        BindWeek();
        if (changed) await LoadAsync();
        else BindRooms();
    }

    private async void PriorWeek(object? sender, RoutedEventArgs args) => await BrowseAsync(_date.AddDays(-7));
    private async void NextWeek(object? sender, RoutedEventArgs args) => await BrowseAsync(_date.AddDays(7));
    private async void ThisWeek(object? sender, RoutedEventArgs args) => await BrowseAsync(SchoolToday());
    private async void JumpDateChanged(object? sender, SelectionChangedEventArgs args)
    {
        if (!_filling && _client is not null && StudyJumpDate.SelectedDate is { } date) await BrowseAsync(DateOnly.FromDateTime(date));
    }

    private async void EditGrade(object? sender, RoutedEventArgs args)
    {
        if (_gradeId is not null && SchoolStudyGrade.SelectedItem is StudyTargetLabel grade)
            await OpenEditor("GRADE", grade.Id, grade.Name, SchoolStudyEditGrade);
    }

    private async void EditClass(object? sender, RoutedEventArgs args)
    {
        if (Room is { } row) await OpenEditor("CLASS", row.Room.ClassId, row.Name, StudyEditClassButton);
    }

    private async void EditClassMonitoring(object? sender, RoutedEventArgs args)
    {
        if (Room is { } row && SchoolStudyGrade.SelectedItem is StudyTargetLabel grade)
            await OpenEditor("CLASS", row.Room.ClassId, row.Name, StudyClassMonitoring, true, grade);
    }

    private async void OpenClassDisplay(object? sender, RoutedEventArgs args)
    {
        if (_child is not null || _busy || Room is not { } row || _catalog?.TermId is not { } term) return;
        var window = new SchoolStudyDisplayView(_client, _school, _catalog, row.Room.ClassId, _date, row.Room.LegacyNoise);
        await OpenChild(window);
        if (_closed) return;
        if (window.Published) await LoadAsync(readCatalog: true);
        if (window.OpenSchedule && !_closed && _catalog?.TermId == term && Room?.Room.ClassId == row.Room.ClassId)
            await OpenEditor("CLASS", row.Room.ClassId, row.Name, StudyClassDisplay);
        RestoreStudyAction(StudyClassDisplay, row.Room.ClassId);
    }

    private async Task OpenEditor(string type, string id, string name, Control returnTo, bool monitoring = false,
        StudyTargetLabel? grade = null)
    {
        if (_child is not null || _busy || _catalog is not { } catalog) return;
        var originClass = returnTo == SchoolStudyEditGrade ? null : Room?.Room.ClassId;
        var editor = new SchoolStudyEditView(_client, _school, catalog, type, id, name, _date, monitoring, grade is not null);
        if (_examWeek && !monitoring) editor.StudyScheduleMode.SelectedIndex = 1;
        await OpenChild(editor);
        if (_closed) return;
        if (editor.OpenOriginalEditor && _catalog?.TermId == catalog.TermId)
        {
            await OpenEditor(type, id, name, returnTo, !monitoring, grade ??
                (type == "CLASS" ? SchoolStudyGrade.SelectedItem as StudyTargetLabel : null));
            return;
        }
        if (editor.OpenGradeMonitoring && grade is not null && _catalog?.TermId == catalog.TermId && _gradeId == grade.Id)
        {
            await OpenEditor("GRADE", grade.Id, grade.Name, returnTo, true);
            return;
        }
        if (editor.Published) await LoadAsync(readCatalog: true);
        RestoreStudyAction(returnTo, originClass);
    }

    private async void OpenSeating(object? sender, RoutedEventArgs args)
    {
        if (_child is not null || _busy || Room is not { } row || _catalog?.TermId is not { } term) return;
        var window = new SchoolStudySeatingView(_client, _school.Name, row.Name, new(_school.Id, term, row.Room.ClassId));
        await OpenChild(window);
        RestoreStudyAction(StudySeatingButton, row.Room.ClassId);
    }

    private async void OpenReports(object? sender, RoutedEventArgs args)
    {
        if (_child is not null || _busy || Room is not { } row || _catalog?.TermId is not { } term) return;
        var scope = new StudyEvidenceScope(_school.Id, term, row.Room.ClassId);
        await OpenChild(new StudySessionView(_client, scope, _school.Name, row.Name, _date));
        RestoreStudyAction(StudyReportsButton, row.Room.ClassId);
    }

    private void CancelRecordLookup()
    {
        if (_recordLookup is not { } lookup) return;
        _recordLookup = null;
        lookup.Cancel();
        UpdateControls();
    }

    private async void OpenClassRecords(object? sender, RoutedEventArgs args)
    {
        if (_closed || !IsEffectivelyVisible || _recordLookup is not null || _child is not null ||
            _busy || Room is not { } row || _catalog?.TermId is not { } term) return;
        SchoolStudyStatus.Text = "";
        using var lookup = _recordLookup = CancellationTokenSource.CreateLinkedTokenSource(_lifetime.Token);
        UpdateControls();
        var scope = new StudyEvidenceScope(_school.Id, term, row.Room.ClassId);
        var date = _date;
        IReadOnlyDictionary<string, string>? devices = null;
        try
        {
            var seating = await _client.ReadSchoolSeatingAsync(scope, lookup.Token);
            devices = seating.Bindings.Where(binding => binding.DeviceId is not null).GroupBy(binding => binding.DeviceId!)
                .ToDictionary(group => group.Key, group => group.First().Name);
        }
        catch (ConsoleApiException error)
        {
            if (lookup.IsCancellationRequested) return;
            // Names are optional. The records endpoint checks its own permissions.
            if (error.StatusCode is 401 or 403 || error.Code == "SCHOOL_ADMIN_REQUIRED")
            {
                SchoolStudyStatus.Text = error.Message;
                if (error.StatusCode == 401 || error.Code == "SCHOOL_ADMIN_REQUIRED") ScopeUnavailable?.Invoke(error);
                return;
            }
        }
        catch (OperationCanceledException) { return; }
        finally
        {
            if (_recordLookup == lookup)
            {
                _recordLookup = null;
                if (!_closed) UpdateControls();
            }
        }
        if (lookup.IsCancellationRequested || _closed || !IsEffectivelyVisible || _child is not null || Room?.Room.ClassId != scope.ClassId || _catalog?.TermId != term || _date != date) return;
        if (TopLevel.GetTopLevel(this) is not MainWindow shell) return;
        var page = new StudyRecordsPage(_client, scope, _school.Name, row.Name, date, null, devices, returnLabel: "返回自习安排");
        _child = page;
        UpdateControls();
        try { await shell.ShowStudyRecordsAsync(page); }
        finally { _child = null; if (!_closed) UpdateControls(); }
        RestoreStudyAction(StudyClassRecords, row.Room.ClassId);
    }

    private async Task OpenChild(SchoolWorkspacePage page)
    {
        if (_closed || !IsEffectivelyVisible || TopLevel.GetTopLevel(this) is not MainWindow owner) return;
        CancelRecordLookup();
        _child = page;
        UpdateControls();
        page.SessionExpired = ScopeUnavailable;
        try { await page.ShowInShellAsync(owner); }
        finally { _child = null; if (!_closed) UpdateControls(); }
    }

    private async void RefreshStudy(object? sender, RoutedEventArgs args) => await LoadAsync(readCatalog: true);
    private void CloseStudy(object? sender, RoutedEventArgs args) => CloseRequested?.Invoke();

    internal static string SourceText(string source, bool legacy = false) => source switch
    {
        "Grade" => "继承年级", "Class" => "本班独立安排", "Disabled" => "已关闭",
        _ when legacy => "沿用旧定时噪音安排", _ => "暂无学校自习策略"
    };

    internal static string WindowsText(IEnumerable<StudyWindow> windows) => string.Join("、", windows.Select(span =>
        span.Start.Date == span.End.Date ? $"{span.Start:HH:mm}–{span.End:HH:mm}" : $"{span.Start:M/d HH:mm}–{span.End:M/d HH:mm}"));

    private static string DescribeDay(SchoolStudyDayMode mode, DateOnly date)
    {
        string caption = mode.Exception switch
        {
            "UseWeekday" => "按周" + "一二三四五六日"[mode.Weekday - 1] + "安排 · ",
            "Skip" when mode.Windows.Length > 0 => "当天停排，保留前日跨夜场次 · ",
            "Skip" => "当天停排",
            _ => ""
        };
        if (mode.Exception == "Skip" && mode.Windows.Length == 0) return caption;
        return caption + (mode.Windows.Length == 0 ? "无时段" : WindowsText(mode.Windows));
    }
}
