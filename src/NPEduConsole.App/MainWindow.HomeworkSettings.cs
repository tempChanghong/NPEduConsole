using Avalonia.Input;
using Avalonia.Interactivity;
using Avalonia.Threading;

namespace NPEduConsole.App;

public sealed partial class MainWindow
{
    private async void OpenHomeworkSettingsClicked(object? sender, RoutedEventArgs args)
    {
        if (_client is not { } client || _school is not { } school) return;
        var calendar = _academicPages.TryPeek(out var page) ? page.Content as SchoolStudyView : null;
        if (calendar is null ? _page != ShellPage.Classes || _academicPages.Count != 0 : sender != calendar.StudyHomeworkButton) return;
        var view = new HomeworkSettingsView(client, school)
        {
            SessionExpired = error =>
            {
                if (_client == client && _school == school) ReturnToLoginIfExpired(error);
            }
        };
        view.CloseRequested = () => ReturnFromAcademicPage(view);
        if (!await RunAcademicPageAsync(view, view.CanClose, view.End, view.StartAsync)) return;
        Dispatcher.UIThread.Post(() =>
        {
            if (_client != client || _school != school) return;
            if (calendar is not null && ShowsAcademicPage(calendar) && calendar.StudyHomeworkButton.IsEffectivelyVisible)
                calendar.StudyHomeworkButton.Focus(NavigationMethod.Tab);
            else if (_page == ShellPage.Classes && _academicPages.Count == 0 &&
                OpenHomeworkSettingsButton.IsEffectivelyVisible)
                OpenHomeworkSettingsButton.Focus(NavigationMethod.Tab);
        }, DispatcherPriority.Loaded);
    }
}
