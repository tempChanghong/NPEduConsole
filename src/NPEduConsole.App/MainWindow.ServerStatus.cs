using System.Globalization;
using Avalonia.Automation;
using Avalonia.Controls;
using Avalonia.Interactivity;
using Avalonia.Threading;
using NPEduConsole.Core;

namespace NPEduConsole.App;

public sealed partial class MainWindow
{
    private readonly DispatcherTimer _schoolStatusTimer = new() { Interval = TimeSpan.FromSeconds(60) };
    private CancellationTokenSource? _schoolStatusRequest;
    private ServerStatus? _schoolStatus;
    private ConsoleApiException? _schoolStatusError;
    private ServerStatusView? _schoolStatusPage;

    private void PollSchoolServerStatus(object? sender, EventArgs args) => _ = RefreshSchoolServerStatusAsync();

    private async Task RefreshSchoolServerStatusAsync()
    {
        if (_client is not { } client || _schoolStatusRequest is not null) return;
        _schoolStatusTimer.Stop();
        using var request = new CancellationTokenSource();
        _schoolStatusRequest = request;
        _schoolStatusError = null;
        RenderSchoolServerStatus();
        try
        {
            var status = await client.GetServerStatusAsync(request.Token);
            if (_schoolStatusRequest == request) _schoolStatus = status;
        }
        catch (OperationCanceledException) when (request.IsCancellationRequested) { }
        catch (ConsoleApiException error)
        {
            if (_schoolStatusRequest == request)
            {
                _schoolStatus = null;
                _schoolStatusError = error;
            }
        }
        finally
        {
            if (_schoolStatusRequest == request)
            {
                _schoolStatusRequest = null;
                RenderSchoolServerStatus();
                _schoolStatusTimer.Start();
            }
        }
    }

    private async void OpenSchoolServerStatusClicked(object? sender, RoutedEventArgs args)
    {
        if (_client is not { } client || _academicPages.Count != 0 || sender is not Button source) return;
        var page = _schoolStatusPage = new ServerStatusView(() => _ = RefreshSchoolServerStatusAsync());
        page.ReturnRequested += () => ReturnFromAcademicPage(page);
        page.StatusReturn.Content = source == SchoolAuditWorkspace.ServerStatusButton ? "返回操作记录" : "返回";
        RenderSchoolServerStatus();
        var returned = await PushAcademicPage(page, () => true, () =>
        {
            if (_schoolStatusPage == page) _schoolStatusPage = null;
            page.End();
        });
        if (returned && _client == client && source.IsEffectivelyVisible) source.Focus();
    }

    private void ResetSchoolServerStatus()
    {
        _schoolStatusTimer.Stop();
        var request = _schoolStatusRequest;
        _schoolStatusRequest = null;
        request?.Cancel();
        _schoolStatus = null;
        _schoolStatusError = null;
        RenderSchoolServerStatus();
    }

    private void RenderSchoolServerStatus()
    {
        bool checking = _schoolStatusRequest is not null;
        (string label, bool warning) = checking ? (_schoolStatus is null ? "检查中…" : "正在刷新…", GetSchoolStatusSummary().Warning) : GetSchoolStatusSummary();
        SchoolAuditWorkspace.SetServiceState(label, warning);
        ServerRailLabel.Text = warning ? "注意" : "状态";
        ServerRailLabel.Classes.Set("school-server-warning", warning);
        SchoolServerStatusSummary.Text = label;
        SchoolServerStatusSummary.Classes.Set("school-server-warning", warning);
        string? description = _schoolStatusError?.Message;
        if (description is null && _schoolStatus is { } status)
            description = "上次检查 " + status.CheckedAt.ToLocalTime().ToString("yyyy-MM-dd HH:mm:ss", CultureInfo.InvariantCulture);
        ToolTip.SetTip(OpenSchoolServerStatusButton, description is null ? label : $"{label} · {description}");
        AutomationProperties.SetHelpText(OpenSchoolServerStatusButton, description is null ? label : $"{label}。{description}");
        _schoolStatusPage?.PresentSchoolStatus(_schoolStatus, _schoolStatusError?.Message, checking);
    }

    private (string Label, bool Warning) GetSchoolStatusSummary()
    {
        if (_schoolStatusError is { } error)
            return error.Code switch
            {
                "SCHOOL_STATUS_UNSUPPORTED" => ("此服务器不支持状态查询", false),
                "SCHOOL_STATUS_FORBIDDEN" => ("无状态查看权限", true),
                "SCHOOL_STATUS_SESSION_UNVERIFIED" => ("暂无法核实登录", true),
                "OPS_CONNECTION" => ("服务器暂不可达", true),
                "OPS_TIMEOUT" => ("检查超时", true),
                _ => ("检查失败", true)
            };

        return _schoolStatus is null ? ("等待检查", false) : ServerStatusView.Summarize(_schoolStatus);
    }
}
