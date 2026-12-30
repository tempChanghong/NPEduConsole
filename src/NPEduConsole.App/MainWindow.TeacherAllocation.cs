using NPEduConsole.Core;

namespace NPEduConsole.App;

public sealed partial class MainWindow
{
    internal async Task<bool> ShowTeacherAllocationPageAsync(ConsoleClient client, School school, string? termId,
        string? gradeId, bool archived, string? workspaceId, Guid? recoveryId = null, bool fixedScope = true, Uri? legacyWebLink = null, Action<string?>? allocated = null, string? invitationId = null)
    {
        if (_client != client || _school != school) return false;
        var parent = _academicPages.TryPeek(out var prior) ? prior.Content : null;
        var view = new TeacherAllocationView(client, school, termId, gradeId, archived, workspaceId, fixedScope)
        {
            LegacyWebLink = legacyWebLink,
            InitialInvitationId = invitationId,
            RecoveryId = recoveryId,
            SessionExpired = error => AcademicScopeUnavailable(error, client, school),
            OpenSchoolProfile = archived || _academicPages.Any(page => page.Content is SchoolProfileView)
                ? null : () => ShowSchoolProfileAsync(client, school)
        };
        view.CloseRequested = () => ReturnFromAcademicPage(view);
        if (!archived)
            view.OpenStaffConfiguration = (file, term) => ShowsAcademicPage(view)
                ? ShowStaffConfigurationAsync(client, school, term, file) : Task.FromResult(false);
        view.OpenPendingRequest = async (request, term, grade, correction) =>
        {
            if (ShowsAcademicPage(view))
                await ShowTeacherAllocationPageAsync(client, school, term, grade, correction, null, request);
        };
        if (archived)
        {
            view.OpenHistory = (room, teacher, subject) =>
                ShowsAcademicPage(view) && room.TermId == termId && (room.GradeId ?? gradeId) is { } grade
                    ? ShowGradeTeachingPlanAsync(client, school, grade, subject, room.IsGroup ? room.Id : null,
                        room.TermId, room.IsGroup ? null : room.Id, teacher, requireInitialTarget: true, fromArchiveDirectory: true)
                    : Task.FromResult(false);
        }
        else view.OpenTeaching = (term, workspace, subject, account, group) => ShowsAcademicPage(view)
            ? ShowTeachingPageAsync(client, school, term, workspace, subject, account, group)
            : Task.CompletedTask;
        var exit = RunAcademicPageAsync(view, view.CanClose, view.End, view.StartAsync);
        if (!await exit || _client != client || _school != school) return false;
        if (view.AccessChanged) allocated?.Invoke(view.AllocatedAccountId);
        if (parent is TeacherAllocationView allocation)
            allocation.ObserveAllocation(view);
        else if (view.AccessChanged && !archived)
            await SchoolOverviewWorkspace.RefreshAsync(restoreTask: _showSchoolOverview);
        if (_client == client && _school == school) ApplyPendingSchoolLabel();
        return view.AccessChanged && _client == client && _school == school;
    }
}
