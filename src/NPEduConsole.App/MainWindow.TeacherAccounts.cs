using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Interactivity;
using Avalonia.Threading;
using NPEduConsole.Core;

namespace NPEduConsole.App;

public sealed partial class MainWindow
{
    private async void OpenTeacherAccountsClicked(object? sender, RoutedEventArgs args)
    {
        if (_client is not { } client || _school is not { } school || _page != ShellPage.Classes || _academicPages.Count != 0) return;
        var offset = ClassWorkspaceScroll.Offset;
        await ShowTeacherAccountsAsync(client, school, null);
        Dispatcher.UIThread.Post(() =>
        {
            if (_client != client || _school != school || _page != ShellPage.Classes || _academicPages.Count != 0 ||
                !OpenTeacherAccountsButton.IsEffectivelyVisible) return;
            ClassWorkspaceScroll.Offset = offset;
            OpenTeacherAccountsButton.BringIntoView();
            OpenTeacherAccountsButton.Focus(NavigationMethod.Tab);
        }, DispatcherPriority.Loaded);
    }

    private async Task<bool> ShowTeacherAccountsAsync(ConsoleClient client, School school, string? accountId)
    {
        bool fromProfile = accountId is not null && _academicPages.TryPeek(out var parent) && parent.Content is SchoolProfileView;
        if (_client != client || _school != school || !fromProfile && _academicPages.Any(page => page.Content is TeacherAccountsView)) return false;
        TeacherAccountsView view = null!;
        view = new TeacherAccountsView(client, school, accountId)
        {
            SessionExpired = error => AcademicScopeUnavailable(error, client, school),
            AuthorizationLost = error => AcademicScopeUnavailable(error, client, school),
            OpenRoles = fromProfile ? null : () => ShowAcademicTargetsAsync(client, school, AcademicTargetKind.ClassStaff),
            OpenReview = fromProfile ? null : () => ShowStaffReviewAsync(client, school),
            OpenBulkAllocation = () => ShowTeacherAllocationPageAsync(client, school, null, null, false, null,
                fixedScope: false, legacyWebLink: view.AllocationLegacyWebLink),
            OpenSchoolAccount = fromProfile ? null : id => ShowSchoolManagementAccountsAsync(client, school, id),
            OpenSchoolProfile = fromProfile ? null : () => ShowSchoolProfileAsync(client, school),
            OpenEditor = OpenEditorAsync,
            OpenDestination = OpenDestinationAsync
        };
        view.CloseRequested = () => ReturnFromAcademicPage(view);
        bool returned = await RunAcademicPageAsync(view, view.CanClose, view.End, view.StartAsync);
        if (_client != client || _school != school) return false;
        ApplyPendingSchoolLabel();
        return returned;

        Task<bool> OpenEditorAsync(TeacherAccountEditor editor) => ShowsAcademicPage(view)
            ? ShowTeacherEditorAsync(editor, client, school) : Task.FromResult(false);

        async Task OpenDestinationAsync(TeacherAccountDestination next)
        {
            if (!ShowsAcademicPage(view) || _client != client || _school != school) return;
            if (next.Kind is "teaching" or "group")
                await ShowTeachingPageAsync(client, school, next.TermId, next.TargetId, next.SubjectId, next.AccountId,
                    courseGroup: next.Kind == "group");
            else if (next.Kind is "grades" or "classes")
                await ShowStaffResponsibilitiesAsync(client, school, next.TermId, next.Kind, next.TargetId, next.AccountId);
        }
    }

    internal async Task<bool> ShowTeacherEditorAsync(TeacherAccountEditor editor, ConsoleClient client, School school)
    {
        if (_client != client || _school != school) return false;
        editor.AuthorizationLost = error => AcademicScopeUnavailable(error, client, school);
        editor.CloseRequested = () => ReturnFromAcademicPage(editor);
        return await RunAcademicPageAsync(editor, editor.CanClose, editor.End, editor.StartAsync);
    }
}
