using System.Diagnostics;
using System.Runtime.CompilerServices;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Interactivity;
using Avalonia.Threading;
using NPEduConsole.Core;

namespace NPEduConsole.App;

public sealed partial class DeviceFieldActionView : UserControl
{
    private sealed class Operation(DeviceFieldRequest request)
    {
        internal DeviceFieldRequest Request { get; } = request;
        internal DeviceFieldResult? Receipt { get; set; }
        internal bool Restored => Request.ReviewToken.Length == 0;
        internal bool CheckedMissing { get; set; }
        internal long CheckedAt { get; set; }
    }

    private static readonly ConditionalWeakTable<ConsoleClient, Dictionary<(DeviceFieldScope, string), Operation>> Requests = new();
    private readonly ConsoleClient _client = null!;
    private DeviceFieldScope _scope = null!;
    private bool _lookupOnly;
    private readonly CancellationTokenSource _lifetime = new();
    private readonly DispatcherTimer _timer = new() { Interval = TimeSpan.FromSeconds(2) };
    private (string School, string Classroom, string Screen) _context;
    private bool _fromReports;
    private DeviceFieldState? _state;
    private DeviceFieldRequest? _confirm;
    private string _targetLabel = "";
    private string _originalDevice = "";
    private long _checkedAt;
    private bool _closed, _busy, _posting, _forbidden, _openingReports;

    public DeviceFieldActionView() => InitializeComponent();

    internal DeviceFieldActionView(ConsoleClient client, DeviceFieldScope scope, string school, string classroom, string screen,
        string device, bool fromReports = false) : this()
    {
        _client = client;
        _scope = scope;
        _lookupOnly = scope.DeviceId.Length == 0;
        _context = (school, classroom, screen);
        _fromReports = fromReports;
        if (fromReports) FieldReturn.Content = "返回运行报告";
        _originalDevice = device;
        FieldTargetName.Text = _targetLabel = $"{school} · {classroom} · {screen}";
        FieldConfirmation.Approved += async (_, _) =>
        {
            if (_confirm is not { } request) return;
            _confirm = null;
            await BeginAsync(request);
            if (!_closed) FieldRead.Focus();
        };
        FieldConfirmation.Dismissed += (_, _) =>
        {
            _confirm = null;
            Render();
            Dispatcher.UIThread.Post(() =>
            {
                if (!_closed && _confirm is null && FieldRevoke.IsEffectivelyVisible && FieldRevoke.IsEffectivelyEnabled)
                {
                    FieldRevoke.BringIntoView();
                    FieldRevoke.Focus(NavigationMethod.Tab);
                }
            }, DispatcherPriority.Loaded);
        };
        SizeChanged += (_, _) => Arrange();
        _timer.Tick += async (_, _) =>
        {
            if (_closed || _busy || _openingReports || _confirm is not null || _forbidden) return;
            if (FindOperation("RESUME")?.Receipt is { ExpiresAt: { } expiry } current &&
                (current.Outcome == "QUEUED" || current is { Outcome: "ACCEPTED", SampleAt: null } && DateTimeOffset.UtcNow < expiry.AddSeconds(20)))
                await RunAsync(ReadAsync);
            else Render();
        };
        Render();
    }

    internal async Task StartAsync()
    {
        Arrange();
        await RunAsync(ReadAsync);
        if (!_closed) _timer.Start();
    }

    internal bool CanClose()
    {
        if (!_posting) return true;
        FieldNotice.Text = "原请求正在提交，请等服务器响应后再离开。";
        return false;
    }

    internal void End()
    {
        if (_closed) return;
        _closed = true;
        _timer.Stop();
        _lifetime.Cancel();
        _lifetime.Dispose();
        _state = null;
        _confirm = null;
        FieldConfirmation.Clear();
    }

    internal DeviceOperationJournal Journal { private get; set; } = new(null);
    private DeviceOperationScope? _journalScope;
    internal static DeviceOperationScope JournalKey(DeviceOperationOwner owner, DeviceFieldScope scope) =>
        new(owner.Server, owner.AccountId, scope.SchoolId, System.Text.Json.JsonSerializer.Serialize(
            new { scope.TermId, scope.ClassId, scope.BindingId }), "field-action");

    internal Action? CloseRequested { get; set; }
    internal Func<DeviceRunReportsView, Task<bool>>? OpenReportsPage { get; set; }
    internal Action<ConsoleApiException>? SessionExpired { get; init; }
    internal bool Revoked { get; private set; }
    private Dictionary<(DeviceFieldScope, string), Operation> Operations => Requests.GetOrCreateValue(_client);
    private Operation? FindOperation(string action) => Operations.GetValueOrDefault((_scope, action));
    private Operation? Pending => FindOperation("RESUME") is { Receipt: null } resume ? resume :
        FindOperation("REVOKE") is { Receipt: null } revoke ? revoke : null;

    private async void ReadClicked(object? sender, RoutedEventArgs args) => await RunAsync(ReadAsync);
    private async void ReportsClicked(object? sender, RoutedEventArgs args)
    {
        if (_closed || _busy || _forbidden || _confirm is not null || _openingReports || OpenReportsPage is not { } open) return;
        var reports = new DeviceRunReportsView(_client, _scope, _context.School, _context.Classroom, _context.Screen,
            _state?.Target.DeviceName ?? _originalDevice, FindOperation("RESUME")?.Receipt, fromField: true)
        { SessionExpired = HandleAccessLoss };
        _openingReports = true;
        Render();
        bool returned = false;
        try
        {
            returned = await open(reports);
            if (returned && !_closed) await RunAsync(ReadAsync);
        }
        finally
        {
            _openingReports = false;
            if (!_closed) Render();
        }
        if (returned && !_closed && FieldReports.IsEffectivelyEnabled) FieldReports.Focus(NavigationMethod.Tab);
    }
    private async void VerifyClicked(object? sender, RoutedEventArgs args)
    {
        if (Pending is { } pending) await RunAsync(() => VerifyAsync(pending));
    }
    private async void RetryClicked(object? sender, RoutedEventArgs args)
    {
        if (Pending is { CheckedMissing: true, Restored: false } pending) await RunAsync(async () =>
        {
            await VerifyAsync(pending);
            if (!_closed && pending.CheckedMissing && Journal.Read(_journalScope!)?.RequestId == pending.Request.Id)
                await SubmitAsync(pending, retry: true);
        });
    }
    private async void ForgetClicked(object? sender, RoutedEventArgs args)
    {
        if (Pending is not { CheckedMissing: true, Restored: true } pending) return;
        await RunAsync(async () =>
        {
            await VerifyAsync(pending);
            if (_closed || !pending.CheckedMissing) return;
            Forget(pending);
            await ReadAsync();
        });
    }
    private async void ResumeClicked(object? sender, RoutedEventArgs args)
    {
        if (FieldResume.IsEnabled && _state is { Resume.ReviewToken: { } proof } state)
            await BeginAsync(new(_scope, state.Target.BindingRevision, "RESUME", proof, Guid.NewGuid()));
    }
    private void RevokeClicked(object? sender, RoutedEventArgs args)
    {
        if (!FieldRevoke.IsEnabled || _state is not { Revoke.ReviewToken: { } proof } state) return;
        _confirm = new(_scope, state.Target.BindingRevision, "REVOKE", proof, Guid.NewGuid());
        FieldConfirmation.Present($"{_targetLabel}\n原生设备 {state.Target.DeviceName}（{_scope.DeviceId}）",
            "旧凭据下次连接会被拒绝。现场按原流程重新配对。离线设备是否还在本地运行需到教室核对。");
        Render();
        Dispatcher.UIThread.Post(() => { if (!_closed && _confirm is not null) FieldConfirmation.BringIntoView(); }, DispatcherPriority.Loaded);
    }
    private void ReturnClicked(object? sender, RoutedEventArgs args)
    {
        if (_confirm is not null) FieldConfirmation.Dismiss();
        else CloseRequested?.Invoke();
    }

    private Task BeginAsync(DeviceFieldRequest request) => RunAsync(async () =>
    {
        if (_lookupOnly || Pending is not null || _journalScope is null) return;
        if (!Journal.Reserve(_journalScope, new(request.Id, Guid.Parse(request.Scope.DeviceId),
            request.ExpectedBindingRevision, Action: request.Action)))
        {
            await ReadAsync();
            return;
        }
        var operation = new Operation(request);
        Operations[(_scope, request.Action)] = operation;
        await SubmitAsync(operation);
    });

    private void Forget(Operation operation)
    {
        Journal.Remove(_journalScope!, operation.Request.Id);
        Operations.Remove((_scope, operation.Request.Action));
    }

    private async Task SubmitAsync(Operation operation, bool retry = false)
    {
        operation.CheckedMissing = false;
        try
        {
            _posting = true;
            DeviceFieldResult receipt;
            try { receipt = await _client.SubmitDeviceFieldActionAsync(operation.Request, _lifetime.Token); }
            finally { _posting = false; }
            if (!_closed) Record(operation, receipt);
        }
        catch (ConsoleApiException error) when (error.StatusCode is 0 or 408 or >= 500)
        {
            if (_closed) return;
            FieldNotice.Text = "成功响应未收到，正在只读核对本人请求。";
            await VerifyAsync(operation);
            return;
        }
        catch (ConsoleApiException error)
        {
            if (error.Code == "IDEMPOTENCY_CONFLICT" || retry && error.StatusCode != 409) throw;
            Forget(operation);
            if (error.StatusCode != 409 || _closed) throw;
            FieldNotice.Text = error.Message;
            await ReadStateAsync();
            return;
        }
        if (!_closed) await ReadStateAsync();
    }

    private async Task VerifyAsync(Operation operation)
    {
        operation.CheckedMissing = false;
        var result = await _client.ReadDeviceFieldResultAsync(operation.Request, _lifetime.Token);
        if (_closed) return;
        if (result is null)
        {
            if (operation.Receipt is null)
            {
                operation.CheckedMissing = true;
                FieldNotice.Text = operation.Restored ? "暂未查到原申请。可继续核对，移除本机记录不会撤销服务器操作。" : "暂未找到本人回执。可继续核对，或沿用原编号和原目标重试。";
            }
            return;
        }
        Record(operation, result);
        await ReadStateAsync();
    }

    private void Record(Operation operation, DeviceFieldResult result)
    {
        if (operation.Receipt is null) Journal.Remove(_journalScope!, operation.Request.Id);
        operation.Receipt = result;
        operation.CheckedMissing = false;
        operation.CheckedAt = Stopwatch.GetTimestamp();
        Revoked |= result.Outcome == "REVOKED";
        FieldNotice.Text = "已核对本账号的办理回执。";
    }

    private async Task ReadAsync()
    {
        FieldNotice.Text = "";
        if (_journalScope is null)
        {
            var owner = await _client.IdentifyDeviceOperationOwnerAsync(_lifetime.Token);
            if (_closed) return;
            _journalScope = JournalKey(owner, _scope);
        }
        if (Pending is null && Journal.Read(_journalScope) is { } entry)
        {
            // A successful revoke may already have removed the original device from the directory.
            // Resolve its request against that device only. Never redirect a write to a replacement.
            if (!Guid.TryParse(_scope.DeviceId, out var id) || entry.DeviceId != id)
            {
                _lookupOnly = true;
                _scope = _scope with { DeviceId = entry.DeviceId.ToString("D") };
                _state = null;
                _originalDevice = "原申请设备（仅核对回执）";
            }
            Operations[(_scope, entry.Action!)] = new(new(_scope, entry.BindingRevision, entry.Action!, "", entry.RequestId));
        }
        if (Pending is { } pending) { await VerifyAsync(pending); return; }
        if (_lookupOnly && _scope.DeviceId.Length == 0)
        {
            FieldNotice.Text = "本机没有这块屏的待核对申请。";
            return;
        }
        await ReadStateAsync();
        foreach (string action in new[] { "RESUME", "REVOKE" })
        {
            if (_closed) return;
            if (FindOperation(action) is not { Receipt: not null } operation) continue;
            if (await _client.ReadDeviceFieldResultAsync(operation.Request, _lifetime.Token) is { } result && !_closed)
                Record(operation, result);
        }
    }

    private async Task ReadStateAsync()
    {
        if (_lookupOnly) return;
        _checkedAt = Stopwatch.GetTimestamp();
        _state = null;
        try
        {
            var state = await _client.ReadDeviceFieldStateAsync(_scope, _lifetime.Token);
            if (!_closed) _state = state;
        }
        catch (ConsoleApiException error) when (error.Code == "BINDING_CHANGED" || error.StatusCode == 404)
        { if (!_closed) FieldNotice.Text = "原设备或大屏归属已变化，请返回设备目录重新定位。"; }
    }

    private async Task RunAsync(Func<Task> work)
    {
        if (_busy || _closed || _forbidden) return;
        _busy = true;
        Render();
        try { await work(); }
        catch (OperationCanceledException) when (_closed) { }
        catch (Exception error) when (DeviceOperationJournal.IsAccessError(error))
        {
            _state = null;
            if (!_closed) FieldNotice.Text = "无法读写本机核对记录。请检查存储后刷新，勿重复提交。";
        }
        catch (ConsoleApiException error)
        {
            if (_closed) return;
            if (error.StatusCode is 401 or 403) HandleAccessLoss(error);
            if (!_closed) FieldNotice.Text = error.Message;
        }
        finally { _busy = false; if (!_closed) Render(); }
    }

    private void HandleAccessLoss(ConsoleApiException error)
    {
        if (_closed || _forbidden) return;
        _forbidden = true;
        _state = null;
        _confirm = null;
        FieldConfirmation.Clear();
        FieldNotice.Text = error.Message;
        Render();
        SessionExpired?.Invoke(error);
    }

    private void Render()
    {
        var target = _state?.Target;
        var resume = _state?.Resume;
        var pending = Pending;
        bool available = !_busy && !_openingReports && !_forbidden && _confirm is null;
        bool fresh = _checkedAt != 0 && Stopwatch.GetElapsedTime(_checkedAt) < TimeSpan.FromSeconds(12);
        FieldDeviceName.Text = _forbidden ? "原生设备信息暂不可读" :
            $"原生设备 {target?.DeviceName ?? _originalDevice} · 最近联系 {Stamp(target?.LastSeenAt)}";
        FieldIdentifiers.Text = _forbidden ? "" : $"大屏绑定 {_scope.BindingId} · 原生设备 {_scope.DeviceId}" +
            (target is null ? "" : $" · 绑定版本 {target.BindingRevision}");
        FieldWindow.Text = resume?.Window is { } window
            ? $"{(resume.Mode == "Exam" ? "考试" : "日常")} · {window.Label}（学校时间） · 证据 {Stamp(resume.ObservedAt)}"
            : "暂无可核对的当前场次";
        FieldResumeReason.Text = _state is null ? "读取当前设备状态后可核对恢复条件。" : !fresh && resume?.ReviewToken is not null
            ? "恢复条件已过期，请刷新。" : ResumeReason(resume!);
        if (resume?.CurrentSamplingAt is { } active)
            FieldResumeReason.Text += fresh ? $"\n核对时有本屏定时采样 · {Stamp(active)}" : $"\n上次采样证据 · {Stamp(active)}；当前待核对。";
        FieldAuthorizationState.Text = _state?.CurrentDevice is { } occupant && occupant.DeviceId != _scope.DeviceId
            ? $"原设备 {target!.DeviceName} 已不是当前配对。现为 {occupant.DeviceName}（{occupant.DeviceId}），请返回并明确选中新设备。"
            : target?.State switch { "ACTIVE" => "原生授权有效，设备离线时仍可撤销。", "REVOKED" => "原配对的授权已撤销。",
                "EXPIRED" => "原配对的凭据已到期。", "INVALIDATED" => "原配对已失效。", _ => "授权状态待核对。" };
        FieldResumeReceipt.Text = _forbidden ? "" : Describe(FindOperation("RESUME"));
        FieldRevokeReceipt.Text = _forbidden ? "" : Describe(FindOperation("REVOKE"));
        FieldResume.IsEnabled = available && pending is null && fresh && resume?.ReviewToken is not null;
        FieldRevoke.IsEnabled = available && pending is null && _state?.Revoke.ReviewToken is not null;
        FieldRead.IsVisible = _confirm is null;
        FieldRead.Content = _lookupOnly ? "核对原申请" : "刷新现场状态与回执";
        FieldResume.IsVisible = !_lookupOnly;
        FieldRevoke.IsVisible = !_lookupOnly && _confirm is null;
        FieldReports.IsVisible = !_lookupOnly && !_fromReports && _confirm is null;
        FieldReports.IsEnabled = available && !_lookupOnly;
        if (_lookupOnly)
        {
            FieldResumeReason.Text = "当前配对已变化。仅核对原设备申请，请返回设备目录查看当前设备。";
            FieldWindow.Text = "";
            FieldAuthorizationState.Text = "";
        }
        FieldRead.IsEnabled = available;
        FieldVerify.IsVisible = !_forbidden && pending is not null;
        FieldRetry.IsVisible = !_forbidden && pending is { CheckedMissing: true, Restored: false };
        FieldForget.IsVisible = !_forbidden && pending is { CheckedMissing: true, Restored: true };
        FieldForget.IsEnabled = available;
        FieldVerify.IsEnabled = FieldRetry.IsEnabled = available;
    }

    private static string Stamp(DateTimeOffset? value) => value?.ToOffset(TimeSpan.FromHours(8)).ToString("M/d HH:mm:ss") ?? "待核对";
    private static string ResumeReason(DeviceFieldResume resume) => resume.Reason switch
    {
        "READY" => resume.ExecutionReason == "WINDOW_FAILED" ? "本场定时监测曾启动失败，可请求恢复。" : "本场定时监测已停止，可请求恢复。",
        "MONITORING_DISABLED" => "学校当前策略未启用定时监测。",
        "OBSERVATION_STALE" => "尚未读取到在线设备的新鲜策略回执。",
        "POLICY_NOT_APPLIED" => "等待设备应用当前策略。",
        "STUDY_POLICY_UNAVAILABLE" => "自习策略暂不可读取，无法核对恢复条件。设备授权可单独办理。",
        "STUDY_RESUME_UNAVAILABLE" => "设备尚未确认支持恢复。请刷新或核对教室端版本。",
        "EXECUTION_STALE" => "当前场次缺少新鲜的执行回报。",
        "MANUAL_OCCUPIED" => "现场正在手动监测，请由教室处理。",
        "CLOCK_UNAVAILABLE" => "教室尚未取得可靠时钟，无法核对场次。",
        "WINDOW_NOT_ACTIVE" => "目前不在本场可恢复的时间窗内。",
        "WINDOW_NOT_STOPPED" => "当前没有可恢复的本场停止或失败记录。",
        "COMMAND_PENDING" => "已有恢复请求在等待设备处理。",
        "DEVICE_UNAVAILABLE" => "原设备配对已失效或已更换。",
        _ => "暂无法确认本场可恢复，请刷新或到现场核对。"
    };

    private static string Describe(Operation? operation)
    {
        if (operation is null) return "";
        string number = $"请求编号 {operation.Request.Id:D}";
        if (operation.Receipt is not { } result) return "办理结果待核对。\n" + number;
        if (result.Outcome == "REVOKED") return $"学校已撤销原生授权 · {Stamp(result.AcceptedAt)}。\n旧凭据下次连接将被拒绝；现场按原流程重新配对。\n{number}";
        string detail = result.Outcome switch
        {
            "QUEUED" => "等待设备处理，采样待核对。",
            "ACCEPTED" when result.SampleAt is { } sample => $"设备已处理 · {Stamp(result.DeviceProcessedAt)}\n本次恢复首次采样 · {Stamp(sample)}\n" +
                (result.SampleFresh && Stopwatch.GetElapsedTime(operation.CheckedAt) < TimeSpan.FromSeconds(12)
                    ? "核对时仍有本次恢复的采样信号。" : "本次采样为历史证据，当前状态见上方。"),
            "ACCEPTED" => $"设备已处理 · {Stamp(result.DeviceProcessedAt)}\n本场新鲜定时采样仍待核对。",
            "REJECTED" => "设备拒绝恢复，请查看当前场次或到教室核对。",
            _ => "指令已过期或原办理条件已变化，设备处理结果待核对。"
        };
        return $"学校已受理 · {Stamp(result.AcceptedAt)}\n{detail}\n{number}";
    }

    private void Arrange()
    {
        bool compact = Bounds.Width is > 0 and < 880;
        FieldColumns.ColumnDefinitions[1].Width = compact ? new(0) : new(1, GridUnitType.Star);
        FieldColumns.ColumnSpacing = compact ? 0 : 8;
        Grid.SetColumn(FieldAuthorization, compact ? 0 : 1);
        Grid.SetRow(FieldAuthorization, compact ? 1 : 0);
    }
}
