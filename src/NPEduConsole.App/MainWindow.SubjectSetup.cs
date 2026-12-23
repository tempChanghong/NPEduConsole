using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Threading;
using Avalonia.Interactivity;
using NPEduConsole.Core;

namespace NPEduConsole.App;

public sealed partial class MainWindow
{
    private async void OpenSubjectSetupClicked(object? sender, RoutedEventArgs args)
    {
        if (_client is not { } client || _school is not { } school ||
            _classroom is not { IsActive: true, TermId: { } termId } room) return;
        if (_page != ShellPage.Classes || _academicPages.Count != 0) return;
        var offset = ClassWorkspaceScroll.Offset;
        await SubjectSetupFlow.OpenAsync(this, client, school, termId, room.Id, [room.Id],
            error => AcademicScopeUnavailable(error, client, school));
        Dispatcher.UIThread.Post(() =>
        {
            if (_client != client || _school != school || _page != ShellPage.Classes || _academicPages.Count != 0 ||
                _classroom?.Id != room.Id || _classroom.TermId != termId || !OpenSubjectSetupButton.IsEffectivelyVisible) return;
            ClassWorkspaceScroll.Offset = offset;
            OpenSubjectSetupButton.BringIntoView();
            OpenSubjectSetupButton.Focus(NavigationMethod.Tab);
        }, DispatcherPriority.Loaded);
    }
}
