using Avalonia.Controls;
using Avalonia.Interactivity;
using NPEduConsole.Core;

namespace NPEduConsole.App;

public sealed partial class MainWindow
{

    private async void OpenStaffReviewClicked(object? sender, RoutedEventArgs args)
    {
        if (_client is not { } client || _school is not { } school || _page != ShellPage.Classes) return;
        await ShowStaffReviewAsync(client, school);
        if (_client == client && _school == school && _page == ShellPage.Classes) OpenStaffReviewButton.Focus();
    }

    private async Task ShowStaffReviewAsync(ConsoleClient client, School school, string? term = null, string? key = null,
        string? grade = null, string? classroom = null, bool refreshOverview = true)
    {
        if (HasAcademicPage<StaffReviewView>() || _client != client || _school != school) return;
        var view = new StaffReviewView(client, school, term, key, grade, classroom)
        {
            SessionExpired = error => AcademicScopeUnavailable(error, client, school)
        };
        if (!await view.ShowInShellAsync(this)) return;
        if (refreshOverview && view.WorkspaceChanged && _client == client && _school == school && !_showSchoolOverview)
            await SchoolOverviewWorkspace.RefreshAsync();
    }
}
