using System.Globalization;
using Avalonia;
using Avalonia.Automation;
using Avalonia.Controls;
using Avalonia.Interactivity;
using Avalonia.Media;
using Avalonia.Threading;
using NPEduConsole.Core;

namespace NPEduConsole.App;

public sealed partial class ScreenReplacementView : UserControl
{
    private sealed record Scope(ConsoleClient Client, string SchoolId, string ScreenId, DeviceOperationJournal Journal);
    private sealed record Review(ScreenReplacement Request, ScreenReplacementDecision Decision, Guid RequestId);

    private Scope? _scope;
    private CancellationTokenSource? _operation;
    private ScreenReplacementList? _list;
    private Review? _draft, _retry;
    private Button? _draftOpener;
    private DeviceOperationScope? _journalScope;
    private DeviceOperationEntry? _pending;
    private DeviceOperationEntry? _confirmed;
    private bool _journalReady;
    private string? _readError, _feedback;

    public ScreenReplacementView() => InitializeComponent();

    public event Action? CloseRequested;
    public event Action<ConsoleApiException>? SessionExpired;
    public event Action<ScreenReplacementDetail>? HandoverObserved;

    internal async Task OpenAsync(ConsoleClient client, string schoolId, string screenId, string label, DeviceOperationJournal journal)
    {
        Reset();
        var scope = _scope = new(client, schoolId, screenId, journal);
        ReplacementScope.Text = label;
        IsVisible = true;
        await RefreshAsync();
        if (ReferenceEquals(_scope, scope)) RefreshReplacementButton.Focus();
    }

    public void Reset()
    {
        var operation = _operation;
        _operation = null;
        operation?.Cancel();
        _scope = null;
        _list = null;
        _draft = _retry = null;
        _draftOpener = null;
        _journalScope = null;
        _pending = null;
        _confirmed = null;
        _journalReady = false;
        _readError = _feedback = null;
        IsVisible = false;
        Render();
    }

    private void CloseClicked(object? sender, RoutedEventArgs args) => CloseRequested?.Invoke();
    private async void RefreshClicked(object? sender, RoutedEventArgs args) => await RefreshAsync();
    private async void ConfirmClicked(object? sender, RoutedEventArgs args)
    {
        if (_draft is { } review) await SubmitAsync(review);
    }
    private async void RetryClicked(object? sender, RoutedEventArgs args)
    {
        if (_scope is not { } scope || _operation is not null || _retry is not { } original) return;
        using var operation = StartOperation();
        try
        {
            // A previously missing receipt is not permanent permission to retry.
            await LoadAsync(scope, operation);
            if (_operation == operation && _pending?.RequestId == original.RequestId &&
                _retry is { } fresh && fresh.RequestId == original.RequestId)
                await SendReviewAsync(scope, fresh, operation);
        }
        finally { Finish(operation); }
    }

    private void CancelReviewClicked(object? sender, RoutedEventArgs args)
    {
        var opener = _draftOpener;
        _draft = null;
        _draftOpener = null;
        RenderReview();
        opener?.Focus();
    }

    private async Task RefreshAsync()
    {
        if (_scope is not { } scope || _operation is not null || _draft is not null) return;
        using var operation = StartOperation();
        try { await LoadAsync(scope, operation); }
        finally { Finish(operation); }
    }

    private CancellationTokenSource StartOperation()
    {
        _operation = new();
        _list = null;
        _readError = null;
        _retry = null;
        _journalReady = false;
        Render();
        return _operation;
    }

    private void Finish(CancellationTokenSource operation)
    {
        if (_operation != operation) return;
        _operation = null;
        Render();
    }

    private async Task LoadAsync(Scope scope, CancellationTokenSource operation)
    {
        try
        {
            var owner = await scope.Client.IdentifyDeviceOperationOwnerAsync(operation.Token);
            if (_operation != operation) return;
            var journalScope = new DeviceOperationScope(owner.Server, owner.AccountId, scope.SchoolId, scope.ScreenId, "screen-replacement");
            if (_journalScope is not null && _journalScope != journalScope)
            {
                HandleExpired(new ConsoleApiException(401, "登录会话已改变，请重新登录。"));
                return;
            }
            _journalScope = journalScope;
            ReadPending(scope, journalScope);
            ScreenReplacementReviewReference? missing = null;
            if (_journalReady && _pending is { } entry && OriginalReview(journalScope, entry) is { } original)
            {
                try
                {
                    var state = await scope.Client.ReadScreenReplacementReviewAsync(original, operation.Token);
                    if (_operation != operation) return;
                    if (state == ScreenReplacementReceiptState.Accepted)
                        FinishReview(scope, entry.RequestId, original.Decision == ScreenReplacementDecision.Approve
                            ? "学校已记录这次批准。新机交接和首报请查看当前进度。"
                            : "学校已拒绝原审核，该换机申请已取消。");
                    else
                    {
                        missing = original;
                        _feedback = "学校尚未收到原审核，正在核对当前申请。";
                    }
                }
                catch (ConsoleApiException error) when (error.StatusCode is not (401 or 403))
                {
                    if (_operation != operation) return;
                    _feedback = "暂未找到可核对的回执，尚不能确认原审核是否生效。";
                }
            }

            var list = await scope.Client.GetScreenReplacementsAsync(scope.SchoolId, scope.ScreenId, operation.Token);
            if (_operation != operation) return;
            _list = list;
            if (missing is { } unresolved)
            {
                var current = list.Items.SingleOrDefault(item => item.State == "PENDING" && item.PairingId == unresolved.PairingId &&
                    item.ExpectedDeviceId == unresolved.ExpectedDeviceId && item.ExpectedBindingRevision == unresolved.ExpectedBindingRevision &&
                    item.ExpiresAt > DateTimeOffset.UtcNow);
                _retry = current is null ? null : new(current, unresolved.Decision, unresolved.RequestId);
                _feedback = _retry is null ? "原申请已不在当前待审范围，原审核仍待核实。" :
                    "学校尚未收到原审核，同一份申请仍待审核。可按原编号重试。";
            }
            if (list.LatestHandover is { } handover) HandoverObserved?.Invoke(handover);
        }
        catch (ConsoleApiException error)
        {
            if (_operation != operation || HandleExpired(error)) return;
            if (error.StatusCode == 403) HideReviewEvidence();
            _readError = error.Message;
            _list = null;
        }
        catch (OperationCanceledException) when (operation.IsCancellationRequested) { }
    }

    private void ReadPending(Scope scope, DeviceOperationScope journalScope)
    {
        _journalReady = false;
        try
        {
            _pending = scope.Journal.Read(journalScope);
            if (_pending is { } entry && OriginalReview(journalScope, entry) is null)
            {
                _feedback = "本机原审核记录不完整。请先恢复记录，再继续办理。";
                return;
            }
            _journalReady = true;
        }
        catch (Exception error) when (DeviceOperationJournal.IsAccessError(error))
        { _feedback = "暂无法读取本机原审核记录，请刷新后再办理。"; }
    }

    private async Task SubmitAsync(Review review)
    {
        if (_scope is not { } scope || _operation is not null || _journalScope is not { } journalScope ||
            !_journalReady || _pending is not null) return;
        _draft = null;
        _draftOpener = null;
        using var operation = StartOperation();
        try
        {
            var entry = new DeviceOperationEntry(review.RequestId, review.Request.ExpectedDeviceId, review.Request.ExpectedBindingRevision,
                Action: review.Decision == ScreenReplacementDecision.Approve ? "APPROVE" : "REJECT", PairingId: review.Request.PairingId);
            bool reserved;
            try
            {
                // Reserve before sending so cancellation, close, or process exit never loses the original number.
                reserved = scope.Journal.Reserve(journalScope, entry);
            }
            catch (Exception error) when (DeviceOperationJournal.IsAccessError(error))
            {
                _journalReady = false;
                _feedback = "本机未能保存原审核编号，本次没有发给学校。请刷新后重试。";
                return;
            }
            if (!reserved) await LoadAsync(scope, operation);
            else
            {
                _pending = entry;
                _confirmed = null;
                await SendReviewAsync(scope, review, operation);
            }
        }
        finally { Finish(operation); }
        if (ReferenceEquals(_scope, scope)) RefreshReplacementButton.Focus();
    }

    private async Task SendReviewAsync(Scope scope, Review review, CancellationTokenSource operation)
    {
        _feedback = "正在提交原审核…";
        _retry = null;
        Render();
        try
        {
            var receipt = await scope.Client.ReviewScreenReplacementAsync(review.Request, review.Decision, review.RequestId, operation.Token);
            if (_operation != operation) return;
            FinishReview(scope, review.RequestId, receipt.State switch
            {
                "APPROVED" => "学校已批准。新机现场确认成功后才会接替旧机。",
                "ACTIVATED" => "学校已受理原审核，当前进度请查看最近一次交接。",
                "CANCELLED" when review.Decision == ScreenReplacementDecision.Reject => "学校已拒绝原审核，该换机申请已取消。",
                _ => "学校已受理原审核，这份申请目前已取消。"
            });
        }
        catch (ConsoleApiException error)
        {
            if (_operation != operation || HandleExpired(error)) return;
            if (error.StatusCode == 403)
            {
                HideReviewEvidence();
                _readError = "当前账号暂无法审核这台大屏。";
                return;
            }
            _feedback = error.Message;
        }
        catch (OperationCanceledException) when (operation.IsCancellationRequested) { return; }
        await LoadAsync(scope, operation);
    }

    private void FinishReview(Scope scope, Guid requestId, string confirmation)
    {
        if (_journalScope is not { } journalScope || _pending is not { } pending || pending.RequestId != requestId) return;
        _confirmed = pending;
        _feedback = confirmation;
        try
        {
            scope.Journal.Remove(journalScope, requestId);
            _pending = null;
        }
        catch (Exception error) when (DeviceOperationJournal.IsAccessError(error))
        {
            _journalReady = false;
            _feedback += " 本机记录未能更新，请刷新。";
        }
    }

    private void HideReviewEvidence()
    {
        _pending = null;
        _confirmed = null;
        _retry = null;
        _journalReady = false;
        _feedback = null;
    }

    private static ScreenReplacementReviewReference? OriginalReview(DeviceOperationScope scope, DeviceOperationEntry original)
    {
        if (original.PairingId is not { } pairing || pairing == Guid.Empty || original.RequestId == Guid.Empty ||
            original.DeviceId == Guid.Empty || original.BindingRevision is < 1 or > 9007199254740991L ||
            original.Action is not ("APPROVE" or "REJECT")) return null;
        return new(scope.SchoolId, scope.ScreenId, pairing, original.RequestId, original.DeviceId, original.BindingRevision,
            original.Action == "APPROVE" ? ScreenReplacementDecision.Approve : ScreenReplacementDecision.Reject);
    }

    private bool HandleExpired(ConsoleApiException error)
    {
        if (error.StatusCode != 401) return false;
        SessionExpired?.Invoke(error);
        Reset();
        return true;
    }

    private void Render()
    {
        ReplacementStatus.Text = _readError ?? (_operation is not null ? "正在核对学校换机记录…" :
            _list?.Items.Count > 0 ? "当前换机申请" : "当前没有待处理的换机申请。");
        ReplacementFeedback.Text = _feedback;
        ReplacementFeedback.IsVisible = _feedback is not null;
        var original = _pending ?? _confirmed;
        ReplacementOriginalNumber.Text = original is null ? null :
            $"原审核 · {OriginalActionLabel(original.Action)}\n编号 {original.RequestId:D}";
        ReplacementOriginalNumber.IsVisible = original is not null;
        ReplacementOriginal.IsVisible = original is not null || _feedback is not null;
        ReplacementItems.Children.Clear();
        if (_list is { } list)
            foreach (var row in list.Items) ReplacementItems.Children.Add(BuildRequest(row));
        ReplacementLatest.IsVisible = _list?.LatestHandover is not null;
        ReplacementLatestText.Text = _list?.LatestHandover is { } latest
            ? $"{latest.Request.CurrentDeviceName} → {latest.Request.DeviceName}\n{ProgressText(latest)}\n新机编号 {latest.DeviceId:D}"
            : null;
        RenderReview();
    }

    private void RenderReview()
    {
        bool busy = _operation is not null;
        ReplacementItems.IsEnabled = !busy && _draft is null && _pending is null && _journalReady;
        RefreshReplacementButton.Content = _pending is null ? "刷新进度" : "核对原审核";
        RefreshReplacementButton.IsEnabled = !busy && _draft is null;
        RetryReplacementButton.IsVisible = !busy && _retry is not null && _journalReady;
        ReplacementConfirmation.IsVisible = _draft is not null;
        if (_draft is not { } draft) return;
        bool approve = draft.Decision == ScreenReplacementDecision.Approve;
        ConfirmReplacementButton.Content = approve ? "确认批准" : "确认拒绝";
        string question = approve
            ? $"批准「{draft.Request.DeviceName}」接替「{draft.Request.CurrentDeviceName}」？新机须在现场确认成功，旧机届时才会停用。"
            : $"拒绝「{draft.Request.DeviceName}」接替「{draft.Request.CurrentDeviceName}」的申请？本次决定不会改变旧机绑定。";
        ReplacementReviewText.Text = $"{question}\n旧机编号 {draft.Request.ExpectedDeviceId:D}\n申请编号 {draft.Request.PairingId:D}";
    }

    private Control BuildRequest(ScreenReplacement item)
    {
        var row = new StackPanel { Spacing = 5 };
        row.Children.Add(new TextBlock { Text = $"{item.DeviceName} · {item.AppVersion}", Classes = { "label" }, TextWrapping = TextWrapping.Wrap });
        row.Children.Add(new TextBlock { Text = $"申请中的旧机 {item.CurrentDeviceName}（{item.ExpectedDeviceId:D}）\n申请编号 {item.PairingId:D}",
            Classes = { "muted" }, TextWrapping = TextWrapping.Wrap });
        string status = item.State == "PENDING" ? "待学校审核" : "待新机现场确认";
        row.Children.Add(new TextBlock { Text = $"{status} · 有效至 {LocalTime(item.ExpiresAt)}", Classes = { "muted" }, TextWrapping = TextWrapping.Wrap });
        if (item.State == "PENDING")
        {
            var actions = new WrapPanel { ItemSpacing = 8, LineSpacing = 8 };
            actions.Children.Add(ReviewButton(item, ScreenReplacementDecision.Approve, "批准"));
            actions.Children.Add(ReviewButton(item, ScreenReplacementDecision.Reject, "拒绝"));
            row.Children.Add(actions);
        }
        return new Border { Child = row, Classes = { "card" }, Padding = new Thickness(12) };
    }

    private Button ReviewButton(ScreenReplacement item, ScreenReplacementDecision decision, string label)
    {
        var button = new Button { Content = label, Classes = { "action" } };
        AutomationProperties.SetName(button, $"{label}换机申请 {item.DeviceName}");
        AutomationProperties.SetAutomationId(button, $"ScreenReplacement{decision}-{item.PairingId:D}");
        button.Click += (_, _) =>
        {
            if (_operation is not null || _pending is not null || _draft is not null || !_journalReady) return;
            var draft = _draft = new(item, decision, Guid.NewGuid());
            _draftOpener = button;
            RenderReview();
            Dispatcher.UIThread.Post(() =>
            {
                if (_draft != draft) return;
                ReplacementConfirmation.BringIntoView();
                ConfirmReplacementButton.Focus();
            }, DispatcherPriority.Loaded);
        };
        return button;
    }

    private static string ProgressText(ScreenReplacementDetail detail) => detail.Progress switch
    {
        "AWAITING_CONFIRMATION" => "待新机现场确认。",
        "AWAITING_REPORT" => "已交接，待新机首报。",
        "REPORTED" when detail.FirstReportedAt is { } first => $"新机已上报。首报 {LocalTime(first)}。",
        "EXPIRED" => "这份申请已过期。",
        "CANCELLED" => "这份申请已取消。",
        _ => "这份申请待学校审核。"
    };

    private static string OriginalActionLabel(string? action) => action switch
    {
        "APPROVE" => "批准换机",
        "REJECT" => "拒绝换机",
        _ => "换机审核"
    };

    private static string LocalTime(DateTimeOffset value) => value.ToLocalTime().ToString("yyyy-MM-dd HH:mm:ss", CultureInfo.InvariantCulture);
}
