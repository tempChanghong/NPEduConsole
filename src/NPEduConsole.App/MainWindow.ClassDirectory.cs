using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Interactivity;
using NPEduConsole.Core;

namespace NPEduConsole.App;

public sealed partial class MainWindow
{
    private IReadOnlyList<Classroom>? _directoryClasses;
    private string? _directoryTermId;
    private CancellationTokenSource? _classroomEvidenceRead;
    private PendingClassroomDeviceSelection? _pendingClassroomDeviceSelection;
    private readonly Dictionary<string, ClassroomScreenParts> _classroomScreenParts = new(StringComparer.Ordinal);
    private readonly HashSet<(string Screen, Guid Device)> _retiredWhileReadingEvidence = [];

    private sealed record PendingClassroomDeviceSelection(Classroom Room, DeviceSelection? Restored, bool UserRefresh, bool SelectDefault);
    private sealed record ClassroomScreenParts(WrapPanel Actions, StackPanel Devices, Button Replacement);

    private void ClearClassDirectory()
    {
        var evidenceRead = _classroomEvidenceRead;
        _classroomEvidenceRead = null;
        evidenceRead?.Cancel();
        _retiredWhileReadingEvidence.Clear();
        _directoryClasses = null;
        ClassDirectoryCount.Text = "";
        _settingSelection = true;
        ClassPicker.ItemsSource = null;
        _settingSelection = false;
    }

    private async Task LoadClassroomDeviceEvidenceAsync(ConsoleClient client, School school, ClassroomDirectory directory)
    {
        using var request = new CancellationTokenSource();
        _classroomEvidenceRead = request;
        try
        {
            var rooms = await client.ReadClassroomDeviceEvidenceAsync(directory, request.Token);
            if (!StillCurrent()) return;
            if (_retiredWhileReadingEvidence.Count != 0)
            {
                rooms = rooms.Select(room => room with
                {
                    Screens = room.Screens.Select(ExcludeRetiredScreenDevices).ToArray()
                }).ToArray();
            }
            _directoryClasses = rooms;
            // Class and search controls already show the authoritative names and IDs. Keep their focus,
            // selection and query as the optional device section settles.
            if (_classroom is not { } selected || rooms.FirstOrDefault(room => room.Id == selected.Id && room.TermId == selected.TermId) is not { } settled)
                return;
            _classroom = settled;
            foreach (var screen in settled.Screens)
                if (_classroomScreenParts.TryGetValue(screen.Id, out var parts)) RenderClassroomDeviceCard(screen, parts);
            if (settled.Screens.Count == 0 && !settled.HasInactiveScreens) ShowClassroomScreenStatus(settled);
            ApplyScreenVisibility();
            RenderFirstScreen();
            var pendingSelection = _pendingClassroomDeviceSelection;
            _pendingClassroomDeviceSelection = null;
            if (pendingSelection is not null && ReferenceEquals(pendingSelection.Room, selected) && _request is null &&
                _academicPages.Count == 0 && !_showClassStudy && !_schoolAffairsSelected && _replacementOpener is null &&
                _page is ShellPage.Classes or ShellPage.Screen)
                await SelectPreferredClassroomDeviceAsync(pendingSelection.Restored, pendingSelection.UserRefresh, pendingSelection.SelectDefault);
        }
        catch (OperationCanceledException) when (request.IsCancellationRequested) { }
        catch (ConsoleApiException error)
        {
            if (!StillCurrent() || ReturnToLoginIfExpired(error)) return;
            if (error is { StatusCode: 403, Code: "SCHOOL_ADMIN_REQUIRED" }) AcademicScopeUnavailable(error, client, school);
        }
        finally
        {
            if (ReferenceEquals(_classroomEvidenceRead, request)) _classroomEvidenceRead = null;
        }

        bool StillCurrent() => _classroomEvidenceRead == request && !request.IsCancellationRequested &&
            _client == client && _school == school && _directoryTermId == directory.TermId && ReferenceEquals(_directoryClasses, directory.Rooms);
    }

    private NPEduConsole.Core.Screen ExcludeRetiredScreenDevices(NPEduConsole.Core.Screen screen)
    {
        if (!_retiredWhileReadingEvidence.Any(retired => retired.Screen == screen.Id)) return screen;
        var devices = screen.Devices.Where(device => !Guid.TryParse(device.Id, out var id) ||
            !_retiredWhileReadingEvidence.Contains((screen.Id, id))).ToArray();
        return screen with { Devices = devices, DeviceOverviewUnavailable = devices.Length == 0 };
    }

    private Classroom? FilterClassDirectory(string? selectedId, bool revealTarget = false)
    {
        if (_directoryClasses is not { } rooms) return null;
        string[] words = (ClassSearch.Text ?? "").Split(' ', StringSplitOptions.TrimEntries | StringSplitOptions.RemoveEmptyEntries);
        bool Matches(Classroom room) => words.All(word => room.Name.Contains(word, StringComparison.OrdinalIgnoreCase)
            || room.GradeName?.Contains(word, StringComparison.OrdinalIgnoreCase) == true
            || room.Code?.Contains(word, StringComparison.OrdinalIgnoreCase) == true);
        var selected = rooms.FirstOrDefault(room => room.Id == selectedId);
        _settingSelection = true;
        try
        {
            if (selected is not null && revealTarget && !Matches(selected))
            {
                ClassSearch.Clear();
                words = [];
            }
            var visible = words.Length == 0 ? rooms : rooms.Where(Matches).ToArray();
            ClassPicker.ItemsSource = visible;
            if (selected is not null && !Matches(selected)) selected = null;
            ClassPicker.SelectedItem = selected;
            ClassDirectoryCount.Text = words.Length == 0 ? $"{rooms.Count} 个班" : $"{visible.Count} / {rooms.Count} 个班";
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
            ClassPicker.ScrollIntoView(ClassPicker.SelectedIndex);
            (ClassPicker.ContainerFromIndex(ClassPicker.SelectedIndex) as Control ?? ClassPicker).Focus();
        }
        else return;
        e.Handled = true;
    }
}
