using Avalonia;
using Avalonia.Automation;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Interactivity;
using Avalonia.Layout;
using Avalonia.Media;
using Avalonia.Threading;
using NPEduConsole.Core;

namespace NPEduConsole.App;

/// <summary>Read the active term, then one grade. Editing stays in the existing academic pages.</summary>
public sealed partial class GradeStaffingView : UserControl
{
    internal enum Target { Room, Head, Subject, Group }
    internal sealed record Cell(Target Kind, string Room, string? Subject, string Label, string Detail, bool Vacant = false, bool Verify = false);
    private sealed record Row(Cell Room, Cell? Head, Dictionary<string, Cell> Subjects)
    {
        public bool Verify => Head is null || Head.Verify || Subjects.Values.Any(cell => cell.Verify);
        public bool Missing => Head?.Vacant == true || Subjects.Values.Any(cell => cell.Vacant);
    }

    internal bool SupportsTeachingBatches { get; private set; }
    private readonly ConsoleClient _client = null!;
    private readonly School _school = null!;
    private readonly CancellationTokenSource _lifetime = new();
    private bool _busy, _ended;
    private string? _term;
    private GradePlanLabel[] _subjects = [];
    private Row[] _rows = [];
    private int _start, _capacity = 1;
    private static int PageStart(int start, int capacity, int count) =>
        Math.Min(start / capacity, Math.Max(0, count - 1) / capacity) * capacity;
    private GradePlanLabel? Grade => MatrixGrade.SelectedItem as GradePlanLabel;
    internal Action? CloseRequested { get; init; }
    internal Action<ConsoleApiException>? AccessLost { get; init; }
    internal Func<Cell, string, string, Task>? OpenItem { get; init; }

    public GradeStaffingView()
    {
        InitializeComponent();
        MatrixRows.SizeChanged += (_, e) =>
        {
            if (e.NewSize.Width > 0)
                MatrixHeader.Margin = new Thickness(0, 7, Math.Max(0, MatrixScroll.Bounds.Width - e.NewSize.Width), 7);
        };
        MatrixHeader.SizeChanged += (_, e) =>
        {
            int next = Math.Max(1, (int)((e.NewSize.Width - 230) / 88));
            if (_capacity == next) return;
            _capacity = next;
            _start = PageStart(_start, next, _subjects.Length);
            Render();
        };
    }

    internal GradeStaffingView(ConsoleClient client, School school) : this()
    {
        _client = client;
        _school = school;
        _basket = TeachingBasket.For(client, school.Id);
        UpdateBatchButton();
    }

    internal void End()
    {
        _ended = true;
        _lifetime.Cancel();
        _lifetime.Dispose();
    }

    private void Back(object? sender, RoutedEventArgs e) => CloseRequested?.Invoke();
    private async void Refresh(object? sender, RoutedEventArgs e) => await LoadAsync(Grade?.Id, reloadGrades: true);
    private async void ChangeGrade(object? sender, SelectionChangedEventArgs e)
    {
        if (_busy || Grade is null) return;
        _start = 0;
        MatrixScroll.Offset = default;
        await LoadAsync(Grade.Id);
    }

    internal async Task LoadAsync(string? preferred, bool reloadGrades = false, Cell? restore = null)
    {
        if (_busy || _ended) return;
        _busy = MatrixProgress.IsVisible = true;
        BatchOpen.IsEnabled = MatrixGrade.IsEnabled = MatrixRefresh.IsEnabled = MatrixMissing.IsEnabled = false;
        var offset = MatrixScroll.Offset;
        var ct = _lifetime.Token;
        _rows = [];
        _subjects = [];
        Render();
        MatrixScope.Text = _school.Name;
        MatrixNotice.Text = "正在读取年级任课安排…";
        try
        {
            if (reloadGrades || _term is null)
            {
                var current = await _client.GetGradePlanAsync(_school.Id, null, null, null, ct);
                if (_ended) return;
                if (_term != current.TermId) _start = 0;
                _term = current.TermId;
                MatrixGrade.ItemsSource = current.Grades;
                MatrixGrade.SelectedItem = current.Grades.FirstOrDefault(g => g.Id == preferred) ?? current.Grades.FirstOrDefault();
            }
            if (_term is not { } term || Grade is not { } grade)
            {
                MatrixNotice.Text = _term is null ? "尚未启用学期。请在全校教务中查看学期管理。" : "本学期尚未设置年级。";
                return;
            }

            var plan = await _client.GetGradePlanAsync(_school.Id, term, grade.Id, null, ct, specifiedTerm: true);
            if (_ended) return;
            if (plan.ActiveTerm?.Id != term || plan.Term?.Status != "ACTIVE")
            {
                InvalidateTerm();
                return;
            }

            TeacherAllocationCatalog? staff = null;
            try
            {
                staff = await _client.GetTeacherAllocationAsync(_school.Id, term, grade.Id, false, ct);
                if (_ended) return;
                if (!staff.Terms.Any(item => item.Id == term && item.Status == "ACTIVE"))
                {
                    InvalidateTerm();
                    return;
                }
            }
            catch (ConsoleApiException error) when (error.StatusCode is 404 or 426)
            {
                // Older services can have grade plans without a duties directory.
            }
            if (_ended) return;
            _subjects = plan.Subjects;
            var subjectIds = plan.Subjects.Select(item => item.Id).ToHashSet();
            _rows = plan.Classes.Select(room => BuildRow(room, staff, subjectIds)).ToArray();
            _start = PageStart(_start, _capacity, _subjects.Length);
            TermLabel = plan.Term.Name;
            SupportsTeachingBatches = plan.SupportsTeachingBatches;
            MatrixScope.Text = $"{_school.Name}  ·  {plan.Term.Name}  ·  {_rows.Length} 个行政班" +
                (SupportsTeachingBatches ? "" : "  ·  任课按班保存");
            ToolTip.SetTip(MatrixScope, MatrixScope.Text);
            MatrixMissing.IsEnabled = _rows.Length > 0;
            if (restore?.Subject is { } subject)
            {
                int index = Array.FindIndex(_subjects, item => item.Id == subject);
                if (index >= 0) _start = PageStart(index, _capacity, _subjects.Length);
            }
            if (_rows.Length == 0) MatrixNotice.Text = "本年级暂无启用的行政班。";
            Render(restore, offset);
        }
        catch (OperationCanceledException) when (ct.IsCancellationRequested) { }
        catch (ConsoleApiException error) when (error.StatusCode is 401 or 403)
        {
            if (!_ended) AccessLost?.Invoke(error);
        }
        catch (ConsoleApiException error) when (error.StatusCode == 409)
        {
            if (!_ended) InvalidateTerm();
        }
        catch (Exception error) when (error is ConsoleApiException or HttpRequestException or OperationCanceledException or System.Text.Json.JsonException)
        {
            if (!_ended) MatrixNotice.Text = error is ConsoleApiException { StatusCode: 404 or 426 }
                ? "当前服务器不支持年级任课表。可返回班级目录，按班分配任课。"
                : "无法核对本年级的任课安排，请刷新后重试。";
        }
        finally
        {
            _busy = MatrixProgress.IsVisible = false;
            MatrixGrade.IsEnabled = _term is not null;
            UpdateBatchButton();
            MatrixRefresh.IsEnabled = true;
        }
    }

    private void InvalidateTerm()
    {
        _term = null;
        MatrixGrade.ItemsSource = null;
        MatrixNotice.Text = "学期或年级已变化，请刷新后重新选择。";
    }

    private static Row BuildRow(GradePlanClass room, TeacherAllocationCatalog? staff, HashSet<string> subjectIds)
    {
        var title = new Cell(Target.Room, room.Id, null, room.Name, $"{room.Name} · {room.Code}");
        Cell? head = null;
        if (staff is not null && staff.Workspaces.Any(item => !item.IsGroup && item.Id == room.Id))
        {
            var heads = staff.Duties.Where(d => d.Type == "CLASS" && d.TargetId == room.Id && d.Position == "HEAD_TEACHER")
                .Select(d => staff.Accounts.FirstOrDefault(a => a.Id == d.AccountId)).ToArray();
            string label = heads.Length == 0 ? "待安排" : string.Join("、", heads.Select(account =>
                account is null ? "待核对" : account.Name + (account.Disabled ? "（已停用）" : "")));
            head = new(Target.Head, room.Id, null, label, label, heads.Length == 0,
                heads.Length > 1 || heads.Any(account => account is null || account.Disabled));
        }
        var cells = new Dictionary<string, Cell>();
        foreach (var rule in room.Rules)
        {
            if (!subjectIds.Contains(rule.SubjectId)) continue;
            if (rule.Mode == "COURSE_GROUP")
            {
                cells[rule.SubjectId] = new(Target.Group, room.Id, rule.SubjectId, "走班", "查看年级教学安排");
                continue;
            }
            if (rule.Mode != "ADMIN_CLASS") continue;
            var assignments = room.Assignments.Where(a => a.SubjectId == rule.SubjectId && a.IsActive)
                .OrderByDescending(a => a.Position == "PRIMARY").ToArray();
            string label = assignments.Length == 0 ? "待安排" : assignments[0].TeacherName +
                (assignments[0].LocalDisabled == true ? "（已停用）" : "") +
                (assignments.Length > 1 ? $" +{assignments.Length - 1}" : "");
            cells[rule.SubjectId] = new(Target.Subject, room.Id, rule.SubjectId, label,
                assignments.Length == 0 ? "待安排" : string.Join("、", assignments.Select(a => a.ToString())), assignments.Length == 0,
                assignments.Length != 0 && (assignments.Count(a => a.Position == "PRIMARY") != 1 || assignments.Any(a => a.LocalDisabled == true)));
        }
        return new(title, head, cells);
    }

    private void ChangeFilter(object? sender, RoutedEventArgs e)
    {
        MatrixScroll.Offset = default;
        if (MatrixMissing.IsChecked == true)
        {
            int first = Array.FindIndex(_subjects, s => _rows.Any(row => row.Subjects.GetValueOrDefault(s.Id)?.Vacant == true));
            if (first >= 0) _start = PageStart(first, _capacity, _subjects.Length);
        }
        Render();
    }

    private void Page(object? sender, RoutedEventArgs e)
    {
        _start = sender == MatrixNext ? _start + _capacity : Math.Max(0, _start - _capacity);
        Render();
    }

    private void Render(Cell? restore = null, Vector offset = default)
    {
        MatrixRows.Children.Clear();
        MatrixHeader.Children.Clear();
        MatrixNext.IsVisible = MatrixPrevious.IsVisible = MatrixPage.IsVisible = _subjects.Length > _capacity;
        MatrixKey.Text = "";
        if (_rows.Length == 0)
        {
            return;
        }
        var shown = _subjects.Skip(_start).Take(_capacity).ToArray();
        MatrixPrevious.IsEnabled = _start > 0;
        MatrixNext.IsEnabled = _start + shown.Length < _subjects.Length;
        MatrixPage.Text = $"{_start + 1}–{_start + shown.Length} / {_subjects.Length} 科";
        var rows = _rows.Where(row => MatrixMissing.IsChecked != true || row.Missing).ToArray();
        int review = _rows.Count(row => row.Verify);
        MatrixNotice.Text = (rows.Length == 0 ? "当前筛选下没有班级。" : $"显示 {rows.Length} 个班  ·  {_rows.Count(row => row.Missing)} 个班有待安排岗位") +
            (review == 0 ? "" : $"  ·  {review} 个班有岗位待核对");
        if (MatrixMissing.IsChecked == true && shown.Length < _subjects.Length)
        {
            int other = _subjects.Except(shown).Count(s => rows.Any(row => row.Subjects.GetValueOrDefault(s.Id)?.Vacant == true));
            if (other > 0) MatrixNotice.Text += $"  ·  其他页还有 {other} 科待安排";
        }
        MatrixKey.Text = "待安排 · 缺班主任或随班任课教师      走班 · 查看年级安排      — · 未开设";
        int slots = Math.Min(_capacity, _subjects.Length);
        string columns = "128,102" + string.Concat(Enumerable.Repeat(",*", slots));
        MatrixHeader.ColumnDefinitions = new(columns);
        AddText(MatrixHeader, 0, "班级");
        AddText(MatrixHeader, 1, "班主任");
        for (int i = 0; i < shown.Length; i++) AddText(MatrixHeader, i + 2, shown[i].Name);
        Button? focus = null;
        foreach (var row in rows)
        {
            var grid = new Grid { ColumnDefinitions = new(columns) };
            void Add(int column, Cell? cell, string heading)
            {
                if (cell is null) { AddText(grid, column, column == 1 ? "待核对" : "—"); return; }
                var button = new Button { Content = new TextBlock { Text = cell.Label, MaxLines = 1,
                    TextTrimming = TextTrimming.CharacterEllipsis }, Tag = cell, Classes = { "assignment" } };
                button.Classes.Set("vacant", cell.Vacant);
                button.Classes.Set("room", cell.Kind == Target.Room);
                button.Classes.Set("verify", cell.Verify);
                AutomationProperties.SetAutomationId(button, $"Staffing-{cell.Kind}-{cell.Room}-{cell.Subject}");
                string tip = cell.Kind == Target.Room ? row.Room.Detail :
                    $"{row.Room.Detail} · {heading} · {cell.Detail}" + (cell.Verify ? " · 请核对岗位和账号状态" : "");
                if (cell.Kind == Target.Subject && _basket?.Find(_term, cell.Room, cell.Subject) is { } staged)
                {
                    button.Classes.Set("staged", true);
                    ((TextBlock)button.Content!).Text = $"草稿 · {staged.Short}";
                    tip += $" · 草稿：{staged.Summary}";
                }
                AutomationProperties.SetName(button, tip);
                ToolTip.SetTip(button, tip);
                button.Click += Open;
                Grid.SetColumn(button, column);
                grid.Children.Add(button);
                if (restore is not null && restore.Room == cell.Room && restore.Subject == cell.Subject && restore.Kind == cell.Kind)
                    focus = button;
            }
            Add(0, row.Room, "查看班级");
            Add(1, row.Head, "班主任");
            for (int i = 0; i < shown.Length; i++) Add(i + 2, row.Subjects.GetValueOrDefault(shown[i].Id), shown[i].Name);
            var line = new Border { Child = grid, BorderThickness = new Thickness(0, 0, 0, 1) };
            line.Bind(Border.BorderBrushProperty, line.GetResourceObservable("LineBrush"));
            MatrixRows.Children.Add(line);
        }
        if (restore is not null) Dispatcher.UIThread.Post(() =>
        {
            if (_ended || _busy || !IsEffectivelyVisible) return;
            MatrixScroll.Offset = offset;
            if (focus is not null && focus.IsEffectivelyVisible) { focus.BringIntoView(); focus.Focus(NavigationMethod.Tab); }
            else MatrixMissing.Focus(NavigationMethod.Tab);
        }, DispatcherPriority.Loaded);
    }

    private static void AddText(Grid grid, int column, string text)
    {
        var label = new TextBlock { Text = text, FontSize = ConsoleType.Secondary, Classes = { "muted" },
            TextAlignment = TextAlignment.Center, TextTrimming = TextTrimming.CharacterEllipsis,
            MaxLines = 1, VerticalAlignment = VerticalAlignment.Center };
        ToolTip.SetTip(label, text);
        Grid.SetColumn(label, column);
        grid.Children.Add(label);
    }

    private async void Open(object? sender, RoutedEventArgs e)
    {
        if (_ended || _busy || sender is not Button { Tag: Cell cell } || _term is null || Grade is not { } grade ||
            OpenItem is not { } open) return;
        if (cell.Kind == Target.Subject && _basket.Pending is not null)
        {
            OpenBatch(this, e);
            return;
        }
        if (cell.Kind == Target.Room)
        {
            _busy = true;
            BatchOpen.IsEnabled = MatrixGrade.IsEnabled = MatrixRefresh.IsEnabled = MatrixMissing.IsEnabled = false;
            try { await open(cell, _term, grade.Id); }
            finally
            {
                _busy = false;
                BatchOpen.IsEnabled = MatrixGrade.IsEnabled = MatrixRefresh.IsEnabled = MatrixMissing.IsEnabled = true;
            }
            return;
        }
        await open(cell, _term, grade.Id);
        if (_ended || !IsEffectivelyVisible) return;
        if (_basket.ReviewOnReturn)
        {
            _basket.ReviewOnReturn = false;
            UpdateBatchButton();
            OpenBatch(this, e);
        }
        else await LoadAsync(grade.Id, restore: cell);
    }
}
