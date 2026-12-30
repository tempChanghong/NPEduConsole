using Avalonia;
using Avalonia.Automation;
using Avalonia.Controls;
using Avalonia.Controls.Templates;
using Avalonia.Interactivity;
using Avalonia.Media;
using NPEduConsole.Core;

namespace NPEduConsole.App;

public sealed partial class SchoolOverviewView
{
    private const int PageSize = 9;
    private int _roomPage;
    private string? _dashboardTerm;
    private GradeKey? _grade;
    private bool _settingGrades;
    private sealed record GradeKey(string? Id, string? Fallback)
    {
        public static GradeKey For(Classroom room) => string.IsNullOrWhiteSpace(room.GradeId)
            ? new(null, room.GradeName) : new(room.GradeId, null);
    }
    private sealed record GradeChoice(GradeKey? Key, string Caption)
    {
        public override string ToString() => Caption;
    }

    private void ConfigureDashboard()
    {
        SizeChanged += (_, _) => LayoutDashboard();
        OverviewClassLinks.ItemTemplate = new FuncDataTemplate<Classroom>((room, _) => RoomButton(room!));
    }

    private void LayoutDashboard()
    {
        bool tight = Bounds.Width < 885;
        bool split = !tight && CampusPanel.IsVisible && OverviewQueue.IsVisible;
        OverviewMetrics.Classes.Set("tight", tight);
        if (_termId is null) OverviewContent.Margin = tight ? new Thickness(16, 12) : new Thickness(25, 18);
        OverviewContent.Spacing = tight ? 8 : 12;
        OverviewBody.ColumnDefinitions[1].Width = split ? new GridLength(0.79, GridUnitType.Star) : new GridLength(0);
        OverviewBody.ColumnSpacing = split ? 14 : 0;
        OverviewBody.RowSpacing = !split && CampusPanel.IsVisible && OverviewQueue.IsVisible ? 12 : 0;
        Grid.SetColumn(OverviewQueue, split ? 1 : 0);
        Grid.SetRow(CampusPanel, !split && OverviewQueue.IsVisible ? 1 : 0);
        OverviewTasksList.MaxHeight = split ? 428 : CampusPanel.IsVisible ? 275 : 420;
        CampusArt.IsVisible = Bounds.Width >= 1010 || (tight && Bounds.Width >= 600);
    }

    private void RenderDashboard(SchoolOverview overview)
    {
        var counts = overview.Counts;
        var metrics = overview.Metrics;
        bool current = _termId is null && !overview.Scoped;
        bool hasTerm = overview.Term is not null;
        if (_dashboardTerm != overview.Term?.Id)
        {
            _dashboardTerm = overview.Term?.Id;
            _grade = null;
            _roomPage = 0;
        }
        OverviewDirectories.IsVisible = current && hasTerm;
        CampusPanel.IsVisible = current && hasTerm;
        DiagnosticSummary.IsVisible = !current && hasTerm;
        int logins = overview.Screens.Count(screen => screen.LoginEvidence.State == "LOGIN_RECORDED");
        DiagnosticSummary.Text = DiagnosticSummary.IsVisible
            ? $"{counts.Grades} 个年级  ·  {counts.AdministrativeClasses} 个行政班  ·  {counts.Screens} 台大屏" +
              (metrics is null ? "" : $"  ·  任课教师 {metrics.Teachers} 人  ·  走班 {metrics.CourseGroups} 个  ·  班笺有登录记录 {logins} 台")
            : null;
        if (!CampusPanel.IsVisible) return;

        int missing = overview.Tasks.Count(task => task.Code is "ADMIN_CLASS_SUBJECT_WITHOUT_TEACHER" or "COURSE_GROUP_WITHOUT_TEACHER");
        int pending = overview.Screens.Count(screen => screen.Native.State == "AWAITING_PAIRING");
        int awaiting = overview.Screens.Count(screen => screen.Native.State == "AWAITING_REPORT");
        ClassesValue.Text = counts.AdministrativeClasses.ToString();
        ClassesNote.Text = $"{counts.Grades} 个年级" + (metrics is null ? "" : $" · {metrics.CourseGroups} 个走班教学班");
        TeachersValue.Text = metrics?.Teachers.ToString() ?? "—";
        TeachersNote.Text = missing > 0 ? $"{missing} 项待分配" : metrics is null ? "暂无教师统计" : "本学期任课";
        ScreensValue.Text = counts.Screens.ToString();
        ScreensNote.Text = (pending, awaiting) switch
        {
            (0, 0) => "本学期登记",
            (0, _) => $"{awaiting} 台待上报",
            (_, 0) => $"{pending} 台待配对",
            _ => $"{pending} 台待配对 · {awaiting} 台待上报"
        };
        DutyValue.Text = counts.Screens == 0 ? "—" : $"{logins} / {counts.Screens}";
        DutyNote.Text = "仅统计登录记录";

        EvidencePanel.IsVisible = overview.Screens.Count > 0;
        EvidenceRows.Children.Clear();
        AddEvidence("班笺", overview.Screens.Select(screen => screen.LoginEvidence), "有登录记录", "已绑定", "AccentBrush", login: true);
        AddEvidence("NPEduTools", overview.Screens.Select(screen => screen.Native), "已上报", "待配对或上报", "TeachingBrush");
        RenderClassLinks();
    }

    // Each channel counts its own observations. Missing records are never classified as offline.
    private void AddEvidence(string label, IEnumerable<SchoolScreenObservation> source, string ok, string pending, string color, bool login = false)
    {
        var evidence = source.Select(item => new DeviceEvidence(item));
        var groups = evidence.GroupBy(item => login ? item.State switch
            { "LOGIN_RECORDED" => 0, "BOUND" => 2, "CONFIGURED" => 3, "NOT_CONFIGURED" => 5, _ => 4 } : item.Confirmed ? 0 : item.Attention ? 1 : item.Pending ? 2 : item.State == "NOT_APPLICABLE" ? 3 : 4)
            .OrderBy(group => group.Key);
        string[] names = [ok, "异常", pending, login ? "已配账号" : "无接入记录", "待核对", "未配账号"];
        string[] brushes = [color, "ErrorBrush", login ? "MutedBrush" : "WarningBrush", "LineBrush", "MutedBrush", "LineBrush"];
        var bar = new Grid { Height = 7, ColumnSpacing = 3 };
        var details = new List<string>();
        foreach (var group in groups)
        {
            details.Add($"{names[group.Key]} {group.Count()}");
            var segment = new Border { CornerRadius = new CornerRadius(3) };
            segment.Bind(Border.BackgroundProperty, segment.GetResourceObservable(brushes[group.Key]));
            Grid.SetColumn(segment, bar.ColumnDefinitions.Count);
            bar.ColumnDefinitions.Add(new ColumnDefinition(group.Count(), GridUnitType.Star));
            bar.Children.Add(segment);
        }
        var header = new WrapPanel { ItemSpacing = 12, LineSpacing = 4 };
        header.Children.Add(new TextBlock { Text = label, Classes = { "label" }, FontSize = ConsoleType.CompactBody });
        header.Children.Add(new TextBlock { Text = string.Join("  ·  ", details), FontSize = ConsoleType.Secondary,
            Classes = { "muted" }, VerticalAlignment = Avalonia.Layout.VerticalAlignment.Center });
        EvidenceRows.Children.Add(new StackPanel { Spacing = 8, Children = { header, bar } });
    }

    private void RenderClassLinks()
    {
        if (_snapshot is not { Term: { } term, Scoped: false } snapshot || _termId is not null) return;
        var rooms = _classLinks.Where(room => room.IsActive && room.TermId == term.Id).ToArray();
        var grades = rooms.GroupBy(GradeKey.For)
            .Select(group => (Key: group.Key, Name: group.First().GradeName ?? "未分年级")).ToArray();
        var choices = grades.Select(grade => new GradeChoice(grade.Key,
            grades.Count(g => g.Name == grade.Name) > 1 ? $"{grade.Name} · {grade.Key.Id ?? "无编号"}" : grade.Name)).ToList();
        if (rooms.Length > 0 && !choices.Any(item => item.Key == _grade)) _grade = null;
        choices.Insert(0, new GradeChoice(null, "全部年级"));
        int index = Math.Max(0, choices.FindIndex(item => item.Key == _grade));
        _settingGrades = true;
        try
        {
            if (!GradeScope.Items.Cast<GradeChoice>().SequenceEqual(choices)) GradeScope.ItemsSource = choices;
            GradeScope.SelectedIndex = index;
        }
        finally { _settingGrades = false; }
        GradeScope.IsVisible = grades.Length > 1;
        if (_grade is not null) rooms = rooms.Where(room => GradeKey.For(room) == _grade).ToArray();
        if (rooms.Length > 0) _roomPage = Math.Clamp(_roomPage, 0, Math.Max(0, (rooms.Length - 1) / PageSize));
        var visible = rooms.Skip(_roomPage * PageSize).Take(PageSize).ToArray();
        OverviewClassLinks.ItemsSource = visible;
        OverviewClassSummary.Text = "班级分布";
        NoClassLinks.IsVisible = rooms.Length == 0;
        NoClassLinks.Text = snapshot.Counts.AdministrativeClasses == 0 ? "本学期尚未开班。" : "当前目录暂无可用班级，请在全部班级中核对。";
        var roomIds = rooms.Select(room => room.Id).ToHashSet();
        GradeSummary.Text = rooms.Length > PageSize
            ? $"第 {_roomPage * PageSize + 1}–{_roomPage * PageSize + visible.Length} 个班 · 共 {rooms.Length} 个"
            : $"{rooms.Length} 个班级  ·  {snapshot.Screens.Count(screen => roomIds.Contains(screen.ClassId))} 台大屏";
        PreviousRooms.IsVisible = NextRooms.IsVisible = rooms.Length > PageSize;
        PreviousRooms.IsEnabled = _roomPage > 0;
        NextRooms.IsEnabled = (_roomPage + 1) * PageSize < rooms.Length;
    }

    private Button RoomButton(Classroom room)
    {
        var tasks = _snapshot?.Tasks.Where(task => task.ClassId == room.Id).ToArray() ?? [];
        int screenCount = _snapshot?.Screens.Count(screen => screen.ClassId == room.Id) ?? 0;
        bool error = tasks.Any(task => task.Severity == "ERROR");
        string label = tasks.Length > 0 ? $"{tasks.Length} 项待办" : $"{screenCount} 台大屏";
        string code = string.IsNullOrWhiteSpace(room.Code) ? room.Id : room.Code;
        var caption = _classLinks.Any(other => other.Id != room.Id && other.TermId == room.TermId && other.Name == room.Name)
            ? $"{room.Name} · {code}" : room.Name;
        var button = new Button
        {
            Tag = room, Classes = { "room-link" },
            Content = new StackPanel { Spacing = 2, Children =
            {
                new TextBlock { Text = caption, Classes = { "label" }, FontSize = ConsoleType.CompactBody,
                    MaxLines = 1, TextTrimming = TextTrimming.CharacterEllipsis },
                new TextBlock { Text = label, Classes = { "muted" }, FontSize = ConsoleType.Caption }
            }}
        };
        button.Classes.Set("error", error);
        button.Classes.Set("pending", !error && tasks.Any(task => task.Severity == "WARNING"));
        button.Click += ClassClicked;
        AutomationProperties.SetName(button, $"{caption}，{label}");
        ToolTip.SetTip(button, $"{room.Name} · {code} · {screenCount} 台大屏");
        return button;
    }

    private void GradeChanged(object? sender, SelectionChangedEventArgs args)
    {
        if (_settingGrades) return;
        _grade = (GradeScope.SelectedItem as GradeChoice)?.Key;
        _roomPage = 0;
        RenderClassLinks();
    }

    private void PageRooms(object? sender, RoutedEventArgs args)
    {
        _roomPage += sender == NextRooms ? 1 : -1;
        RenderClassLinks();
        if (sender is Button { IsEnabled: false })
            (sender == NextRooms ? PreviousRooms : NextRooms).Focus(Avalonia.Input.NavigationMethod.Tab);
    }
}
