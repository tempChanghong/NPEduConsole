using Avalonia.Interactivity;
using NPEduConsole.Core;

namespace NPEduConsole.App;

public sealed partial class MainWindow
{
    private TermPreparationView? _termPreparationView;

    private async void OpenTermPreparationClicked(object? sender, RoutedEventArgs args)
    {
        if (_client is not { } client || _school is not { } school || _page != ShellPage.Classes) return;
        await ShowTermPreparationAsync(client, school);
        if (_client == client && _school == school && _page == ShellPage.Classes) OpenTermPreparationButton.Focus();
    }

    private async Task ShowTermPreparationAsync(ConsoleClient client, School school, Action? beforeNavigate = null, string? initialDraftCheck = null)
    {
        var previous = _termPreparationView;
        if (_client != client || _school != school || previous is not null && initialDraftCheck is null) return;
        var view = new TermPreparationView(client, school, initialDraftCheck)
        {
            SessionExpired = error => AcademicScopeUnavailable(error, client, school),
            ActiveTermRead = active =>
            {
                if (_client == client && _school == school) ShellTermName.Text = active?.Name ?? "暂无启用学期";
            },
            OpenPlacement = (termId, bindingId, round) => ShowTermScreenPlacementAsync(client, school, termId, bindingId, round, "返回回执"),
            OpenOrganizationImport = initialDraftCheck is null ? term => ShowOrganizationImportAsync(client, school, term.Id, term.Status == "ARCHIVED") : null,
            OpenTermDiagnostics = term => ShowTermDiagnosticsAsync(client, school, term),
            OpenTermClassDirectory = term => ShowTermClassDirectoryAsync(client, school, term),
            OpenTermTeaching = term => ShowGradeTeachingPlanAsync(client, school, term: term.Id),
            OpenTermDetails = term => ShowTermDetailsAsync(client, school, term),
        };
        _termPreparationView = view;
        view.CloseRequested = () => ReturnFromAcademicPage(view);
        bool returned;
        try
        {
            returned = await RunAcademicPageAsync(view, view.CanClose, EndView, view.StartAsync);
        }
        finally
        {
            if (_termPreparationView == view) _termPreparationView = previous;
        }
        if (!returned || _client != client || _school != school || _termPreparationView != previous || !view.ActivationObserved) return;
        SetInactiveClassesFilter(false);
        if (view.ActivationDestination is { } target)
        {
            if (initialDraftCheck is not null) CloseTermPreparation();
            beforeNavigate?.Invoke();
            await OpenTermResultDestinationAsync(client, school, target);
        }
        else
        {
            await LoadSchoolAsync(school);
            if (_client == client && _school == school)
                await SchoolOverviewWorkspace.RefreshAsync(restoreTask: _showSchoolOverview);
        }

        void EndView()
        {
            if (_termPreparationView == view) _termPreparationView = previous;
            view.End();
        }

    }

    private async Task<ManagedAcademicTerm?> ShowTermDetailsAsync(ConsoleClient client, School school,
        ManagedAcademicTerm? original, TermDetailsDraft? seed = null)
    {
        if (_client != client || _school != school) return null;
        var view = new TermDetailsView(client, school, original, seed)
        { SessionExpired = error => AcademicScopeUnavailable(error, client, school) };
        view.CloseRequested = () => ReturnFromAcademicPage(view);
        return await RunAcademicPageAsync(view, view.CanClose, view.End, view.StartAsync) && _client == client && _school == school ? view.Saved : null;
    }

    private void CloseTermPreparation()
    {
        _termScreenPlacement = null;
        _termDiagnostics = null;
        _termPreparationView = null;
        CloseAcademicWorkspace();
    }
}
