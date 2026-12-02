using Avalonia.Controls;
using Avalonia.Interactivity;
using Avalonia.Threading;
using NPEduConsole.Core;

namespace NPEduConsole.App;

public sealed partial class MainWindow
{
    private readonly DispatcherTimer _softwarePoll = new() { Interval = TimeSpan.FromSeconds(6) };
    private readonly Dictionary<(string SchoolId, string DeviceId), SoftwareFeedback> _softwareFeedback = new();
    private readonly Dictionary<(string SchoolId, string DeviceId), SoftwareReceiptProjection> _softwareHistory = new();
    private ConsoleClient? _softwareHistoryClient;
    private CancellationTokenSource? _softwareRead;
    private CancellationTokenSource? _softwareOriginalRead;
    private CancellationTokenSource? _softwareSession;
    private SoftwareUpdate? _software;
    private DeviceOperationScope? _softwareOperationScope;
    private string? _softwareRecoveryError;
    private string? _softwareError;
    private bool _softwareErrorAllowsHistory;
    private bool _softwareReadRetryable;
    private bool _softwareReceiptExpanded;
    private const string LocalRecoveryHelp = "请在这台大屏打开已安装的 NPDownloader。若本机显示「恢复上次升级」，按本机提示处理。该入口仅在本机有可恢复记录时出现。";

    private sealed record SoftwareOperation(DeviceOperationScope Scope, DeviceOperationEntry Entry);

    private sealed record SoftwareFeedback(string Message, bool Writing = false, SoftwareOperation? Pending = null,
        Guid? ConflictingInvitation = null, WithdrawalState? WithdrawalResult = null, bool ReviewInvitation = false,
        bool RetryVerified = false, SoftwareOperation? Resolved = null);

    private sealed record SoftwareReceiptProjection(
        string? PlanId,
        string? State,
        string? Reason,
        string? PreviousVersion,
        string? TargetVersion,
        DateTimeOffset? PlanUpdatedAt,
        SoftwareRollbackConfirmation? RollbackConfirmation,
        string? ObservedVersion,
        DateTimeOffset? LastSeenAt,
        DateTimeOffset CapturedAt);

    private readonly record struct WithdrawalState(long Revision, string Enrollment, bool Managed, Guid? EnrollmentId)
    {
        public WithdrawalState(SoftwareUpdate snapshot) : this(snapshot.Revision, snapshot.Enrollment, snapshot.Managed, snapshot.EnrollmentId) { }
    }

    private SoftwareFeedback? CurrentSoftwareFeedback => EquipmentKey is { } key ? _softwareFeedback.GetValueOrDefault(key) : null;

    private async void OpenSoftwareMaintenanceClicked(object? sender, RoutedEventArgs args)
    {
        if (EquipmentKey is not { } key || SoftwareMaintenanceCard.IsVisible) return;
        CloseScreenReplacement();
        SoftwareMaintenanceScope.Text = EquipmentScopeText;
        SoftwareMaintenanceCard.IsVisible = true;
        RenderSoftwareMaintenance();
        ShowSoftwareMaintenance(key);
        await ReadSoftwareAsync();
        if (SoftwareMaintenanceCard.IsVisible && EquipmentKey == key)
        {
            (CheckSoftwareOriginalButton.IsVisible ? CheckSoftwareOriginalButton : RefreshSoftwareButton).Focus();
            ShowSoftwareMaintenance(key);
        }
    }

    private void ShowSoftwareMaintenance((string SchoolId, string DeviceId) key) => Dispatcher.UIThread.Post(() =>
    {
        if (SoftwareMaintenanceCard.IsVisible && EquipmentKey == key) SoftwareMaintenanceCard.BringIntoView();
    }, DispatcherPriority.Loaded);

    private void CloseSoftwareMaintenanceClicked(object? sender, RoutedEventArgs args)
    {
        CloseSoftwareMaintenance();
        OpenSoftwareMaintenanceButton.Focus();
    }

    private void CloseSoftwareMaintenance()
    {
        if (EquipmentKey is { } key && CurrentSoftwareFeedback is { Pending: not null, RetryVerified: true } pending)
            _softwareFeedback[key] = pending with { RetryVerified = false, Message = PendingSoftwareMessage };
        var read = _softwareRead;
        _softwareRead = null;
        read?.Cancel();
        var originalRead = _softwareOriginalRead;
        _softwareOriginalRead = null;
        originalRead?.Cancel();
        _softwareOperationScope = null;
        _softwareRecoveryError = null;
        _softwarePoll.Stop();
        StopSoftwarePreflightClock();
        _software = null;
        _softwareError = null;
        _softwareErrorAllowsHistory = false;
        _softwareReadRetryable = false;
        _softwareReceiptExpanded = false;
        SoftwareReleasePicker.ItemsSource = null;
        SoftwarePilotPreflightSection.IsVisible = false;
        SoftwareOriginalSection.IsVisible = false;
        SoftwareReceiptSection.IsVisible = false;
        SoftwareReceiptDetails.IsVisible = false;
        SoftwareMaintenanceCard.IsVisible = false;
    }

    private void CancelSoftwareSession()
    {
        _softwareSession?.Cancel();
        _softwareSession?.Dispose();
        _softwareSession = null;
        StopSoftwarePreflightClock();
        _softwareFeedback.Clear();
        _softwareHistory.Clear();
        _softwareHistoryClient = null;
        _softwareOperationScope = null;
        _softwareRecoveryError = null;
        _softwareErrorAllowsHistory = false;
        _softwareReadRetryable = false;
        _softwareReceiptExpanded = false;
    }

    private void ToggleSoftwareReceiptClicked(object? sender, RoutedEventArgs args)
    {
        _softwareReceiptExpanded = !_softwareReceiptExpanded;
        RenderSoftwareMaintenance();
        if (_softwareReceiptExpanded && EquipmentKey is { } key) ShowSoftwareMaintenance(key);
    }

    private static bool ShouldClearSoftwareHistory(Exception error) => error is ConsoleApiException
    {
        StatusCode: 401 or 403 or 404 or 409 or 426
    };

    private static bool CanUseSoftwareHistoryOnError(Exception error) => error switch
    {
        ConsoleApiException { StatusCode: 0 or 408 or 429 or >= 500 } => true,
        HttpRequestException or OperationCanceledException => true,
        _ => false
    };

    private void SaveSoftwareHistory(ConsoleClient client, (string SchoolId, string DeviceId) key, SoftwareUpdate snapshot)
    {
        if (_softwareHistoryClient is not null && !ReferenceEquals(_softwareHistoryClient, client))
            _softwareHistory.Clear();
        _softwareHistoryClient = client;
        if (snapshot.Plan is null && snapshot.ObservedVersion is null)
        {
            _softwareHistory.Remove(key);
            return;
        }
        _softwareHistory[key] = CreateSoftwareReceiptProjection(snapshot, DateTimeOffset.Now);
    }

    private SoftwareReceiptProjection? GetSoftwareHistory(ConsoleClient? client, (string SchoolId, string DeviceId) key) =>
        client is not null && ReferenceEquals(_softwareHistoryClient, client)
            ? _softwareHistory.GetValueOrDefault(key)
            : null;

    private void ClearSoftwareHistory(ConsoleClient? client, (string SchoolId, string DeviceId) key)
    {
        if (client is not null && ReferenceEquals(_softwareHistoryClient, client))
            _softwareHistory.Remove(key);
    }

    private static SoftwareReceiptProjection CreateSoftwareReceiptProjection(SoftwareUpdate snapshot, DateTimeOffset capturedAt)
    {
        var plan = snapshot.Plan;
        var confirmation = snapshot.IsEnrolled ? plan?.RollbackConfirmation : null;
        return new SoftwareReceiptProjection(
            plan?.Id,
            plan?.State,
            plan?.Reason,
            plan?.ValidPreviousVersion,
            plan?.TargetVersion,
            plan?.UpdatedAt,
            confirmation,
            snapshot.ObservedVersion,
            snapshot.LastSeenAt,
            capturedAt);
    }

    private async void RefreshSoftwareClicked(object? sender, RoutedEventArgs args) => await ReadSoftwareAsync(userRefresh: true);
    private async void PollSoftware(object? sender, EventArgs args) => await ReadSoftwareAsync();
    private async void InviteSoftwareClicked(object? sender, RoutedEventArgs args) => await SaveSoftwareAsync(SoftwareUpdateAction.Enroll);
    private async void WithdrawInvitationClicked(object? sender, RoutedEventArgs args) =>
        await SaveSoftwareAsync(SoftwareUpdateAction.WithdrawInvitation);
    private async void ApproveSoftwareClicked(object? sender, RoutedEventArgs args) =>
        await SaveSoftwareAsync(SoftwareUpdateAction.Approve, SoftwareReleasePicker.SelectedItem as string);
    private async void CancelSoftwareClicked(object? sender, RoutedEventArgs args) => await SaveSoftwareAsync(SoftwareUpdateAction.Cancel);
    private async void RetrySoftwareClicked(object? sender, RoutedEventArgs args)
    {
        if (CurrentSoftwareFeedback?.Pending is { } pending && ParseSoftwareAction(pending.Entry.Action) is { } action)
            await SaveSoftwareAsync(action, pending.Entry.TargetVersion, pending);
    }
    private void SoftwareReleaseChanged(object? sender, SelectionChangedEventArgs args) =>
        ApproveSoftwareButton.IsEnabled = CanEditSoftware && SoftwareReleasePicker.SelectedItem is string;

    private async Task ReadSoftwareAsync(bool userRefresh = false)
    {
        if (!SoftwareMaintenanceCard.IsVisible || EquipmentKey is not { } key || _client is not { } client || _device is not { } device ||
            _softwareRead is not null || _softwareOriginalRead is not null || CurrentSoftwareFeedback?.Writing == true) return;
        using var request = new CancellationTokenSource();
        _softwareRead = request;
        RenderSoftwareMaintenance();
        bool Current() => _softwareRead == request && IsSameSoftwareSelection(client, key, device.ScreenId);
        try
        {
            await LoadSoftwareRecoveryAsync(client, key, device.ScreenId, request.Token);
            if (!Current()) return;
            var snapshot = await client.GetSoftwareUpdateAsync(key.SchoolId, key.DeviceId, request.Token);
            if (!Current()) return;
            ApplySoftwareSnapshot(client, key, device.ScreenId, snapshot);
            var feedback = CurrentSoftwareFeedback;
            if (feedback?.ConflictingInvitation is { } invitation)
                _softwareFeedback[key] = ReviewWithdrawalConflict(snapshot, invitation);
            else if (feedback?.WithdrawalResult is { } result)
            {
                var current = new WithdrawalState(snapshot);
                if (feedback.ReviewInvitation && !userRefresh && snapshot.CanWithdraw)
                {
                    if (current != result)
                        _softwareFeedback[key] = ReplacementInvitationFeedback(current);
                }
                else if (current != result || feedback.ReviewInvitation)
                    _softwareFeedback.Remove(key);
            }
            else if (feedback is { RetryVerified: true, Pending: { } pending } &&
                !CanRetrySoftwareAttempt(pending.Entry, key.DeviceId, snapshot))
            {
                _softwareFeedback[key] = feedback with { RetryVerified = false, Message = ChangedSoftwareMessage };
            }
        }
        catch (Exception error) when (IsServiceError(error))
        {
            if (!Current() || ReturnToLoginIfExpired(error)) return;
            _software = null;
            if (ShouldClearSoftwareHistory(error))
            {
                ClearSoftwareHistory(client, key);
                if (CurrentSoftwareFeedback is not ({ Pending: not null } or { Resolved: not null })) _softwareFeedback.Remove(key);
            }
            if (CurrentSoftwareFeedback is { RetryVerified: true } earlier)
                _softwareFeedback[key] = earlier with { RetryVerified = false, Message = PendingSoftwareMessage };
            _softwareErrorAllowsHistory = CanUseSoftwareHistoryOnError(error);
            _softwareReadRetryable = error is ConsoleApiException { StatusCode: 0 or 408 or 500 or 502 or 503 or 504 }
                or HttpRequestException or OperationCanceledException;
            _softwareError = error is ConsoleApiException { StatusCode: 404 or 426 } ?
                "当前服务未提供此设备的软件维护接口，请刷新班级列表或核对服务版本。" : ServiceMessage(error);
        }
        finally
        {
            if (_softwareRead == request)
            {
                _softwareRead = null;
                RenderSoftwareMaintenance();
                if (userRefresh) ShowSoftwareMaintenance(key);
            }
        }
    }

    private bool IsSameSoftwareSelection(ConsoleClient client, (string SchoolId, string DeviceId) key, string screenId) =>
        _client == client && EquipmentKey == key && _device?.ScreenId == screenId && SoftwareMaintenanceCard.IsVisible;

    private void ApplySoftwareSnapshot(ConsoleClient client, (string SchoolId, string DeviceId) key, string screenId, SoftwareUpdate snapshot)
    {
        if (snapshot.BindingId is { } binding && binding != screenId)
            throw new ConsoleApiException(409, "所选大屏与设备当前绑定不一致，请刷新班级列表。", "BINDING_CHANGED");
        _software = snapshot;
        _softwareError = null;
        _softwareErrorAllowsHistory = false;
        _softwareReadRetryable = false;
        SaveSoftwareHistory(client, key, snapshot);
    }

    private async Task LoadSoftwareRecoveryAsync(ConsoleClient client, (string SchoolId, string DeviceId) key, string screenId, CancellationToken ct)
    {
        try
        {
            var owner = await client.IdentifyDeviceOperationOwnerAsync(ct);
            if (ct.IsCancellationRequested || !IsSameSoftwareSelection(client, key, screenId)) return;
            var scope = new DeviceOperationScope(owner.Server, owner.AccountId, key.SchoolId, screenId, "software-maintenance");
            ImportSoftwareOperation(key, scope);
            _softwareOperationScope = scope;
            _softwareRecoveryError = null;
        }
        catch (Exception error) when (IsServiceError(error) || DeviceOperationJournal.IsAccessError(error))
        {
            if (ct.IsCancellationRequested || !IsSameSoftwareSelection(client, key, screenId)) return;
            _softwareOperationScope = null;
            _softwareRecoveryError = "暂无法核对当前账号的原操作记录，软件维护写入暂不可用。";
        }
    }

    private void ImportSoftwareOperation((string SchoolId, string DeviceId) key, DeviceOperationScope scope)
    {
        var previous = _softwareFeedback.GetValueOrDefault(key);
        if (_deviceOperationJournal.Read(scope) is { } entry)
        {
            var pending = new SoftwareOperation(scope, entry);
            if (previous?.Pending != pending) _softwareFeedback[key] = new(PendingSoftwareMessage, Pending: pending);
        }
        else if (previous?.Pending is not null) _softwareFeedback.Remove(key);
    }

    private const string PendingSoftwareMessage = "回执尚待核对，请按原编号核对。";
    private const string ChangedSoftwareMessage = "当前维护状态已变化，仍需核对原操作。";
    private const string AcceptedSoftwareMessage = "学校已接受原申请。实际执行以终端上报为准。";

    private async void CheckSoftwareOriginalClicked(object? sender, RoutedEventArgs args) => await CheckSoftwareOriginalAsync();

    private async Task CheckSoftwareOriginalAsync()
    {
        if (!CanCheckSoftwareOriginal || _client is not { } client || EquipmentKey is not { } key ||
            CurrentSoftwareFeedback?.Pending is not { } pending || pending.Entry.ExpectedRevision is not { } expected) return;
        using var request = new CancellationTokenSource();
        _softwareOriginalRead = request;
        _softwareFeedback[key] = new("正在只读核对原操作…", Pending: pending);
        RenderSoftwareMaintenance();
        bool Current() => _softwareOriginalRead == request && _softwareOperationScope == pending.Scope &&
            IsSameSoftwareSelection(client, key, pending.Scope.ScreenId);
        try
        {
            var entry = pending.Entry;
            var receipt = await client.GetSoftwareUpdateReceiptAsync(pending.Scope.SchoolId, entry.DeviceId, pending.Scope.ScreenId,
                entry.BindingRevision, expected, entry.RequestId, request.Token);
            if (!Current()) return;
            if (receipt.State == "ACCEPTED")
            {
                if (receipt.Action != entry.Action || receipt.TargetVersion != entry.TargetVersion || receipt.EnrollmentId != entry.EnrollmentId)
                {
                    _softwareFeedback[key] = new("原回执与本次申请不一致，仍待核对。", Pending: pending);
                    return;
                }
                if (RetireSoftwareOperation(key, pending, AcceptedSoftwareMessage))
                    _softwareFeedback[key] = new(AcceptedSoftwareMessage, Resolved: pending);
                return;
            }

            var snapshot = await client.GetSoftwareUpdateAsync(key.SchoolId, key.DeviceId, request.Token);
            if (!Current()) return;
            ApplySoftwareSnapshot(client, key, pending.Scope.ScreenId, snapshot);
            bool canRetry = CanRetrySoftwareAttempt(entry, key.DeviceId, snapshot);
            _softwareFeedback[key] = new(canRetry
                ? "学校确认原操作尚未保存，当前绑定与维护版本一致。需要时可按原编号重试。"
                : "学校暂未保存原操作，当前设备绑定或维护状态已变化。原编号仍保留。", Pending: pending, RetryVerified: canRetry);
        }
        catch (Exception error) when (IsServiceError(error))
        {
            if (!Current() || ReturnToLoginIfExpired(error)) return;
            string reason = error switch
            {
                ConsoleApiException { StatusCode: 401 or 403 } => "当前账号暂无法核对原操作，原编号仍保留。",
                ConsoleApiException { StatusCode: 404 or 426 } => "暂未找到可核对的回执，尚不能确认原操作是否生效。",
                _ => "回执尚待核对，请稍后再试。"
            };
            _softwareFeedback[key] = new(reason, Pending: pending);
        }
        finally
        {
            if (_softwareOriginalRead == request)
            {
                _softwareOriginalRead = null;
                RenderSoftwareMaintenance();
            }
        }
    }

    private async Task SaveSoftwareAsync(SoftwareUpdateAction action, string? targetVersion = null, SoftwareOperation? retry = null)
    {
        if ((retry is null ? !CanEditSoftware : !CanRetrySoftware || CurrentSoftwareFeedback?.Pending != retry) ||
            _client is not { } client || EquipmentKey is not { } key || _software is not { } snapshot ||
            _softwareOperationScope is not { } scope) return;
        bool withdrawing = action == SoftwareUpdateAction.WithdrawInvitation;
        if (!IsSoftwareActionAvailable(snapshot, action, targetVersion) ||
            withdrawing && CurrentSoftwareFeedback?.ReviewInvitation == true) return;
        if (ParseSoftwareAction(retry?.Entry.Action) is { } retryAction &&
            (action != retryAction || targetVersion != retry!.Entry.TargetVersion)) return;
        var pending = retry ?? new SoftwareOperation(scope, new DeviceOperationEntry(Guid.NewGuid(), Guid.Parse(key.DeviceId),
            snapshot.BindingRevision!.Value, snapshot.Revision, SoftwareAction(action), targetVersion, withdrawing ? snapshot.EnrollmentId : null));
        if (!PrepareSoftwareOperation(key, pending, retry is not null)) { RenderSoftwareMaintenance(); return; }
        bool wasOffline = _device?.Device.Connectivity == "OFFLINE";
        var session = _softwareSession ??= new CancellationTokenSource();
        _softwareFeedback[key] = new("正在提交给学校…", Writing: true, Pending: pending);
        RenderSoftwareMaintenance();
        bool Selected() => IsSameSoftwareSelection(client, key, scope.ScreenId);
        try
        {
            var saved = await client.SetSoftwareUpdateAsync(snapshot, action, targetVersion, pending.Entry.RequestId, session.Token);
            if (_client != client || _softwareSession != session) return;
            bool retired = RetireSoftwareOperation(key, pending, AcceptedSoftwareMessage);
            if (retry is not null)
            {
                // A replay can return the original accepted snapshot. Read the current state before offering actions.
                if (retired) _softwareFeedback[key] = new(AcceptedSoftwareMessage, Resolved: pending);
                if (Selected())
                {
                    _software = null;
                    await ReadSoftwareAsync();
                }
                return;
            }
            SaveSoftwareHistory(client, key, saved);
            if (retired && withdrawing)
                _softwareFeedback[key] = new(wasOffline
                    ? "学校端已撤回邀请。终端最近观测离线，需重新连接学校服务才能获取最新状态。"
                    : "学校端已撤回邀请。终端需联系学校服务才能获取最新状态。",
                    WithdrawalResult: new WithdrawalState(saved));
            else if (retired)
                _softwareFeedback.Remove(key);
            if (Selected())
            {
                _software = saved;
                _softwareError = null;
                _softwareErrorAllowsHistory = false;
            }
        }
        catch (Exception error) when (IsServiceError(error))
        {
            if (_client != client || _softwareSession != session || ReturnToLoginIfExpired(error)) return;
            if (ShouldClearSoftwareHistory(error))
            {
                ClearSoftwareHistory(client, key);
                if (Selected())
                {
                    _software = null;
                    _softwareErrorAllowsHistory = false;
                }
            }
            if (!DefiniteSoftwareRejection(error))
                _softwareFeedback[key] = new(PendingSoftwareMessage, Pending: pending);
            else if (RetireSoftwareOperation(key, pending, "学校已拒绝原申请。"))
                _softwareFeedback[key] = withdrawing && error is ConsoleApiException
                    { Code: "REVISION_CONFLICT" or "UPDATE_ENROLLMENT_CHANGED" }
                    ? new("邀请状态已变化，正在核对最新状态。", ConflictingInvitation: snapshot.EnrollmentId)
                    : new(ServiceMessage(error));
            if (Selected())
                await ReadSoftwareAsync();
        }
        if (Selected())
        {
            RenderSoftwareMaintenance();
            if (withdrawing) ShowSoftwareMaintenance(key);
        }
    }

    private bool PrepareSoftwareOperation((string SchoolId, string DeviceId) key, SoftwareOperation operation, bool retry)
    {
        try
        {
            bool ready = retry ? _deviceOperationJournal.Read(operation.Scope) == operation.Entry :
                _deviceOperationJournal.Reserve(operation.Scope, operation.Entry);
            if (ready) return true;
            ImportSoftwareOperation(key, operation.Scope);
            _softwareRecoveryError = "软件维护原操作记录已变化，请刷新后重新核对。";
        }
        catch (Exception error) when (DeviceOperationJournal.IsAccessError(error))
        {
            _softwareRecoveryError = "本机暂无法记录原操作，本次未发送，请刷新后再试。";
        }
        return false;
    }

    private bool RetireSoftwareOperation((string SchoolId, string DeviceId) key, SoftwareOperation operation, string confirmedMessage)
    {
        try
        {
            if (_deviceOperationJournal.Remove(operation.Scope, operation.Entry.RequestId)) return true;
            var current = _deviceOperationJournal.Read(operation.Scope);
            if (current is null) return true;
            if (current != operation.Entry)
            {
                _softwareFeedback[key] = new(PendingSoftwareMessage, Pending: new(operation.Scope, current));
                return false;
            }
        }
        catch (Exception error) when (DeviceOperationJournal.IsAccessError(error)) { }
        _softwareFeedback[key] = new(confirmedMessage + " 本机原操作记录暂未清理，请再次核对。", Pending: operation);
        return false;
    }

    private static bool DefiniteSoftwareRejection(Exception error) => error is ConsoleApiException
    {
        StatusCode: 409, Code: "REVISION_CONFLICT" or "UPDATE_ALREADY_ENROLLED" or "UPDATE_ENROLLMENT_CHANGED" or
            "UPDATE_NOT_MANAGED" or "UPDATE_ALREADY_PENDING" or "UPDATE_NOT_CANCELLABLE" or "UPDATE_VERSION_UNKNOWN" or
            "UPDATE_CATALOG_UNAVAILABLE" or "UPDATE_RELEASE_UNAVAILABLE" or "UPDATE_NOT_NEWER" or "UPDATE_ROLLBACK_UNAVAILABLE"
    };

    private bool CanCheckSoftwareOriginal => SoftwareMaintenanceCard.IsVisible && _softwareRead is null && _softwareOriginalRead is null &&
        CurrentSoftwareFeedback is { Writing: false, Pending: { } pending } && _softwareOperationScope == pending.Scope;

    private bool CanEditSoftware => SoftwareMaintenanceCard.IsVisible && _softwareError is null && _softwareRead is null &&
        _softwareOriginalRead is null && _softwareRecoveryError is null && _softwareOperationScope is not null &&
        _software is { BindingId: { } binding, BindingRevision: > 0 } && binding == _device?.ScreenId &&
        Guid.TryParse(EquipmentKey?.DeviceId, out var deviceId) && deviceId != Guid.Empty &&
        CurrentSoftwareFeedback is not ({ Writing: true } or { Pending: not null } or { ConflictingInvitation: not null });

    private bool CanRetrySoftware => SoftwareMaintenanceCard.IsVisible && _softwareError is null && _softwareRead is null &&
        _softwareOriginalRead is null && _softwareRecoveryError is null &&
        CurrentSoftwareFeedback is { Writing: false, RetryVerified: true, Pending: { } pending } &&
        _softwareOperationScope == pending.Scope && EquipmentKey is { } key && _software is { } snapshot &&
        CanRetrySoftwareAttempt(pending.Entry, key.DeviceId, snapshot);

    private static bool CanRetrySoftwareAttempt(DeviceOperationEntry entry, string deviceId, SoftwareUpdate current)
    {
        if (!Guid.TryParse(deviceId, out var device) || entry.DeviceId != device ||
            current.BindingRevision != entry.BindingRevision || current.Revision != entry.ExpectedRevision) return false;
        return ParseSoftwareAction(entry.Action) is { } action && IsSoftwareActionAvailable(current, action, entry.TargetVersion) &&
            (action != SoftwareUpdateAction.WithdrawInvitation || current.EnrollmentId == entry.EnrollmentId);
    }

    private static bool IsSoftwareActionAvailable(SoftwareUpdate current, SoftwareUpdateAction action, string? targetVersion) => action switch
    {
        SoftwareUpdateAction.Enroll => current.CanInvite && targetVersion is null,
        SoftwareUpdateAction.WithdrawInvitation => current.CanWithdraw && targetVersion is null,
        SoftwareUpdateAction.Cancel => current.CanCancel && targetVersion is null,
        SoftwareUpdateAction.Approve => current.EligibleReleases.Any(release => release.Version == targetVersion),
        _ => false
    };

    private static string SoftwareAction(SoftwareUpdateAction action) => action switch
    {
        SoftwareUpdateAction.Enroll => "ENROLL",
        SoftwareUpdateAction.Approve => "APPROVE",
        SoftwareUpdateAction.Cancel => "CANCEL",
        SoftwareUpdateAction.WithdrawInvitation => "WITHDRAW_INVITATION",
        _ => throw new ArgumentOutOfRangeException(nameof(action))
    };

    private static SoftwareUpdateAction? ParseSoftwareAction(string? action) => action switch
    {
        "ENROLL" => SoftwareUpdateAction.Enroll,
        "APPROVE" => SoftwareUpdateAction.Approve,
        "CANCEL" => SoftwareUpdateAction.Cancel,
        "WITHDRAW_INVITATION" => SoftwareUpdateAction.WithdrawInvitation,
        _ => null
    };

    private static SoftwareFeedback ReviewWithdrawalConflict(SoftwareUpdate snapshot, Guid invitation)
    {
        var current = new WithdrawalState(snapshot);
        if (snapshot.IsEnrolled)
            return new("教室端已完成纳管，本次撤回未执行，现有纳管保留。", WithdrawalResult: current);
        if (snapshot.CanWithdraw && snapshot.EnrollmentId != invitation)
            return ReplacementInvitationFeedback(current);
        if (snapshot.CanInvite)
            return new("原邀请已失效，当前没有待确认的邀请。", WithdrawalResult: current);
        return new("邀请状态已变化。已重新读取，请核对当前邀请。", WithdrawalResult: current);
    }

    private static SoftwareFeedback ReplacementInvitationFeedback(WithdrawalState current) =>
        new("原邀请已变更。当前的新邀请仍保留。如需撤回新邀请，请刷新核对后操作。",
            WithdrawalResult: current, ReviewInvitation: true);

    private void RenderSoftwareMaintenance()
    {
        if (!SoftwareMaintenanceCard.IsVisible) return;
        var snapshot = _software;
        var feedback = CurrentSoftwareFeedback;
        var plan = snapshot?.Plan;
        var confirmation = _softwareError is null && snapshot?.IsEnrolled == true ? plan?.RollbackConfirmation : null;
        var releases = snapshot?.EligibleReleases.Select(entry => entry.Version).ToArray() ?? [];
        if (!SoftwareReleasePicker.Items.OfType<string>().SequenceEqual(releases))
        {
            var selected = SoftwareReleasePicker.SelectedItem as string;
            SoftwareReleasePicker.ItemsSource = releases;
            if (releases.Contains(selected)) SoftwareReleasePicker.SelectedItem = selected;
        }

        SoftwareMaintenanceStatus.Text = _softwareError ?? (snapshot is null ? "正在读取软件维护状态…" : SoftwareStatusText(snapshot, confirmation));
        RenderSoftwarePilotPreflight(snapshot);
        SoftwareVersions.IsVisible = snapshot is not null;
        SoftwareObservedVersion.Text = snapshot?.ObservedVersion ?? "尚无版本回执";
        SoftwareObservationTime.Text = snapshot?.LastSeenAt is { } seen ? $"上报于 {FormatTime(seen)}" : "";
        SoftwareTargetVersion.Text = plan?.TargetVersion ?? "暂无任务";
        SoftwarePlanUpdatedAt.Text = plan is not null ? $"更新于 {FormatTime(plan.UpdatedAt)}" : "";
        SoftwareRollbackReceipt.IsVisible = confirmation is not null;
        SoftwareRollbackReceipt.Text = confirmation is { } receipt
            ? $"回退确认 · 原版本 {receipt.Version} · 确认于 {FormatTime(receipt.ConfirmedAt)}" : null;
        string details = snapshot is null || _softwareError is not null ? "" : SoftwareDetails(snapshot, _device?.Device.Connectivity, confirmation);
        SoftwareMaintenanceDetails.Text = details;
        SoftwareMaintenanceDetails.IsVisible = details.Length > 0;
        RenderSoftwareReceipt(snapshot);
        SoftwareApprovalForm.IsVisible = releases.Length > 0 && _softwareError is null;
        InviteSoftwareButton.IsVisible = snapshot?.CanInvite == true && _softwareError is null;
        WithdrawInvitationButton.IsVisible = snapshot?.CanWithdraw == true && _softwareError is null;
        ApproveSoftwareButton.IsVisible = SoftwareApprovalForm.IsVisible;
        CancelSoftwareButton.IsVisible = snapshot?.CanCancel == true && _softwareError is null;
        InviteSoftwareButton.IsEnabled = CancelSoftwareButton.IsEnabled = SoftwareReleasePicker.IsEnabled = CanEditSoftware;
        WithdrawInvitationButton.IsEnabled = CanEditSoftware && feedback?.ReviewInvitation != true;
        ApproveSoftwareButton.IsEnabled = CanEditSoftware && SoftwareReleasePicker.SelectedItem is string;
        RenderSoftwareOriginal(feedback, snapshot);
        CheckSoftwareOriginalButton.IsVisible = feedback?.Pending is { } pending && _softwareOperationScope == pending.Scope;
        CheckSoftwareOriginalButton.IsEnabled = CanCheckSoftwareOriginal;
        RetrySoftwareButton.IsVisible = feedback is { RetryVerified: true, Pending: { } original } && _softwareOperationScope == original.Scope &&
            _softwareError is null && EquipmentKey is { } key && snapshot is not null && CanRetrySoftwareAttempt(original.Entry, key.DeviceId, snapshot);
        RetrySoftwareButton.IsEnabled = CanRetrySoftware;
        RefreshSoftwareButton.IsEnabled = _softwareRead is null && _softwareOriginalRead is null && feedback?.Writing != true;
        bool showFeedback = feedback is { Pending: null, Resolved: null } && (feedback.WithdrawalResult is not { } result ||
            snapshot is not null && _softwareError is null && new WithdrawalState(snapshot) == result);
        SoftwareMaintenanceFeedback.Text = _softwareRecoveryError ?? (showFeedback ? feedback?.Message :
            snapshot is { BindingId: null } ? "当前 KV 尚未提供原操作核对能力，软件维护现为只读。" : null);
        SoftwareMaintenanceFeedback.IsVisible = SoftwareMaintenanceFeedback.Text is not null;
        if (snapshot is { Enrollment: "INVITED" } || plan?.IsActive == true ||
            snapshot?.IsEnrolled == true && plan is { HasRollbackReport: true, ValidPreviousVersion: not null } && confirmation is null)
            _softwarePoll.Start();
        // A transient read failure may keep an existing poll alive, but must not start a new one.
        else if (snapshot is not null || !_softwareReadRetryable)
            _softwarePoll.Stop();
    }

    private void RenderSoftwareOriginal(SoftwareFeedback? feedback, SoftwareUpdate? snapshot)
    {
        var original = feedback?.Pending ?? feedback?.Resolved;
        SoftwareOriginalSection.IsVisible = original is not null && _softwareOperationScope == original.Scope;
        if (!SoftwareOriginalSection.IsVisible || original is null) return;
        var entry = original.Entry;
        bool historical = !Guid.TryParse(EquipmentKey?.DeviceId, out var deviceId) || deviceId != entry.DeviceId ||
            snapshot?.BindingRevision is { } currentBinding && currentBinding != entry.BindingRevision;
        string title = ParseSoftwareAction(entry.Action) switch
        {
            SoftwareUpdateAction.Enroll => "邀请设备纳管",
            SoftwareUpdateAction.WithdrawInvitation => "撤回邀请",
            SoftwareUpdateAction.Approve => $"批准 {entry.TargetVersion}",
            SoftwareUpdateAction.Cancel => "取消更新任务",
            _ => "软件维护"
        };
        SoftwareOriginalHeading.Text = (historical ? "原设备绑定" : "原操作") + " · " + title;
        SoftwareOriginalNumber.Text = $"操作编号 {entry.RequestId:D}";
        SoftwareOriginalDetail.Text = feedback?.Message;
    }

    private void RenderSoftwareReceipt(SoftwareUpdate? snapshot)
    {
        SoftwareReceiptProjection? projection = null;
        bool isHistorical = false;
        if (_softwareError is null && snapshot is not null && (snapshot.Plan is not null || snapshot.ObservedVersion is not null))
        {
            projection = CreateSoftwareReceiptProjection(snapshot, DateTimeOffset.Now);
        }
        else if (((_softwareError is null && snapshot is null) || (_softwareError is not null && _softwareErrorAllowsHistory)) &&
                 EquipmentKey is { } key && GetSoftwareHistory(_client, key) is { } cached)
        {
            projection = cached;
            isHistorical = true;
        }

        if (projection is null)
        {
            SoftwareReceiptSection.IsVisible = false;
            SoftwareReceiptDetails.IsVisible = false;
            return;
        }

        SoftwareReceiptSection.IsVisible = true;
        SoftwareReceiptHeading.Text = isHistorical ? "上次已确认维护详情" : "本次维护详情";
        string? hint = isHistorical
            ? $"上次已确认（只读回看，未启用写入） · 记录于 {FormatTime(projection.CapturedAt)}"
            : projection.PlanUpdatedAt is { } updated
                ? $"任务更新于 {FormatTime(updated)}"
                : projection.LastSeenAt is { } seen
                    ? $"最近上报于 {FormatTime(seen)}"
                    : null;
        SoftwareReceiptHint.Text = hint;
        SoftwareReceiptHint.IsVisible = !string.IsNullOrEmpty(hint);
        ToggleSoftwareReceiptButton.Content = _softwareReceiptExpanded ? "收起详情" : "展开详情";
        SoftwareReceiptDetails.IsVisible = _softwareReceiptExpanded;
        SoftwareReceiptDetails.Text = _softwareReceiptExpanded ? FormatSoftwareReceipt(projection, EquipmentKey?.DeviceId, isHistorical) : null;
    }

    private static string FormatSoftwareReceipt(SoftwareReceiptProjection receipt, string? deviceId, bool isHistorical)
    {
        string stage = FormatSoftwareReceiptStage(receipt.State, receipt.Reason, receipt.RollbackConfirmation is not null);
        string rollback = receipt.RollbackConfirmation is { } confirmed
            ? $"已确认（原版本 {confirmed.Version} · 确认于 {FormatTime(confirmed.ConfirmedAt)}）"
            : "未确认";
        return string.Join("\n",
        [
            $"记录性质：{(isHistorical ? $"上次已确认（只读回看，记录于 {FormatTime(receipt.CapturedAt)}）" : "本次维护")}",
            $"任务编号：{receipt.PlanId ?? "暂无"}",
            $"设备编号：{deviceId ?? "未提供"}",
            $"阶段与代码：{stage}",
            $"原版本：{receipt.PreviousVersion ?? "未提供"}",
            $"目标版本：{receipt.TargetVersion ?? "暂无"}",
            $"最近上报版本：{receipt.ObservedVersion ?? "尚无版本回执"}",
            $"任务更新时间：{FormatTime(receipt.PlanUpdatedAt)}",
            $"最近上报时间：{FormatTime(receipt.LastSeenAt)}",
            $"回退确认：{rollback}"
        ]);
    }

    private static string FormatSoftwareReceiptStage(string? state, string? reason, bool rollbackConfirmed)
    {
        if (string.IsNullOrWhiteSpace(state)) return "暂无任务";
        string label = state switch
        {
            "APPROVED" => "更新已批准",
            "DEFERRED" => "等待安全更新时机",
            "INSTALLING" => "等待安装器报告结果",
            "AWAITING_RESTART" => "等待新版教室后台上报",
            "SUCCEEDED" => "升级成功",
            "FAILED" when reason is "ROLLED_BACK" or "ROLLBACK_SUCCEEDED" && rollbackConfirmed => "升级失败（已确认原版本重新运行）",
            "FAILED" when reason is "ROLLED_BACK" or "ROLLBACK_SUCCEEDED" => "升级失败（安装器已报告回退）",
            "FAILED" => "升级失败",
            "CANCELLED" => "更新任务已取消",
            _ => "维护状态待核对"
        };
        string code = string.IsNullOrWhiteSpace(reason) ? state : $"{state} / {reason}";
        return $"{label}（{code}）";
    }

    private static string SoftwareStatusText(SoftwareUpdate snapshot, SoftwareRollbackConfirmation? confirmation) => snapshot.Enrollment switch
    {
        "UNMANAGED" => "设备尚未纳管",
        "INVITED" => "等待教室端确认纳管",
        "MANAGED" when snapshot.IsEnrolled => snapshot.Plan?.State switch
        {
            null => "设备已纳管",
            "APPROVED" => "更新已批准",
            "DEFERRED" when snapshot.Plan.Reason is "BUSY" or "INSTALLER_BUSY" => "等待安装器空闲",
            "DEFERRED" when snapshot.Plan.Reason is "DOWNLOADER_UNAVAILABLE" or "WORKER_UNAVAILABLE" => "需要现场核对维护工具",
            "DEFERRED" => "等待安全更新时机",
            "INSTALLING" => "等待安装器报告结果",
            "AWAITING_RESTART" when snapshot.Plan.Reason is "BUSY" or "INSTALLER_BUSY" => "等待现场安装器退出",
            "AWAITING_RESTART" when snapshot.Plan.Reason is null => "等待新版教室后台上报",
            "AWAITING_RESTART" => "安装结果待核对",
            "SUCCEEDED" when snapshot.ObservedVersion == snapshot.Plan.TargetVersion => "升级成功，已收到新版上报",
            "SUCCEEDED" => "任务已完成，当前版本待核对",
            "FAILED" when confirmation is not null => "升级失败，已确认原版本重新运行",
            "FAILED" when snapshot.Plan.HasRollbackReport => "升级失败，安装器已报告回退",
            "FAILED" when snapshot.Plan.Reason is "ROLLBACK_FAILED" or "RECOVERY_REQUIRED" or "HANDOFF_UNCONFIRMED" => "升级失败，需现场核对恢复",
            "FAILED" when snapshot.Plan.Reason == "APP_START_FAILED" => "教室后台启动失败",
            "FAILED" when snapshot.Plan.Reason is "VERSION_MISMATCH" or "BASELINE_MISMATCH" => "更新前校验失败",
            "FAILED" when snapshot.Plan.Reason is "HANDOFF_NOT_STARTED" or "CLASSROOM_STILL_RUNNING" => "安装未开始",
            "FAILED" => "升级失败",
            "CANCELLED" => "更新任务已取消",
            _ => "更新状态暂不可识别"
        },
        _ => "设备纳管状态暂不可识别"
    };

    private static string SoftwareDetails(SoftwareUpdate snapshot, string? connectivity, SoftwareRollbackConfirmation? confirmation)
    {
        if (snapshot.CanInvite)
            return "邀请仅适用于这台大屏。需在教室端打开 NPDownloader 并确认，学校才可批准指定版本。";
        if (snapshot.Enrollment == "INVITED")
        {
            string connection = connectivity == "OFFLINE" ? "终端最近观测离线。" : "";
            string receipt = snapshot.InvitationLastExchangeAt is { } seen
                ? $"本次邀请期间，学校于 {FormatTime(seen)} 收到最近一次终端维护上报。"
                : snapshot.CanWithdrawInvitation.HasValue ? "尚未收到本次邀请期间的终端维护上报。"
                    : "当前服务未提供本次邀请期间的终端维护上报信息。";
            return connection + receipt + "\n请在此大屏打开 NPDownloader，核对学校、班级和设备后同意纳管。";
        }
        if (!snapshot.IsEnrolled) return "";
        if (snapshot.Plan is { State: "FAILED" } failed)
            return FailedUpdateDetails(snapshot, failed, confirmation);
        if (snapshot.Plan is { IsActive: true } active)
            return (active.State, active.Reason) switch
            {
                ("DEFERRED", "RECORDING_ACTIVE" or "RECORDING_BUSY") => "正在录课或保存录像。终端会等待录课安全结束。",
                ("DEFERRED", "STUDY_ACTIVE" or "STUDY_BUSY") => "正在自习。终端会等待本场自习结束。",
                ("DEFERRED", "CLASS_IN_SESSION") => "当天课程尚未结束。终端会等到课后再次检查。",
                ("DEFERRED", "STATE_UNKNOWN" or "STATUS_UNKNOWN" or "CLASSROOM_STATE_UNKNOWN") => "终端尚不能确认课堂状态，会继续等待。",
                ("DEFERRED", "DOWNLOADER_UNAVAILABLE" or "WORKER_UNAVAILABLE") => "终端无法启动维护工具。请现场确认 NPDownloader 已安装且能够打开，再刷新维护状态。",
                ("DEFERRED", "DOWNLOAD_FAILED") => "更新包暂未下载完成。请现场核对大屏网络，再刷新维护状态。",
                ("DEFERRED" or "AWAITING_RESTART", "BUSY" or "INSTALLER_BUSY") => "终端上次报告维护流程被占用。请等现场安装程序结束后刷新维护状态。若状态一直没有变化，请现场打开已安装的 NPDownloader 核对。",
                ("INSTALLING", _) => "学校正在等待本任务的安装器回执。请先等待。若状态一直没有变化，请现场打开已安装的 NPDownloader 核对。",
                ("AWAITING_RESTART", null) => "安装器已报告安装完成。请等待新版 NPEduTools 启动并上报。若现场确认后台尚未启动，请在本机打开 NPEduTools 后刷新。",
                ("AWAITING_RESTART", _) => "学校尚未收到明确的安装完成回执。请现场打开已安装的 NPDownloader 核对，再刷新维护状态。",
                _ => "终端会在确认课堂空闲后执行批准的更新。"
            };
        if (snapshot.ObservedVersion is null) return "等待终端上报当前版本。";
        if (snapshot.CatalogStatus is "NOT_CONFIGURED" or "UNAVAILABLE") return "学校更新目录暂不可用。";
        if (!snapshot.Catalog.Any(entry => entry.Version == snapshot.ObservedVersion)) return "学校更新目录中没有当前版本的恢复包。";
        return snapshot.EligibleReleases.Any() ? "批准只针对这台设备与所选版本。终端会等待课堂空闲。" : "学校更新目录暂无可批准的更高版本。";
    }

    private static string FailedUpdateDetails(SoftwareUpdate snapshot, SoftwareUpdatePlan plan, SoftwareRollbackConfirmation? confirmation)
    {
        if (confirmation is { } receipt)
        {
            if (snapshot.ObservedVersion is { } current && current != receipt.Version)
                return snapshot.LastSeenAt > receipt.ConfirmedAt
                    ? $"此后最近一次上报的运行版本为 {current}。请按最新上报核对设备。"
                    : $"最近上报的运行版本为 {current}，请刷新核对设备当前状态。";
            return "";
        }

        if (plan.HasRollbackReport)
        {
            string baseline = plan.ValidPreviousVersion is { } previous ? $"本次任务的原版本为 {previous}。" : "";
            return baseline + "学校尚无法确认原版本已重新运行。请现场核对 NPEduTools 是否已启动并连接学校，再刷新维护状态。";
        }

        return plan.Reason switch
        {
            "ROLLBACK_FAILED" => "终端报告回退失败。" + LocalRecoveryHelp,
            "RECOVERY_REQUIRED" => "终端报告需要现场检查恢复记录。" + LocalRecoveryHelp,
            "HANDOFF_UNCONFIRMED" => "学校无法确认本次安装是否已启动。" + LocalRecoveryHelp,
            "APP_START_FAILED" => "安装流程报告无法启动 NPEduTools。请先在本机核对后台状态。" + LocalRecoveryHelp,
            "VERSION_MISMATCH" or "BASELINE_MISMATCH" => "现场版本或已安装文件与任务基线不符，未开始本次安装。请现场核对 NPEduTools 的安装版本与实际运行版本。",
            "HANDOFF_NOT_STARTED" => "本次未启动安装程序。请现场核对 NPEduTools 与已安装的 NPDownloader 状态。",
            "CLASSROOM_STILL_RUNNING" => "教室软件仍在运行，安装器未开始替换文件。请在录课和自习结束后现场核对状态。",
            _ => "学校已收到失败回执。请现场核对终端实际运行版本，必要时打开已安装的 NPDownloader 查看维护状态。"
        };
    }
}
