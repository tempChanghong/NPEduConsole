using Avalonia.Controls;
using Avalonia.Interactivity;
using Avalonia.Threading;
using NPEduConsole.Core;
using CoreScreen = NPEduConsole.Core.Screen;

namespace NPEduConsole.App;

public sealed partial class MainWindow
{
    private async void OpenScreenFieldClicked(object? sender, RoutedEventArgs args)
    {
        if (_classroom is { } room && room.Screens.SingleOrDefault(row => row.Id == _detailScreenId) is { } screen && sender is Control anchor)
            await ShowScreenFieldAsync(room, screen, anchor);
    }

    private async Task ShowScreenFieldAsync(Classroom room, CoreScreen screen, Control anchor)
    {
        if (_client is not { } client || _school is not { } school || room.TermId is not { } term || _academicPages.Count != 0) return;
        var device = _device is { } choice && choice.ScreenId == screen.Id ? screen.Devices.FirstOrDefault(row => row.Id == choice.Device.Id) : null;
        device ??= screen.Devices.Count == 1 ? screen.Devices[0] : null;
        if (device is null && screen.Devices.Count > 0)
        {
            SetWorkspaceMessage("请先选择这台大屏的原生设备。", isError: false);
            return;
        }

        var scope = new DeviceFieldScope(school.Id, term, room.Id, screen.Id, device?.Id ?? "");
        var view = new DeviceFieldActionView(client, scope, school.Name, room.Name, screen.Name, device?.Name ?? "暂无配对")
        {
            SessionExpired = error => { if (_client == client && _school == school) ReturnToLoginIfExpired(error); }
        };
        if (await ShowDeviceFieldActionAsync(view))
            await RestoreDeviceEvidenceSourceAsync(client, school, room, screen.Id, anchor, view.Revoked);
    }

    internal async Task<bool> ShowDeviceFieldActionAsync(DeviceFieldActionView view)
    {
        view.Journal = _deviceOperationJournal;
        view.CloseRequested = () => ReturnFromAcademicPage(view);
        view.OpenReportsPage = reports => ShowsAcademicPage(view) ? ShowDeviceRunReportsAsync(reports) : Task.FromResult(false);
        return await RunAcademicPageAsync(view, view.CanClose, view.End, view.StartAsync);
    }

    private async Task RestoreDeviceEvidenceSourceAsync(ConsoleClient client, School school, Classroom room, string bindingId,
        Control anchor, bool revoked)
    {
        if (!StillAtSource()) return;
        if (revoked) await LoadSchoolAsync(school, room.Id, selectDefaultDevice: false);
        Dispatcher.UIThread.Post(() =>
        {
            if (!StillAtSource()) return;
            if (anchor.IsEffectivelyVisible && anchor.IsEffectivelyEnabled && anchor.Focus()) anchor.BringIntoView();
            else if (_overviewScreenCards.TryGetValue(bindingId, out var card)) { card.BringIntoView(); card.Focus(); }
        }, DispatcherPriority.Loaded);

        bool StillAtSource() => _client == client && _school == school && _page == ShellPage.Screen &&
            _classroom?.Id == room.Id && _classroom.TermId == room.TermId && _detailScreenId == bindingId && _academicPages.Count == 0;
    }
}
