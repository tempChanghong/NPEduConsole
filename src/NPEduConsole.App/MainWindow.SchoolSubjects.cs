using Avalonia.Interactivity;

namespace NPEduConsole.App;

public sealed partial class MainWindow
{

    private async void OpenSchoolSubjectsClicked(object? sender, RoutedEventArgs args)
    {
        if (_client is not { } client || _school is not { } school || _page != ShellPage.Classes || HasAcademicPage<SchoolSubjectCatalogView>()) return;
        var view = new SchoolSubjectCatalogView(client, school)
        {
            SessionExpired = error => AcademicScopeUnavailable(error, client, school)
        };
        if (await view.ShowInShellAsync(this) && _client == client && _school == school && _page == ShellPage.Classes)
            OpenSchoolSubjectsButton.Focus();
    }
}
