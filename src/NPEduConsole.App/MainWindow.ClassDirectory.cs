using Avalonia.Controls;
using Avalonia.Data.Converters;
using Avalonia.Input;
using Avalonia.Threading;
using Avalonia.Interactivity;
using NPEduConsole.Core;

namespace NPEduConsole.App;

public sealed partial class MainWindow
{
    private IReadOnlyList<Classroom>? _directoryClasses;
    private string? _directoryTermId;

    public static FuncValueConverter<Classroom, string> DirectoryCaption { get; } = new(room =>
    {
        if (room is null) return "";
        string status = room.IsActive ? $"{room.Screens.Count} 台大屏" : "已停用";
        return string.Join(" · ", new[] { status, string.IsNullOrWhiteSpace(room.Code) ? room.GradeName ?? room.Id : room.Code }
            .Where(value => !string.IsNullOrWhiteSpace(value)));
    });

    private sealed record GradeChoice(string? Key, string Name)
    {
        public override string ToString() => Name;
    }

    private static string GradeKeyFor(Classroom room) => room.GradeId is { Length: > 0 } id ? "id:" + id : "name:" + room.GradeName;

    private void BindDirectoryGrades(IReadOnlyList<Classroom> rooms, bool reset)
    {
        var selected = reset ? null : (DirectoryGrade.SelectedItem as GradeChoice)?.Key;
        var grades = rooms.GroupBy(GradeKeyFor).Select(group =>
            new GradeChoice(group.Key, group.First().GradeName ?? "未分年级")).ToArray();
        var repeated = grades.GroupBy(g => g.Name).Where(g => g.Count() > 1).Select(g => g.Key).ToHashSet();
        GradeChoice[] choices = [new(null, "全部年级"), .. grades.Select(g => repeated.Contains(g.Name)
            ? g with { Name = $"{g.Name} · {g.Key!.Split(':', 2)[1]}" } : g)];
        _settingSelection = true;
        try
        {
            DirectoryGrade.ItemsSource = choices;
            DirectoryGrade.SelectedItem = choices.FirstOrDefault(choice => choice.Key == selected) ?? choices[0];
            DirectoryGrade.IsVisible = grades.Length > 1;
        }
        finally { _settingSelection = false; }
    }

    private async void OpenGradeStaffingClicked(object? sender, RoutedEventArgs e)
    {
        if (_client is not { } client || _school is not { } school || _page != ShellPage.Classes ||
            _academicPages.Count != 0 || sender is not Button entry) return;
        var preferred = (DirectoryGrade.SelectedItem as GradeChoice)?.Key is { } key && key.StartsWith("id:")
            ? key[3..] : _classroom?.GradeId;
        bool openingRoom = false;
        GradeStaffingView? page = null;
        page = new GradeStaffingView(client, school)
        {
            CloseRequested = () => ReturnFromAcademicPage(page!),
            AccessLost = error => AcademicScopeUnavailable(error, client, school),
            OpenItem = async (cell, term, grade) =>
            {
                if (_client != client || _school != school || !ShowsAcademicPage(page!)) return;
                switch (cell.Kind)
                {
                    case GradeStaffingView.Target.Room:
                        openingRoom = true;
                        await OpenShellTargetAsync(cell.Room, null, term, fromSearch: true, matrix: page);
                        openingRoom = false;
                        break;
                    case GradeStaffingView.Target.Head:
                        await ShowStaffResponsibilitiesAsync(client, school, term, "classes", cell.Room, null);
                        break;
                    case GradeStaffingView.Target.Group:
                        await ShowGradeTeachingPlanAsync(client, school, grade, cell.Subject, term: term,
                            room: cell.Room, requireInitialTarget: true, requiredCurrentTermId: term);
                        break;
                    case GradeStaffingView.Target.Subject:
                        await ShowTeachingPageAsync(client, school, term, cell.Room, cell.Subject, batchGrade: grade, termName: page!.TermLabel);
                        break;
                }
            }
        };
        page.MatrixBack.Content = _schoolAffairsSelected || _classroom is null ? "返回全校教务" : "返回班级目录";
        if (await RunAcademicPageAsync(page, page.CanClose, page.End, () => page.LoadAsync(preferred)) &&
            !openingRoom && _client == client && _school == school && entry.IsEffectivelyVisible && _overviewNavigation is null)
            entry.Focus(NavigationMethod.Tab);
    }

    private async void DirectoryGradeChanged(object? sender, SelectionChangedEventArgs args) => await ApplyClassFiltersAsync();

    private void FocusClassRow()
    {
        if (ClassPicker.SelectedItem is not Classroom room || !ClassPicker.IsEffectivelyVisible) return;
        ClassPicker.ScrollIntoView(room);
        Dispatcher.UIThread.Post(() =>
        {
            if (!ReferenceEquals(ClassPicker.SelectedItem, room) || !ClassPicker.IsEffectivelyVisible) return;
            (ClassPicker.ContainerFromItem(room) ?? ClassPicker).Focus(NavigationMethod.Tab);
        }, DispatcherPriority.Loaded);
    }

    private void ClearClassDirectory()
    {
        _directoryClasses = null;
        ClassDirectoryCount.Text = "";
        DirectoryGrade.IsVisible = false;
        _settingSelection = true;
        ClassPicker.ItemsSource = null;
        _settingSelection = false;
    }

    private Classroom? FilterClassDirectory(string? selectedId, bool revealTarget = false)
    {
        if (_directoryClasses is not { } rooms) return null;
        var grade = (DirectoryGrade.SelectedItem as GradeChoice)?.Key;
        string[] words = (ClassSearch.Text ?? "").Split((char[]?)null, StringSplitOptions.RemoveEmptyEntries);
        bool Matches(Classroom room) => (grade is null || GradeKeyFor(room) == grade) &&
            words.All(word => room.Name.Contains(word, StringComparison.OrdinalIgnoreCase)
                || room.GradeName?.Contains(word, StringComparison.OrdinalIgnoreCase) == true
                || room.Code?.Contains(word, StringComparison.OrdinalIgnoreCase) == true
                || room.Id.Contains(word, StringComparison.OrdinalIgnoreCase));
        var selected = rooms.FirstOrDefault(room => room.Id == selectedId);
        _settingSelection = true;
        try
        {
            if (selected is not null && revealTarget && grade is not null && GradeKeyFor(selected) != grade)
            {
                DirectoryGrade.SelectedIndex = 0;
                grade = null;
            }
            if (selected is not null && revealTarget && !Matches(selected))
            {
                ClassSearch.Clear();
                words = [];
            }
            var visible = words.Length == 0 && grade is null ? rooms : rooms.Where(Matches).ToArray();
            ClassPicker.ItemsSource = visible;
            if (selected is not null && !Matches(selected)) selected = null;
            ClassPicker.SelectedItem = selected;
            ClassDirectoryCount.Text = visible.Count == rooms.Count ? $"{rooms.Count} 个班" : $"{visible.Count}/{rooms.Count} 个班";
            ClassListMessage.IsVisible = visible.Count == 0;
            ClassListMessage.Text = rooms.Count == 0 ? InactiveClassesFilter.IsChecked == true
                ? "当前学期暂无已停用行政班。" : "该学校暂无可查看班级。"
                : visible.Count == 0 ? "没有匹配的班级。" : null;
            return selected;
        }
        finally { _settingSelection = false; }
    }

    private async void ClassSearchChanged(object? sender, TextChangedEventArgs args)
    {
        ClearClassSearch.IsVisible = !string.IsNullOrEmpty(ClassSearch.Text);
        await ApplyClassFiltersAsync();
    }

    private async Task ApplyClassFiltersAsync()
    {
        if (_settingSelection || _directoryClasses is null) return;
        var selected = FilterClassDirectory(_classroom?.Id);
        if (_classroom is not null && selected is null)
        {
            _showClassStudy = false;
            await SelectClassroomAsync(null);
        }
    }

    private void ClearClassSearchClicked(object? sender, RoutedEventArgs args)
    {
        ClassSearch.Clear();
        ClassSearch.Focus();
    }

    private void ClassSearchKeyDown(object? sender, KeyEventArgs e)
    {
        if (e.Key == Key.Escape && !string.IsNullOrEmpty(ClassSearch.Text)) ClassSearch.Clear();
        else if ((e.Key == Key.Down || e.Key == Key.Enter && ClassPicker.ItemCount == 1) && ClassPicker.ItemCount > 0)
        {
            if (ClassPicker.SelectedIndex < 0) ClassPicker.SelectedIndex = 0;
            FocusClassRow();
        }
        else return;
        e.Handled = true;
    }
}
