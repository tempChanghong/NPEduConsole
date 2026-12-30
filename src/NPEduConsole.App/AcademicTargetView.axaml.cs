using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Interactivity;
using Avalonia.VisualTree;
using NPEduConsole.Core;

namespace NPEduConsole.App;

internal enum AcademicTargetKind { Teaching, ClassStaff, GradeStaff }
public sealed record AcademicTarget(string Id, string Name, string? Grade, string? Code, string? GradeId = null)
{
    public string Context => string.Join(" · ", new[] { Grade, Code }.Where(value => !string.IsNullOrWhiteSpace(value)));
}

public sealed partial class AcademicTargetView : UserControl
{
    private readonly ConsoleClient _client = null!;
    private readonly School _school = null!;
    private readonly CancellationTokenSource _lifetime = new();
    private AcademicTargetKind _kind;
    private ClassCreationContext? _context;
    private AcademicTarget[] _rows = [];
    private sealed record GradeChoice(string? Id, string Name)
    {
        public override string ToString() => Name;
    }

    private bool _loading, _ended;

    public AcademicTargetView() => InitializeComponent();

    internal AcademicTargetView(ConsoleClient client, School school, AcademicTargetKind kind) : this()
    {
        _client = client;
        _school = school;
        _kind = kind;
        RoleTabs.IsVisible = kind != AcademicTargetKind.Teaching;
        TargetHeading.Text = RoleTabs.IsVisible ? "岗位安排" : "按班分配任课";
    }

    internal Action? CloseRequested { get; set; }
    internal Action<ConsoleApiException>? AccessLost { get; init; }
    internal Func<AcademicTargetKind, string, string?, AcademicTarget, Task>? OpenTarget { get; init; }

    internal async Task LoadAsync()
    {
        if (_loading || _ended) return;
        _loading = true;
        TargetGrade.IsEnabled = TargetClear.IsEnabled = TargetSearch.IsEnabled = TargetRefresh.IsEnabled = RoleTabs.IsEnabled = false;
        bool grade = _kind == AcademicTargetKind.GradeStaff;
        ClassStaffTab.Classes.Set("accent", !grade);
        GradeStaffTab.Classes.Set("accent", grade);
        TargetOpen.Content = _kind switch
        {
            AcademicTargetKind.Teaching => "分配任课",
            AcademicTargetKind.GradeStaff => "安排年级组长",
            _ => "安排班主任"
        };
        TargetSearch.PlaceholderText = grade ? "查找年级或编号" : "查找班级、年级或编号";
        TargetScope.Text = _school.Name;
        TargetGrade.IsVisible = !grade;
        var gradeId = grade ? null : (TargetGrade.SelectedItem as GradeChoice)?.Id;
        var selectedId = TargetRows.SelectedItem is AcademicTarget previous && _context is not null ? previous.Id : null;
        var priorTerm = _context?.TermId;
        _context = null;
        _rows = [];
        TargetRows.ItemsSource = null;
        TargetMessage.Text = "正在读取当前学期…";
        try
        {
            var ct = _lifetime.Token;
            var context = await _client.GetClassCreationContextAsync(_school.Id, ct);
            if (_ended) return;
            if (context.TermId is not { } term)
            {
                TargetMessage.Text = "学校还没有启用学期。请先前往学期管理。";
                return;
            }
            TargetScope.Text = $"{_school.Name} · {context.TermName}";
            if (grade)
                _rows = context.Grades.Select(g => new AcademicTarget(g.Id, g.Name, null, g.Code)).ToArray();
            else
            {
                var rooms = await _client.GetAcademicClassesAsync(context, ct);
                if (_ended) return;
                if (rooms.Any(r => r.IsActive && r.TermId != term))
                {
                    TargetMessage.Text = "当前学期已变化，请刷新后重新选择。";
                    return;
                }
                _rows = rooms.Where(r => r.IsActive).Select(r => new AcademicTarget(r.Id, r.Name, r.GradeName, r.Code, r.GradeId)).ToArray();
            }
            var grades = _rows.Where(row => row.GradeId is not null).DistinctBy(row => row.GradeId)
                .Select(row => new GradeChoice(row.GradeId, row.Grade ?? row.GradeId!)).Prepend(new(null, "全部年级")).ToArray();
            TargetGrade.ItemsSource = grades;
            TargetGrade.SelectedItem = grades.FirstOrDefault(row => priorTerm == term && row.Id == gradeId) ?? grades[0];
            if (priorTerm is not null && priorTerm != term) TargetSearch.Clear();
            _context = context;
            Filter(priorTerm == term ? selectedId : null);
        }
        catch (OperationCanceledException) when (_ended) { }
        catch (ConsoleApiException error)
        {
            if (_ended) return;
            TargetMessage.Text = error.Message;
            if (error.StatusCode is 401 or 403) AccessLost?.Invoke(error);
        }
        finally
        {
            _loading = false;
            if (!_ended)
            {
                TargetRefresh.IsEnabled = RoleTabs.IsEnabled = true;
                TargetGrade.IsEnabled = TargetClear.IsEnabled = TargetSearch.IsEnabled = _context is not null;
                if (TargetSearch.IsEnabled) TargetSearch.Focus();
                else TargetRefresh.Focus();
            }
        }
    }

    private void Filter(string? restoreId = null)
    {
        if (_context is null) return;
        string query = TargetSearch.Text?.Trim() ?? "";
        var grade = (TargetGrade.SelectedItem as GradeChoice)?.Id;
        var words = query.Split((char[]?)null, StringSplitOptions.RemoveEmptyEntries);
        var rows = _rows.Where(r => (grade is null || grade == r.GradeId) &&
            words.All(word => $"{r.Grade} {r.Name} {r.Code}".Contains(word, StringComparison.OrdinalIgnoreCase))).ToArray();
        TargetClear.IsVisible = words.Length > 0 || grade is not null;
        var id = restoreId ?? (TargetRows.SelectedItem as AcademicTarget)?.Id;
        TargetRows.ItemsSource = rows;
        TargetRows.SelectedItem = rows.FirstOrDefault(row => row.Id == id);
        string noun = _kind == AcademicTargetKind.GradeStaff ? "年级" : "班级";
        TargetMessage.Text = _rows.Length == 0 ? $"当前学期还没有{noun}。" :
            rows.Length == 0 ? $"未找到匹配的{noun}，请换个关键词。" : $"{noun}目录 · {rows.Length} 个{noun}";
    }

    private async void SwitchRole(object? sender, RoutedEventArgs args)
    {
        var kind = sender == GradeStaffTab ? AcademicTargetKind.GradeStaff : AcademicTargetKind.ClassStaff;
        if (_kind == kind || _loading) return;
        _kind = kind;
        TargetRows.SelectedIndex = -1;
        TargetGrade.SelectedIndex = 0;
        TargetSearch.Clear();
        await LoadAsync();
    }

    private void SelectionChanged(object? sender, SelectionChangedEventArgs args)
    {
        var selected = TargetRows.SelectedItem as AcademicTarget;
        TargetOpen.IsEnabled = selected is not null;
        SelectedTarget.Text = selected is null ? "" : $"{selected.Name}　{selected.Context}";
    }

    private async Task OpenAsync()
    {
        if (_ended || _loading || !IsEffectivelyVisible || _context?.TermId is not { } term ||
            TargetRows.SelectedItem is not AcademicTarget row || OpenTarget is null) return;
        await OpenTarget(_kind, term, _context.TermName, row);
        if (_ended) return;
        Avalonia.Threading.Dispatcher.UIThread.Post(() =>
        {
            if (!_ended && TargetRows.IsEffectivelyVisible)
                (TargetRows.ContainerFromIndex(TargetRows.SelectedIndex) ?? TargetSearch).Focus(NavigationMethod.Tab);
        }, Avalonia.Threading.DispatcherPriority.Loaded);
    }

    private void GradeChanged(object? sender, SelectionChangedEventArgs args) => Filter();

    private void ClearClicked(object? sender, RoutedEventArgs args)
    {
        TargetGrade.SelectedIndex = 0;
        TargetSearch.Clear();
        TargetSearch.Focus();
    }

    private async void SearchKeyDown(object? sender, KeyEventArgs args)
    {
        if (_loading || _context is null) return;
        if (args.Key == Key.Escape && TargetClear.IsVisible)
        {
            args.Handled = true;
            ClearClicked(sender, args);
            return;
        }
        if (args.Key == Key.Down && TargetRows.ItemCount > 0)
        {
            args.Handled = true;
            if (TargetRows.SelectedIndex < 0) TargetRows.SelectedIndex = 0;
            TargetRows.ScrollIntoView(TargetRows.SelectedIndex);
            (TargetRows.ContainerFromIndex(TargetRows.SelectedIndex) ?? TargetRows).Focus(NavigationMethod.Tab);
            return;
        }
        if (args.Key != Key.Enter) return;
        args.Handled = true;
        Filter();
        if (TargetRows.ItemCount == 1)
        {
            TargetRows.SelectedIndex = 0;
            await OpenAsync();
        }
        else TargetRows.Focus();
    }

    private async void RowsDoubleTapped(object? sender, TappedEventArgs args)
    {
        if (args.Source is Control control && control.FindAncestorOfType<ListBoxItem>(true)?.DataContext == TargetRows.SelectedItem)
            await OpenAsync();
    }
    private async void RowsKeyDown(object? sender, KeyEventArgs args)
    {
        if (args.Key == Key.Enter) { args.Handled = true; await OpenAsync(); }
    }
    private async void OpenClicked(object? sender, RoutedEventArgs args) => await OpenAsync();
    private void BackClicked(object? sender, RoutedEventArgs args) => CloseRequested?.Invoke();
    private void SearchChanged(object? sender, TextChangedEventArgs args) => Filter();
    private async void RefreshClicked(object? sender, RoutedEventArgs args) => await LoadAsync();
    internal void End()
    {
        _ended = true;
        _lifetime.Cancel();
        _lifetime.Dispose();
    }
}
