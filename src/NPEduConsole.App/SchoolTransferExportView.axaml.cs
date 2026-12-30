using System.Diagnostics;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Interactivity;
using Avalonia.Platform.Storage;
using Avalonia.Threading;
using NPEduConsole.Core;

namespace NPEduConsole.App;

public sealed partial class SchoolTransferExportView : SchoolWorkspacePage
{
    private readonly CancellationTokenSource _lifetime = new();
    private ConsoleClient _client = null!;
    private School _school = null!;
    private SchoolTransferReadiness? _readiness;
    private bool _busy, _closed, _writing, _compact, _visitedFields;
    private TextBox? _focusAfterValidation;

    public SchoolTransferExportView()
    {
        InitializeComponent();
        SizeChanged += (_, e) =>
        {
            _compact = e.NewSize.Width < 900 || e.NewSize.Height < 510;
            ArrangeExport(e.NewSize.Width);
            UpdatePrimary();
        };
        TransferExportFields.GotFocus += (_, _) =>
        {
            _visitedFields = true;
            UpdatePrimary();
        };
        Loaded += (_, _) => TransferExportClose.Focus(NavigationMethod.Tab);
        KeyDown += (_, e) =>
        {
            if (e.Key != Key.Escape) return;
            e.Handled = true;
            Close();
        };
    }

    internal SchoolTransferExportView(ConsoleClient client, School school) : this()
    {
        _client = client;
        _school = school;
        TransferExportScope.Text = $"{school.Name}  ·  源服务器  {client.ServerUri.AbsoluteUri.TrimEnd('/')}";
    }

    internal override Task StartAsync() => RunAsync(LoadAsync);

    internal override bool CanClose()
    {
        if (!_writing) return true;
        TransferExportNotice.Text = "正在保存迁移包，请等保存完成后再离开。";
        return false;
    }

    internal override void End()
    {
        if (_closed) return;
        _closed = true;
        _lifetime.Cancel();
        ClearSecrets();
        if (!_busy) _lifetime.Dispose();
    }

    internal Func<string, Task<string?>>? ChooseSavePath { get; init; }

    private async Task LoadAsync()
    {
        _readiness = null;
        ClearSecrets();
        Render();
        TransferExportCounts.Text = "正在核对这所学校…";
        TransferExportRetained.Text = "";
        TransferExportNotice.Text = "";
        var readiness = await _client.GetSchoolTransferReadinessAsync(_school.Id, _lifetime.Token);
        if (_closed) return;
        _readiness = readiness;
        TransferExportScope.Text = $"{readiness.School.Name}（{readiness.School.Code}） · 源服务器  {_client.ServerUri.AbsoluteUri.TrimEnd('/')}";
        int Count(string key) => readiness.Counts.GetValueOrDefault(key);
        TransferSpaces.Text = Count("workspaces").ToString("N0");
        TransferStudents.Text = Count("students").ToString("N0");
        TransferAccounts.Text = Count("accounts").ToString("N0");
        TransferScreens.Text = Count("screens").ToString("N0");
        TransferExportCounts.Text = $"{Count("terms")} 个学期、{Count("publications")} 条作业或通知、{Count("studySettings")} 条自习策略、" +
            $"{Count("seatVersions")} 个座位图版本（{Count("seatImages")} 个有图）、{Count("portableClassCredentials")} 份可沿用的班级口令。";
        TransferExportRetained.Text = $"{readiness.Retained.Photos} 张自习照片，{readiness.Retained.ExitEvents} 条退出记录。";
        TransferExportNotice.Text = readiness.HasActiveTerm == false ? "整校迁出需有一个启用学期。请先在学期管理核对。" :
            readiness.Role == "ADMIN" ? "管理员可核对迁出范围。请由学校所有者导出迁移包。" :
            readiness.ReauthMethod == "UNAVAILABLE" ? "此身份提供方暂无法核实本次重新认证。普通登录仍可用，请由本校有效的本地所有者办理，或联系运维配置认证。" : "";
    }

    private async void Refresh(object? sender, RoutedEventArgs e) => await RunAsync(LoadAsync);
    private void CloseClicked(object? sender, RoutedEventArgs e) => Close();
    private async void Export(object? sender, RoutedEventArgs e)
    {
        if (_busy || _closed) return;
        if (_compact && !_visitedFields)
        {
            var first = TransferExportPin.IsVisible ? TransferExportPin : TransferExportPassword;
            FocusVerification(first);
            return;
        }
        await RunAsync(ExportAsync);
    }

    private void FocusVerification(TextBox field)
    {
        field.Focus(NavigationMethod.Tab);
        // An inline error can shrink the viewport after focus moves.
        Dispatcher.UIThread.Post(() =>
        {
            if (_closed || !field.IsFocused) return;
            if (TransferExportFields.Bounds.Height <= TransferExportScroll.Viewport.Height)
                TransferExportFields.BringIntoView();
            else field.BringIntoView();
        }, DispatcherPriority.Loaded);
    }

    private async Task ExportAsync()
    {
        if (_readiness is not { Role: "OWNER" } readiness || readiness.HasActiveTerm == false ||
            readiness.ReauthMethod is not ("PIN" or "OAUTH")) return;
        var secret = TransferExportPassword.Text ?? "";
        var pin = TransferExportPin.Text ?? "";
        if (readiness.ReauthMethod == "PIN" && (pin.Length is < 4 or > 8 || !pin.All(char.IsAsciiDigit)))
        {
            TransferExportNotice.Text = "所有者 PIN 需为 4 至 8 位数字。";
            _focusAfterValidation = TransferExportPin;
            return;
        }
        if (secret.Length is < 12 or > 256)
        {
            TransferExportNotice.Text = "请为迁移包设置 12 至 256 个字符的口令。";
            _focusAfterValidation = TransferExportPassword;
            return;
        }
        var suggested = $"{readiness.School.Code}-{DateTime.Today:yyyy-MM-dd}.npcw-transfer";
        var path = ChooseSavePath is { } choose ? await choose(suggested) : await PickSavePathAsync(suggested);
        if (path is null || _closed) return;
        ClearSecrets();
        var requestId = Guid.NewGuid();
        ExportVerification? verification = null;
        if (readiness.ReauthMethod == "OAUTH")
        {
            verification = await _client.BeginTransferReauthenticationAsync(_school.Id, requestId, _lifetime.Token);
            if (_closed) return;
            TransferExportNotice.Text = "请在浏览器重新验证同一所有者身份。验证通过后，将生成本次迁移包。";
            Process.Start(new ProcessStartInfo(new Uri(_client.ServerUri, verification.BrowserPath).AbsoluteUri) { UseShellExecute = true });
            await WaitForVerificationAsync(verification);
        }
        if (_closed) return;
        _writing = true;
        TransferExportClose.IsEnabled = false;
        TransferExportNotice.Text = "正在生成加密迁移包…";
        await _client.SaveSchoolTransferAsync(_school.Id, requestId, secret, readiness.ReauthMethod == "PIN" ? pin : null,
            verification, path, _lifetime.Token);
        if (!_closed) TransferExportNotice.Text = $"已保存 {Path.GetFileName(path)}。请分开保管迁移包和口令。";
    }

    private async Task WaitForVerificationAsync(ExportVerification verification)
    {
        var elapsed = Stopwatch.StartNew();
        while (elapsed.Elapsed < TimeSpan.FromSeconds(verification.ExpiresIn))
        {
            var status = await _client.ReadTransferReauthenticationAsync(_school.Id, verification, _lifetime.Token);
            if (status == "VERIFIED") return;
            if (status is not ("PENDING" or "AUTHENTICATING" or "VERIFYING")) break;
            await Task.Delay(TimeSpan.FromSeconds(2), _lifetime.Token);
        }
        throw new ConsoleApiException(428, "未能确认所有者身份，请重新发起导出。");
    }

    private async Task<string?> PickSavePathAsync(string name)
    {
        if (TopLevel.GetTopLevel(this) is not { } host) return null;
        using var file = await host.StorageProvider.SaveFilePickerAsync(new()
        {
            Title = "保存学校迁移包", SuggestedFileName = name, DefaultExtension = "npcw-transfer",
            FileTypeChoices = [new FilePickerFileType("学校迁移包") { Patterns = ["*.npcw-transfer"] }],
        });
        return file?.TryGetLocalPath();
    }

    private void ClearSecrets()
    {
        TransferExportPin.Clear();
        TransferExportPassword.Clear();
        _visitedFields = false;
    }

    private void UpdatePrimary() => TransferExportPrimary.Content =
        _compact && !_visitedFields ? "填写验证信息" : "选择位置并导出…";

    private void ArrangeExport(double width)
    {
        bool wide = width >= 900;
        Grid.SetColumn(TransferExportFields, wide ? 1 : 0);
        Grid.SetRow(TransferExportFields, wide ? 0 : 1);
        TransferExportFields.Width = wide ? 358 : double.NaN;
        TransferExportFields.Margin = wide ? new Avalonia.Thickness(10, 0, 0, 0) : new Avalonia.Thickness(0, 10, 0, 0);
        TransferSummary.Columns = width < 530 ? 2 : 4;
        bool paired = !wide && width >= 530 && TransferExportPin.IsVisible;
        Grid.SetColumnSpan(ExportPinGroup, paired ? 1 : 2);
        Grid.SetColumnSpan(ExportPasswordGroup, paired ? 1 : 2);
        Grid.SetColumn(ExportPasswordGroup, paired ? 1 : 0);
        Grid.SetRow(ExportPasswordGroup, paired ? 0 : 1);
        ExportPasswordGroup.Margin = !paired && TransferExportPin.IsVisible ? new Avalonia.Thickness(0, 8, 0, 0) : default;
    }

    private void Render()
    {
        if (_closed) return;
        var canExport = _readiness is { Role: "OWNER", ReauthMethod: "PIN" or "OAUTH" } && _readiness.HasActiveTerm != false;
        UpdatePrimary();
        TransferSummary.IsVisible = _readiness is not null;
        TransferExportFields.IsVisible = TransferExportPrimary.IsVisible = canExport;
        TransferExportPin.IsVisible = _readiness?.ReauthMethod == "PIN";
        ArrangeExport(Bounds.Width);
        TransferExportMethod.Text = _readiness?.ReauthMethod == "OAUTH" ? "导出时会在浏览器重新核验同一所有者身份。" :
            "请为迁移包设置独立口令，迁入时需要使用。";
        TransferExportContent.IsEnabled = TransferExportPrimary.IsEnabled = TransferExportRefresh.IsEnabled = !_busy;
    }

    private async Task RunAsync(Func<Task> work)
    {
        if (_closed || _busy) return;
        _busy = true;
        Render();
        try { await work(); }
        catch (OperationCanceledException)
        {
            if (!_closed) TransferExportNotice.Text = "操作已取消，请核对迁移包的保存状态。";
        }
        catch (ConsoleApiException error)
        {
            if (!_closed)
            {
                if (error.StatusCode is 401 or 403)
                {
                    _readiness = null;
                    ClearSecrets();
                    TransferExportCounts.Text = TransferExportRetained.Text = "";
                    if (error.StatusCode == 401 || error.Code == "SCHOOL_ADMIN_REQUIRED")
                        SessionExpired?.Invoke(error);
                    if (_closed) return;
                }
                TransferExportNotice.Text = error.Message;
            }
        }
        catch (Exception error) when (error is System.ComponentModel.Win32Exception or IOException or UnauthorizedAccessException)
        {
            if (!_closed) TransferExportNotice.Text = "未保存迁移包。请检查浏览器、文件访问权限，或选择一个尚未使用的文件名。";
        }
        finally
        {
            _writing = _busy = false;
            if (_closed) _lifetime.Dispose();
            else
            {
                TransferExportClose.IsEnabled = true;
                Render();
                if (_focusAfterValidation is { } field)
                {
                    _focusAfterValidation = null;
                    FocusVerification(field);
                }
            }
        }
    }
}
