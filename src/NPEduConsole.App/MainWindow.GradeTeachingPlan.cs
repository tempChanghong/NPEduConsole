using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Interactivity;
using Avalonia.Threading;
using NPEduConsole.Core;

namespace NPEduConsole.App;

public sealed partial class MainWindow
{
    private async void OpenCurrentClassRulesClicked(object? sender, RoutedEventArgs args)
    {
        if (_client is not { } client || _school is not { } school ||
            _classroom is not { TermId: { } term, IsActive: true } room || _page != ShellPage.Classes || _academicPages.Count != 0) return;
        var offset = ClassWorkspaceScroll.Offset;
        var (returned, _) = await ShowClassRulesAsync(client, school, term, room.Id, currentEntry: true);
        if (!returned) return;
        Dispatcher.UIThread.Post(() =>
        {
            if (_client != client || _school != school || _classroom?.Id != room.Id || _page != ShellPage.Classes ||
                _academicPages.Count != 0 || !OpenClassRulesButton.IsEffectivelyVisible) return;
            ClassWorkspaceScroll.Offset = offset;
            OpenClassRulesButton.BringIntoView();
            OpenClassRulesButton.Focus(NavigationMethod.Tab);
        }, DispatcherPriority.Loaded);
    }

    private async Task<(bool Returned, bool Changed)> ShowClassRulesAsync(ConsoleClient client, School school, string term, string room,
        bool currentEntry = false, string? subject = null)
    {
        if (_client != client || _school != school || _academicPages.Any(page => page.Content is ClassSubjectRulesView)) return default;
        var view = new ClassSubjectRulesView(client, school, term, room, currentEntry, subject)
        {
            AccessChanged = error => AcademicScopeUnavailable(error, client, school),
            OpenConflict = (targetTerm, grade, targetClass, targetSubject, action) =>
                ShowGradeTeachingPlanAsync(client, school, grade, targetSubject, term: targetTerm, room: targetClass,
                    requireInitialTarget: true, ruleAction: action)
        };
        view.CloseRequested = () => ReturnFromAcademicPage(view);
        if (!await RunAcademicPageAsync(view, view.CanClose, view.End, view.StartAsync) || _client != client || _school != school) return default;
        if (view.WorkspaceChanged) await SchoolOverviewWorkspace.RefreshAsync(restoreTask: _showSchoolOverview);
        return (true, view.WorkspaceChanged);
    }

    private async void OpenGradeTeachingPlanClicked(object? sender, RoutedEventArgs args)
    {
        if (_client is not { } client || _school is not { } school || _page != ShellPage.Classes || _academicPages.Count != 0) return;
        var offset = ClassWorkspaceScroll.Offset;
        await ShowGradeTeachingPlanAsync(client, school);
        Dispatcher.UIThread.Post(() =>
        {
            if (_client != client || _school != school || _page != ShellPage.Classes || _academicPages.Count != 0 ||
                !OpenGradeTeachingPlanButton.IsEffectivelyVisible) return;
            ClassWorkspaceScroll.Offset = offset;
            OpenGradeTeachingPlanButton.BringIntoView();
            OpenGradeTeachingPlanButton.Focus(NavigationMethod.Tab);
        }, DispatcherPriority.Loaded);
    }

    internal Task<bool> ShowReviewTeachingAsync(ConsoleClient client, School school, string grade, string subject,
        string? group, string term, string? room, string teacher) =>
        ShowGradeTeachingPlanAsync(client, school, grade, subject, group, term, room, teacher, requireInitialTarget: true);

    private async Task<bool> ShowGradeTeachingPlanAsync(ConsoleClient client, School school, string? grade = null,
        string? subject = null, string? group = null, string? term = null, string? room = null, string? teacher = null,
        string? teachingIssue = null, bool requireInitialTarget = false, string? requiredCurrentTermId = null,
        string? ruleAction = null, bool fromArchiveDirectory = false)
    {
        if (_client != client || _school != school) return false;
        if (fromArchiveDirectory && (term is null || subject is null || teacher is null ||
            !_academicPages.TryPeek(out var caller) || caller.Content is not TeacherAllocationView)) return false;
        bool fromClassRules = ruleAction is not null && _academicPages.TryPeek(out var current) && current.Content is ClassSubjectRulesView;
        if (ruleAction is not null && !fromClassRules) return false;
        bool fromReview = teacher is not null && _academicPages.TryPeek(out var parent) && parent.Content is StaffReviewView;
        if (_academicPages.Any(page => page.Content is GradeTeachingPlanView) && !fromClassRules && !fromReview) return false;
        var view = new GradeTeachingPlanView(client, school, grade, subject, group, term, room, teacher, ruleAction,
            requireInitialTarget: requireInitialTarget || teachingIssue is not null || requiredCurrentTermId is not null,
            teachingIssue: teachingIssue, requiredCurrentTermId: requiredCurrentTermId)
        {
            FromArchiveDirectory = fromArchiveDirectory,
            SessionExpired = error => AcademicScopeUnavailable(error, client, school),
            OpenClassRules = fromClassRules ? null : (targetTerm, targetClass, targetSubject) =>
                ShowClassRulesAsync(client, school, targetTerm, targetClass, subject: targetSubject)
        };
        view.CloseRequested = () => ReturnFromAcademicPage(view);
        if (!await RunAcademicPageAsync(view, view.CanClose, view.End, view.StartAsync)) return false;
        if (view.WorkspaceChanged && _client == client && _school == school && !_showSchoolOverview)
            await SchoolOverviewWorkspace.RefreshAsync(restoreTask: _showSchoolOverview);
        return view.WorkspaceChanged;
    }
}
