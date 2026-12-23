using Avalonia.Controls;
using Avalonia.Interactivity;
using NPEduConsole.Core;

namespace NPEduConsole.App;

public sealed partial class MainWindow
{

    private async void ChooseTeachingClassClicked(object? sender, RoutedEventArgs args) =>
        await ChooseTargetAsync(ChooseTeachingClassButton, AcademicTargetKind.Teaching);

    private async void ChooseClassStaffClicked(object? sender, RoutedEventArgs args) =>
        await ChooseTargetAsync(SchoolClassStaffButton, AcademicTargetKind.ClassStaff);

    private async void ChooseGradeStaffClicked(object? sender, RoutedEventArgs args) =>
        await ChooseTargetAsync(SchoolGradeStaffButton, AcademicTargetKind.GradeStaff);

    private async Task ChooseTargetAsync(Button entry, AcademicTargetKind kind)
    {
        if (_client is not { } client || _school is not { } school || _page != ShellPage.Classes || _academicPages.Count != 0) return;
        await ShowAcademicTargetsAsync(client, school, kind);
        if (entry.IsEffectivelyVisible && _client == client && _school == school) entry.Focus();
    }

    private async Task ShowAcademicTargetsAsync(ConsoleClient client, School school, AcademicTargetKind kind)
    {
        if (_client != client || _school != school) return;
        var view = new AcademicTargetView(client, school, kind)
        {
            AccessLost = error => AcademicScopeUnavailable(error, client, school),
            OpenTarget = async (purpose, term, termName, row) =>
            {
                if (_client != client || _school != school) return;
                if (purpose == AcademicTargetKind.Teaching)
                    await ShowTeachingPageAsync(client, school, term, row.Id, null, termName: termName);
                else
                    await ShowStaffResponsibilitiesAsync(client, school, term,
                        purpose == AcademicTargetKind.GradeStaff ? "grades" : "classes", row.Id, null, currentTermName: termName, targetContext: row.Context);
            }
        };
        view.CloseRequested = () => ReturnFromAcademicPage(view);
        await RunAcademicPageAsync(view, () => true, view.End, view.LoadAsync);
    }

    private async void OpenClassResponsibilityClicked(object? sender, RoutedEventArgs args)
    {
        if (_client is not { } client || _school is not { } school || _classroom is not { IsActive: true, TermId: { } term } room) return;
        await ShowStaffResponsibilitiesAsync(client, school, term, "classes", room.Id, null);
        if (!HasAcademicPage<StaffResponsibilitiesView>() && _client == client && _school == school && _classroom?.Id == room.Id) OpenClassResponsibilityButton.Focus();
    }

    private async void OpenGradeResponsibilityClicked(object? sender, RoutedEventArgs args)
    {
        if (_client is not { } client || _school is not { } school || _page != ShellPage.Classes) return;
        if (_classroom is { IsActive: true, GradeId: { } grade, TermId: { } term })
            await ShowStaffResponsibilitiesAsync(client, school, term, "grades", grade, null);
        else await ShowAcademicTargetsAsync(client, school, AcademicTargetKind.GradeStaff);
        if (_client == client && _school == school && OpenGradeResponsibilityButton.IsEffectivelyVisible)
            OpenGradeResponsibilityButton.Focus();
    }

    private async Task ShowStaffResponsibilitiesAsync(ConsoleClient client, School school, string termId, string kind, string targetId, string? accountId,
        string? currentTermName = null, string? targetContext = null)
    {
        if (HasAcademicPage<StaffResponsibilitiesView>() || _client != client || _school != school) return;
        var view = new StaffResponsibilitiesView(client, school, termId, kind, targetId, accountId, currentTermName: currentTermName, targetContext: targetContext)
        {
            SessionExpired = error => AcademicScopeUnavailable(error, client, school)
        };
        if (!await view.ShowInShellAsync(this)) return;
        if (view.RolesChanged && _client == client && _school == school && !_showSchoolOverview)
            await SchoolOverviewWorkspace.RefreshAsync();
    }
}
