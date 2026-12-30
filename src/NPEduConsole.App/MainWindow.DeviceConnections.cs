using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Interactivity;
using Avalonia.Threading;
using NPEduConsole.Core;

namespace NPEduConsole.App;

public sealed partial class MainWindow
{
    private DeviceConnectionsView.Pending _deviceConnectionsPending = new();

    private async void OpenScreenConnectionsClicked(object? sender, RoutedEventArgs args)
    {
        if (sender is not Control anchor || _classroom is not { TermId: { } term } room ||
            room.Screens.SingleOrDefault(screen => screen.Id == _detailScreenId) is not { } screen) return;
        await ShowDeviceConnectionsAsync(anchor, new(term, room.Id, screen.Id, room.Name, screen.Name));
    }

    private async void OpenScreenApprovalClicked(object? sender, RoutedEventArgs args)
    {
        if (_page != ShellPage.Screen || !OpenScreenApprovalButton.IsEffectivelyVisible ||
            _classroom is not { TermId: { } term } room ||
            room.Screens.SingleOrDefault(s => s.Id == _detailScreenId) is not { DeviceOverviewUnavailable: false, Devices.Count: 0 } screen ||
            DeviceDirectory.FindEvidence(_school?.Id, term, room.Id, screen.Id)?.Native.State is not ("AWAITING_PAIRING" or "REPAIR_REQUIRED")) return;
        await ShowDeviceConnectionsAsync(OpenScreenApprovalButton, new(term, room.Id, screen.Id, room.Name, screen.Name), approval: true);
    }

    private async Task ShowDeviceConnectionsAsync(Control anchor, DeviceConnectionsView.InitialTarget? target = null, bool approval = false)
    {
        if (_client is not { } client || _school is not { } school || _academicPages.Count != 0 ||
            _page is not (ShellPage.Devices or ShellPage.Screen)) return;
        var source = _page;
        var view = new DeviceConnectionsView(client, school, target, _deviceConnectionsPending, approval);
        if (target is not null) view.ConnectionExit.Content = "返回大屏详情";
        view.CloseRequested = () => ReturnFromAcademicPage(view);
        view.AccessLost = error =>
        {
            if (_client == client && _school == school && !ReturnToLoginIfExpired(error))
            {
                ReturnFromAcademicPage(view);
                const string message = "当前账号已无法管理本校大屏互联，请重新核对学校和权限。";
                if (source == ShellPage.Devices) DeviceDirectory.ShowNavigationMessage(message);
                else SetWorkspaceMessage(message, isError: true);
            }
        };
        if (!await RunAcademicPageAsync(view, view.CanClose, view.End, view.StartAsync) || _client != client || _school != school) return;
        if (view.Changed && target is not null && _page == ShellPage.Screen && _detailScreenId == target.ScreenId &&
            _classroom?.Id == target.ClassId && _classroom.TermId == target.TermId)
            await Task.WhenAll(SchoolOverviewWorkspace.RefreshAsync(), LoadSchoolAsync(school, target.ClassId, selectDefaultDevice: false));
        else if (view.Changed) await SchoolOverviewWorkspace.RefreshAsync();
        Dispatcher.UIThread.Post(() =>
        {
            if (_client != client || _school != school || _page != source || _academicPages.Count != 0 ||
                target is not null && (_detailScreenId != target.ScreenId || _classroom?.Id != target.ClassId ||
                    _classroom.TermId != target.TermId)) return;
            if (approval && !anchor.IsEffectivelyVisible) anchor = ScreenEvidenceCard;
            if (!anchor.IsEffectivelyVisible || !anchor.IsEffectivelyEnabled) return;
            anchor.BringIntoView();
            anchor.Focus(NavigationMethod.Tab);
        }, DispatcherPriority.Loaded);
    }

    private void CloseDeviceConnections()
    {
        _deviceConnectionsPending = new();
    }
}
