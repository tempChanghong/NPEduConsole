using Avalonia.Controls;
using Avalonia.Interactivity;
using NPEduConsole.Core;

namespace NPEduConsole.App;

public sealed partial class MainWindow
{
    private async void OpenStudyWorkspaceClicked(object? sender, RoutedEventArgs args)
    {
        if (_academicPages.LastOrDefault()?.Content is SchoolStudyView)
        {
            // Return to the existing week, respecting each editor's unsaved changes and in-flight writes.
            while (_academicPages.Count > 1)
            {
                var current = _academicPages.Peek();
                ReturnFromAcademicPage(current.Content);
                if (_academicPages.TryPeek(out var top) && ReferenceEquals(top, current)) break;
            }
            return;
        }
        if (!EnterSection()) return;
        if (await ShowStudyCalendarAsync()) FocusCurrentSection();
    }

    private async void SchoolStudyClicked(object? sender, RoutedEventArgs args)
    {
        if (_page != ShellPage.Classes || _academicPages.Count != 0) return;
        if (await ShowStudyCalendarAsync() && OpenSchoolStudyButton.IsEffectivelyVisible)
            OpenSchoolStudyButton.Focus();
    }

    private async Task<bool> ShowStudyCalendarAsync()
    {
        if (_client is not { } client || _school is not { } school) return false;
        var view = new SchoolStudyView(client, school, null);
        view.CalendarTitle.Text = "自习安排";
        view.ScopeUnavailable = error => AcademicScopeUnavailable(error, client, school);
        view.CloseRequested = () => ReturnFromAcademicPage(view);
        view.StudyHomeworkButton.IsVisible = true;
        view.StudyHomeworkButton.Click += OpenHomeworkSettingsClicked;
        return await PushAcademicPage(view, () => true, view.End) && _client == client && _school == school;
    }

    internal async Task ShowStudyRecordsAsync(StudyRecordsPage page)
    {
        if (_client is not { } client || _school is not { } school || !page.BelongsTo(client, school.Id)) return;
        page.ReturnRequested += () => ReturnFromAcademicPage(page);
        page.AccessLost += error =>
        {
            if (error.StatusCode == 401 || error.Code == "SCHOOL_ADMIN_REQUIRED")
                AcademicScopeUnavailable(error, client, school);
        };
        await RunAcademicPageAsync(page, () => true, page.End, page.StartAsync);
    }
}
