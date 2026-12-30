using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Interactivity;
using NPEduConsole.Core;
using Avalonia.Threading;

namespace NPEduConsole.App;

public sealed partial class MainWindow
{
    private ClassroomActionPolicyView.Pending _classroomActionPending = new();
    private WebsitePolicyView? _websitePolicyView;
    private WebsitePolicyView.Pending _websitePolicyPending = new();

    private async void ClassPolicyClicked(object? sender, RoutedEventArgs args)
    {
        if (sender is not Button anchor || !anchor.IsEffectivelyVisible ||
            _classroom is not { IsActive: true, TermId: { } term } room || _academicPages.Count != 0) return;
        var target = new ClassroomActionTarget(term, "CLASS", room.Id);
        if (anchor == ClassSecurityShortcut || anchor == ScreenSecurityShortcut)
            await ShowClassroomActionPolicyAsync(anchor, target);
        else if (anchor == ClassWebsiteShortcut || anchor == ScreenWebsiteShortcut)
            await ShowWebsitePolicyAsync(anchor, target);
    }

    private bool CanOpenPolicy(ClassroomActionTarget? target)
    {
        if (target is null) return _page == ShellPage.Devices;
        if (_classroom is not { IsActive: true } room || room.TermId != target.TermId ||
            room.Id != target.ScopeId || target.ScopeKind != "CLASS") return false;
        return _page == ShellPage.Classes && !_showClassStudy ||
            _page == ShellPage.Screen && room.Screens.Any(screen => screen.Id == _detailScreenId);
    }

    private void PolicyAccessLost(string message)
    {
        if (_page is ShellPage.Classes or ShellPage.Screen) SetWorkspaceMessage(message, isError: true);
        else DeviceDirectory.ShowNavigationMessage(message);
    }

    private async Task ShowClassroomActionPolicyAsync(Control anchor, ClassroomActionTarget? target = null)
    {
        if (_client is not { } client || _school is not { } school ||
            !CanOpenPolicy(target) || _academicPages.Count != 0) return;
        var view = new ClassroomActionPolicyView(client, school, _classroomActionPending, _policyPendingReceipts);
        view.CloseRequested = () => ReturnFromAcademicPage(view);
        view.AccessLost += error =>
        {
            if (_client == client && _school == school && !ReturnToLoginIfExpired(error))
            {
                ReturnFromAcademicPage(view);
                PolicyAccessLost("当前账号已无法管理本校 NPEduTools 安全策略。请重新核对学校和权限。");
            }
        };
        var exit = PushAcademicPage(view, view.CanClose, view.End);
        await view.StartAsync(target, fromScreen: _page == ShellPage.Screen);
        if (!await exit) return;
        RestoreDevicePolicyEntry(client, school, anchor);
    }

    private void CloseClassroomActionPolicy()
    {
        _classroomActionPending = new();
        _websitePolicyPending = new();
    }

    private async Task ShowWebsitePolicyAsync(Control anchor, ClassroomActionTarget? target = null)
    {
        if (_client is not { } client || _school is not { } school || _websitePolicyView is not null ||
            !CanOpenPolicy(target) || _academicPages.Count != 0) return;
        var view = _websitePolicyView = new WebsitePolicyView(client, school, _websitePolicyPending, _policyPendingReceipts);
        view.CloseRequested = () => ReturnFromAcademicPage(view);
        view.AccessLost += error =>
        {
            if (_client == client && _school == school && !ReturnToLoginIfExpired(error))
            {
                ReturnFromAcademicPage(view);
                PolicyAccessLost("当前账号已无法管理本校网站访问规则。请重新核对学校和权限。");
            }
        };
        var exit = PushAcademicPage(view, view.CanClose, () =>
        {
            view.End();
            if (_websitePolicyView == view) _websitePolicyView = null;
        });
        await view.StartAsync(target, fromScreen: _page == ShellPage.Screen);
        if (!await exit) return;
        RestoreDevicePolicyEntry(client, school, anchor);
    }

    private void RestoreDevicePolicyEntry(NPEduConsole.Core.ConsoleClient client, NPEduConsole.Core.School school, Control anchor)
    {
        Dispatcher.UIThread.Post(() =>
        {
            if (_client != client || _school != school || _page is not (ShellPage.Devices or ShellPage.Classes or ShellPage.Screen) || _academicPages.Count != 0 ||
                !anchor.IsEffectivelyVisible || !anchor.IsEffectivelyEnabled) return;
            anchor.BringIntoView();
            anchor.Focus(NavigationMethod.Tab);
        }, DispatcherPriority.Loaded);
    }
}
