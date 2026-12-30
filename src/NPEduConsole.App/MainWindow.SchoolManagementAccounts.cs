using Avalonia.Controls;
using Avalonia.Interactivity;
using NPEduConsole.Core;

namespace NPEduConsole.App;

public sealed partial class MainWindow
{
    private async void SchoolManagementAccountsClicked(object? sender, RoutedEventArgs args)
    {
        if (_client is not { } client || _school is not { } school || _academicPages.Count != 0) return;
        await ShowSchoolManagementAccountsAsync(client, school, null);
        if (_client == client && _school == school && _academicPages.Count == 0 &&
            OpenSchoolManagementAccountsButton.IsEffectivelyVisible) OpenSchoolManagementAccountsButton.Focus();
    }

    private async Task ShowSchoolManagementAccountsAsync(ConsoleClient client, School school, string? account)
    {
        if (_client != client || _school != school || _academicPages.Any(page => page.Content is SchoolManagementAccountsView)) return;
        var view = new SchoolManagementAccountsView(client, school, account)
        {
            Journal = _accountOperationJournal,
            AccessLost = error => AcademicScopeUnavailable(error, client, school),
            OpenSchoolProfile = () => ShowSchoolProfileAsync(client, school)
        };
        view.CloseRequested = () => ReturnFromAcademicPage(view);
        await RunAcademicPageAsync(view, view.CanClose, view.End, view.StartAsync);
        if (_client != client || _school != school) return;
        if (view.RequiresSignIn) { await SignOutAsync(); return; }
        if (view.Changed) await SchoolOverviewWorkspace.RefreshAsync(restoreTask: _showSchoolOverview);
        ApplyPendingSchoolLabel();
    }
}
