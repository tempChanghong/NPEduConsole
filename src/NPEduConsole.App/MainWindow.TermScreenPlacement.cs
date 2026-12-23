using NPEduConsole.Core;

namespace NPEduConsole.App;

public sealed partial class MainWindow
{
    private TermScreenPlacementView? _termScreenPlacement;

    private async Task<TermPreparationView.ScreenDestination?> ShowTermScreenPlacementAsync(
        ConsoleClient client, School school, string termId, string bindingId, Guid? activationRequestId = null,
        string backLabel = "返回")
    {
        if (_termScreenPlacement is not null || _client != client || _school != school) return null;
        var view = new TermScreenPlacementView(client, school, termId, bindingId, activationRequestId)
        {
            BackLabel = backLabel,
            SessionExpired = error => AcademicScopeUnavailable(error, client, school)
        };
        _termScreenPlacement = view;
        try
        {
            bool returned = await view.ShowInShellAsync(this);
            return returned && _client == client && _school == school ? view.Destination : null;
        }
        finally
        {
            if (_termScreenPlacement == view) _termScreenPlacement = null;
        }
    }

    private async Task OpenTermResultDestinationAsync(ConsoleClient client, School school, TermPreparationView.ScreenDestination target)
    {
        if (_showSchoolOverview)
        {
            await SchoolOverviewWorkspace.RefreshAsync(restoreTask: true);
            if (_client != client || _school != school || !_showSchoolOverview) return;
        }
        await OpenShellTargetAsync(target.ClassId, target.ScreenId, target.TermId);
        if (_client == client && _school == school && _detailScreenId == target.ScreenId && _page == ShellPage.Screen &&
            target.NeedsPairing && _classroom?.Screens.FirstOrDefault(row => row.Id == target.ScreenId) is { } screen &&
            _admissionButtons.TryGetValue(target.ScreenId, out var opener))
            await OpenClassAdmissionAsync(screen, opener);
    }
}
