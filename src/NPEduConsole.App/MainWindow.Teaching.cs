using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Interactivity;
using Avalonia.Threading;
using NPEduConsole.Core;

namespace NPEduConsole.App;

public sealed partial class MainWindow
{
    private async void OpenTeachingClicked(object? sender, RoutedEventArgs args)
    {
        if (_client is not { } client || _school is not { } school || _page != ShellPage.Classes || _academicPages.Count != 0 ||
            _classroom is not { IsActive: true, TermId: { } termId } room) return;
        var offset = ClassWorkspaceScroll.Offset;
        if (!await ShowTeachingPageAsync(client, school, termId, room.Id, null)) return;
        Dispatcher.UIThread.Post(() =>
        {
            if (_client != client || _school != school || _page != ShellPage.Classes || _academicPages.Count != 0 ||
                _classroom?.Id != room.Id || _classroom.TermId != termId || !OpenTeachingButton.IsEffectivelyVisible) return;
            ClassWorkspaceScroll.Offset = offset;
            OpenTeachingButton.BringIntoView();
            OpenTeachingButton.Focus(NavigationMethod.Tab);
        }, DispatcherPriority.Loaded);
    }

    internal async Task<bool> ShowTeachingPageAsync(ConsoleClient client, School school, string termId, string workspace,
        string? subject, string? account = null, bool courseGroup = false, string? termName = null, bool fromOverview = false, string? batchGrade = null)
    {
        if (_client != client || _school != school) return false;
        var view = new TeachingView(client, school, termId, workspace, subject, account, courseGroup, termName: termName);
        if (batchGrade is not null) view.UseBatch(batchGrade);
        if (fromOverview) view.CloseTeachingButton.Content = "返回待办";
        else if (_academicPages.TryPeek(out var parent))
        {
            if (parent.Content is GradeStaffingView) view.CloseTeachingButton.Content = "返回年级任课表";
            if (parent.Content is AcademicTargetView) view.CloseTeachingButton.Content = "返回班级列表";
            if (parent.Content is TeacherAllocationView) view.CloseTeachingButton.Content = "返回教师分配";
            if (parent.Content is TeacherAccountsView) view.CloseTeachingButton.Content = "返回教师目录";
        }
        view.SessionExpired += error => AcademicScopeUnavailable(error, client, school);
        view.AuthorizationLost += error => AcademicScopeUnavailable(error, client, school);
        view.CloseRequested = () => ReturnFromAcademicPage(view);
        return await RunAcademicPageAsync(view, view.CanClose, view.End, view.StartAsync);
    }
}
