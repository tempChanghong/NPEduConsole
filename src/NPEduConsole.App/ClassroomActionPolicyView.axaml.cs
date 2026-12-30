using System.Globalization;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Interactivity;
using Avalonia.Threading;
using NPEduConsole.Core;

namespace NPEduConsole.App;

public sealed partial class ClassroomActionPolicyView : UserControl
{
    internal sealed class Pending
    {
        internal Guid? CredentialRequest { get; set; }
        public PendingWrite? Write { get; set; }
    }

    internal sealed record PendingWrite(Guid RequestId, ClassroomActionChange Change, string Version, string? ScopeLabel, string? TermLabel,
        bool Restored = false);
    private sealed record Choice(string Id, string Label)
    {
        public override string ToString() => Label;
    }
    private sealed record PolicyControls(ComboBox Source, ComboBox Mode, ComboBox Factor, TextBlock ModeRead, TextBlock FactorRead,
        bool CanUseLegacy = false, bool IsUninstall = false, bool IsStudyBanjian = false);

    private sealed record HistoricalKeyRow(ClassroomHistoricalUsbKey Key)
    {
        public override string ToString() => $"{Key.Label}\n{HistoricalTermText(Key.Term)} · {ScopeText(Key.ScopeKind, Key.ScopeName, Key.ScopeId, Key.ScopeState)}\n钥匙编号 {Key.KeyId}";
    }

    private static readonly Choice[] Modes = [new("ALLOW", "允许现场操作"), new("VERIFY", "验证后允许"), new("DENY", "禁止现场操作")];
    private static readonly Choice LegacyMode = new("LEGACY", "沿用原行为");
    private static readonly Choice[] ClassroomModes = [LegacyMode, .. Modes];
    private static readonly Choice[] UninstallModes = [new("VERIFY", "需要验证"), new("DENY", "禁止卸载")];
    private static readonly Choice[] StudyBanjianModes = [new("ALLOW", "免密打开"), new("VERIFY", "需班级口令"), new("DENY", "禁止打开")];
    private static readonly Choice FollowGrade = new("GRADE", "跟随年级");
    private static readonly Choice ThisClass = new("CLASS", "本班自定");
    private static readonly Choice[] PolicySources = [FollowGrade, ThisClass];
    private static readonly Choice[] Factors = [new("CLASS_PASSWORD", "本班口令"), new("USB", "登记 U 盘"), new("ANY", "口令或 U 盘（任一）"), new("ALL", "口令与 U 盘（全部）")];
    private static readonly ClassroomActionRules InitialRules = new(new("VERIFY", "CLASS_PASSWORD"), new("VERIFY", "CLASS_PASSWORD"));
    private static readonly TimeSpan ReceiptFreshnessWindow = TimeSpan.FromSeconds(90);
    private const string StaleReceiptText = "历史回执 · 已超过 90 秒，待同步确认";
    private readonly ConsoleClient _client = null!;
    private readonly School _school = null!;
    private readonly Pending _pending = new();
    private readonly PolicyControls[] _policyRows = [];
    private readonly CancellationTokenSource _lifetime = new();
    private readonly PolicyPendingReceiptStore _policyStore = new(null);
    private readonly TimeProvider _clock;
    private DispatcherTimer? _receiptFreshnessTimer;
    private DeviceOperationOwner? _owner;
    private ClassroomActionCatalog? _catalog;
    private ClassroomActionScope? _scope;
    private ClassroomActionRules? _baselineRules;
    private ClassroomActionOverrides? _baselineOverrides;
    private ClassroomActionPreview? _preview;
    private ClassroomActionChange? _change;
    private ClassroomUsbEnrollment? _enrollment;
    private long _scopeCapturedAt;
    private int _freshScreens;
    private bool _busy, _posting, _closed, _updatingChoices, _missingReceipt, _showingHistory, _loadingRules;
    private bool _narrow, _verifyStep;
    internal event Action<ConsoleApiException>? AccessLost;
    internal Action? CloseRequested { get; set; }

    public ClassroomActionPolicyView()
    {
        _clock = TimeProvider.System;
        InitializeComponent();
    }

    internal ClassroomActionPolicyView(ConsoleClient client, School school, Pending pending)
        : this(client, school, pending, null, null) { }

    internal ClassroomActionPolicyView(ConsoleClient client, School school, Pending pending, PolicyPendingReceiptStore? policyStore,
        TimeProvider? clock = null) : this()
    {
        _client = client;
        _school = school;
        _pending = pending;
        _policyStore = policyStore ?? new PolicyPendingReceiptStore(null);
        _clock = clock ?? TimeProvider.System;
        ActionCredentialProgress.LookupRequested += request => LookupCredentialProgress(request);
        if (_pending.CredentialRequest is { } credentialRequest) ActionCredentialProgress.Open(credentialRequest);
        ActionPolicyContext.Text = school.Name;
        _policyRows =
        [
            new(ActionPolicyStopSource, ActionPolicyStopMode, ActionPolicyStopFactor, ActionPolicyStopModeRead, ActionPolicyStopFactorRead),
            new(ActionPolicyExitSource, ActionPolicyExitMode, ActionPolicyExitFactor, ActionPolicyExitModeRead, ActionPolicyExitFactorRead),
            new(ActionPolicyClassroomSource, ActionPolicyClassroomMode, ActionPolicyClassroomFactor,
                ActionPolicyClassroomModeRead, ActionPolicyClassroomFactorRead, CanUseLegacy: true),
            new(ActionPolicyManualStudySource, ActionPolicyManualStudyMode, ActionPolicyManualStudyFactor,
                ActionPolicyManualStudyModeRead, ActionPolicyManualStudyFactorRead, CanUseLegacy: true),
            new(ActionPolicyManualRecordingSource, ActionPolicyManualRecordingMode, ActionPolicyManualRecordingFactor,
                ActionPolicyManualRecordingModeRead, ActionPolicyManualRecordingFactorRead, CanUseLegacy: true),
            new(ActionPolicyUninstallSource, ActionPolicyUninstallMode, ActionPolicyUninstallFactor,
                ActionPolicyUninstallModeRead, ActionPolicyUninstallFactorRead, IsUninstall: true),
            new(ActionPolicyStudyBanjianSource, ActionPolicyStudyBanjianMode, ActionPolicyStudyBanjianFactor,
                ActionPolicyStudyBanjianModeRead, ActionPolicyStudyBanjianFactorRead, IsStudyBanjian: true)
        ];
        foreach (var row in _policyRows)
        {
            row.Source.ItemsSource = PolicySources;
            row.Factor.ItemsSource = Factors;
        }
        ActionPolicyTabs.SelectionChanged += (_, args) =>
        {
            if (ReferenceEquals(args.Source, ActionPolicyTabs)) UpdateActions();
        };
        ActionPolicyKind.SelectedIndex = 0;
        ActionPolicyUsbLabel.TextChanged += UsbChanged;
        _verifyStep = pending.Write is not null || pending.CredentialRequest is not null;
        SizeChanged += (_, args) =>
        {
            _narrow = args.NewSize.Width < 880;
            ActionPolicyRuleGrid.Classes.Set("compact-policy", args.NewSize.Height < 510);
            UpdateActions();
        };
        _receiptFreshnessTimer = new DispatcherTimer { Interval = TimeSpan.FromSeconds(1) };
        _receiptFreshnessTimer.Tick += (_, _) =>
        {
            if (!_showingHistory && _scope is { } scope && _freshScreens != scope.Screens.Count(screen => ReceiptFresh(scope, screen)))
                RefreshReceiptFreshness();
        };
        UpdateActions();
    }

    internal Task StartAsync(ClassroomActionTarget? initial = null, bool fromScreen = false)
    {
        if (initial is { ScopeKind: "CLASS" }) ActionPolicyClose.Content = fromScreen ? "返回大屏详情" : "返回班级";
        _receiptFreshnessTimer?.Start();
        return RunAsync(async ct =>
        {
            await AttachPendingAsync(ct);
            await LoadCatalogAsync(ct);
            if (_closed || initial is not { ScopeKind: "CLASS" } || _pending.Write is not null) return;
            ActionPolicyKind.SelectedIndex = 1;
            UpdateTargets(_catalog?.Term?.Id == initial.TermId ? initial.ScopeId : null);
            if (SelectedTarget != initial) ActionPolicyStatus.Text = "学期或班级已变化，请返回班级目录刷新。";
        });
    }

    internal bool CanClose()
    {
        if (_closed || !_posting && (!HasRuleDraft || _pending.Write is not null)) return true;
        ActionPolicyStatus.Text = _posting ? "正在提交原申请，请等回执或进入待核对。" :
            "已保留当前草稿。请先发布或放弃本次修改，再返回。";
        return false;
    }

    internal void End()
    {
        if (_closed) return;
        _closed = true;
        _receiptFreshnessTimer?.Stop();
        _lifetime.Cancel();
        ClearPreview();
        _scope = null;
        _catalog = null;
    }

    private bool HasRuleDraft => _scope is not null && !_loadingRules &&
        (ClassInheritance ? _baselineOverrides != ReadOverrides() : _baselineRules != ReadRules());

    // Both dates come from KV. Count local elapsed time from request start, never from the PC wall clock.
    private bool ReceiptFresh(ClassroomActionScope scope, ClassroomActionScreen screen)
    {
        if (!screen.ObservationCurrent || screen.ObservedAt is not { } at || at > scope.ServerTime) return false;
        return _clock.GetElapsedTime(_scopeCapturedAt) < ReceiptFreshnessWindow - (scope.ServerTime - at);
    }

    private async Task AttachPendingAsync(CancellationToken ct)
    {
        DeviceOperationOwner owner;
        try { owner = await _client.IdentifyDeviceOperationOwnerAsync(ct); }
        catch (ConsoleApiException error) when (error.StatusCode is not (401 or 403)) { return; }
        if (_closed) return;
        _owner = owner;
        var scope = PendingScope(owner);
        if (_pending.Write is { } pending)
        {
            if (!pending.Restored) TryPersistPending(pending);
            return;
        }
        PolicyPendingReceipt? stored;
        try { stored = _policyStore.Read(scope); }
        catch (Exception error) when (PolicyPendingReceiptStore.IsAccessError(error))
        {
            ReceiptStorageWarning.IsVisible = true;
            return;
        }
        if (stored is null || stored.PolicyKind != "classroom-action" || stored.SchoolId != _school.Id) return;
        _pending.Write = new PendingWrite(stored.RequestId,
            new ClassroomActionChange(stored.TermId, stored.ScopeKind, stored.ScopeId, stored.ActionKind, null, null, stored.KeyId),
            "", stored.ScopeLabel, stored.TermLabel, Restored: true);
    }

    private PolicyPendingScope PendingScope(DeviceOperationOwner owner) =>
        new(owner.Server, owner.AccountId, _school.Id, "classroom-action");

    private bool TryPersistPending(PendingWrite pending)
    {
        if (_owner is not { } owner) return false;
        var entry = new PolicyPendingReceipt(owner.Server, owner.AccountId, _school.Id, "classroom-action", pending.RequestId,
            pending.Change.TermId, pending.Change.ScopeKind, pending.Change.ScopeId, StoredLabel(pending.ScopeLabel), StoredLabel(pending.TermLabel),
            pending.Change.Operation, pending.Change.UsbKey?.KeyId ?? pending.Change.KeyId, _clock.GetUtcNow());
        try { return _policyStore.Reserve(entry); }
        catch (Exception error) when (PolicyPendingReceiptStore.IsAccessError(error)) { return false; }
    }

    private static string? StoredLabel(string? value) => value is { Length: > 256 } ? value[..256] : value;

    private void ForgetPersisted(Guid requestId)
    {
        if (_owner is not { } owner) return;
        try { _policyStore.Remove(PendingScope(owner), requestId); }
        catch (Exception error) when (PolicyPendingReceiptStore.IsAccessError(error)) { }
    }

    internal void RefreshReceiptFreshness()
    {
        if (_closed || _showingHistory || _scope is not { } scope) return;
        var evidence = Evidence(scope, _catalog?.SupportsManagedBackgroundPolicy == true).ToArray();
        ActionPolicyScreenEvidence.ItemsSource = evidence.Length == 0 ? new[] { "所选范围当前没有启用的大屏。" } : evidence;
        UpdateManagedBgMigration(scope);
    }

    private void EditStepClicked(object? sender, RoutedEventArgs args)
    {
        if (_preview is not null)
        {
            ReviewBackClicked(sender, args);
            return;
        }
        _verifyStep = false;
        UpdateActions();
    }

    private void VerifyStepClicked(object? sender, RoutedEventArgs args)
    {
        _verifyStep = true;
        UpdateActions();
    }

    private ClassroomActionTarget? SelectedTarget => _catalog?.Term is { } term && ActionPolicyTarget.SelectedItem is Choice choice
        ? new(term.Id, ActionPolicyKind.SelectedIndex == 0 ? "GRADE" : "CLASS", choice.Id) : null;
    private bool ClassInheritance => _scope?.ScopeKind == "CLASS" && _catalog?.SupportsClassroomActionInheritance == true;

    private ClassroomHistoricalUsbKey? SelectedHistoricalKey => (ActionPolicyHistoryList.SelectedItem as HistoricalKeyRow)?.Key;

    private bool MatchesSelection(ClassroomActionChange change) => _showingHistory
        ? SelectedHistoricalKey is { } key && change.Operation == "REVOKE_USB" && change.Target == key.Target && change.KeyId == key.KeyId
        : SelectedTarget == change.Target;

    private async Task LoadCatalogAsync(CancellationToken ct)
    {
        var selected = SelectedTarget;
        var catalog = await _client.GetClassroomActionCatalogAsync(_school.Id, ct);
        if (_closed) return;
        _catalog = catalog;
        ActionPolicyContext.Text = catalog.Term is { } term ? $"{_school.Name} · 正在使用 {term.Name}" : $"{_school.Name} · 当前没有启用学期";
        UpdateTargets(selected?.TermId == catalog.Term?.Id ? selected?.ScopeId : null);
        if (SelectedTarget is { } target) await ReadScopeAsync(target, ct);
        else ActionPolicyStatus.Text = catalog.Term is null ? "启用学期后可发布策略。现在仍可从「历史 U 盘登记」挂失。" : "请选择年级或班级，再读取当前范围。";
        if (_pending.Write is { } pending) ShowPending(pending);
    }

    private void UpdateTargets(string? selected)
    {
        var choices = ActionPolicyKind.SelectedIndex == 0 ? _catalog?.Grades.Select(grade => new Choice(grade.Id, grade.ToString())) :
            _catalog?.Rooms.Select(room =>
            {
                var grade = _catalog.Grades.FirstOrDefault(item => item.Id == room.GradeId);
                return new Choice(room.Id, grade is null ? room.ToString() : $"{grade.Name} · {room}");
            });
        var rows = choices?.ToArray() ?? [];
        _updatingChoices = true;
        ActionPolicyTarget.ItemsSource = rows;
        ActionPolicyTarget.SelectedItem = rows.FirstOrDefault(choice => choice.Id == selected);
        _updatingChoices = false;
        ClearScope();
    }

    private void KindChanged(object? sender, SelectionChangedEventArgs args)
    {
        if (!_updatingChoices) UpdateTargets(null);
    }

    private void TargetChanged(object? sender, SelectionChangedEventArgs args)
    {
        if (!_updatingChoices) ClearScope();
    }

    private void ClearScope()
    {
        ClearPreview();
        _scope = null;
        _scopeCapturedAt = 0;
        ManagedBgBanner.IsVisible = false;
        ActionPolicyUsbLabel.Clear();
        ActionPolicyUsbVolumes.ItemsSource = null;
        ActionPolicyUsbRegistry.ItemsSource = null;
        ActionPolicyScreenEvidence.ItemsSource = null;
        ActionPolicyStatus.Text = SelectedTarget is null ? "先选择要办理的范围。" : "读取所选范围后可编辑、登记或核对大屏。";
        if (_pending.Write is { } pending) ShowPending(pending);
        UpdateActions();
    }

    private async Task ReadScopeAsync(ClassroomActionTarget target, CancellationToken ct)
    {
        var started = _clock.GetTimestamp();
        var scope = await _client.GetClassroomActionScopeAsync(_school.Id, target, ct);
        if (_closed || target != SelectedTarget) return;
        _scope = scope;
        _scopeCapturedAt = started;
        var inherited = target.ScopeKind == "CLASS" ? scope.Rooms.Single().Before : null;
        var rules = (target.ScopeKind == "CLASS" ? inherited?.Actions : scope.SavedActions) ??
            (ClassInheritance || EditIndependentGradeRules ? null : InitialRules);
        _loadingRules = true;
        LoadRow(_policyRows[0], rules?.StopScheduledMonitoring, inherited?.ActionOrigins?.StopScheduledMonitoring);
        LoadRow(_policyRows[1], rules?.ExitBackground, inherited?.ActionOrigins?.ExitBackground);
        LoadRow(_policyRows[2], rules?.SwitchClassroomMode, inherited?.ActionOrigins?.SwitchClassroomMode);
        LoadRow(_policyRows[3], rules?.StartManualStudy, inherited?.ActionOrigins?.StartManualStudy);
        LoadRow(_policyRows[4], rules?.StartManualRecording, inherited?.ActionOrigins?.StartManualRecording);
        LoadRow(_policyRows[5], rules?.UninstallTools, inherited?.ActionOrigins?.UninstallTools);
        LoadRow(_policyRows[6], rules?.OpenStudyBanjian, inherited?.ActionOrigins?.OpenStudyBanjian);
        _baselineRules = ClassInheritance ? null : ReadRules();
        _baselineOverrides = ClassInheritance ? ReadOverrides() : null;
        _loadingRules = false;
        ActionPolicyFollowNote.IsVisible = ClassInheritance;
        ActionPolicyModeNote.Text = ClassInheritance ? "没有年级规则时，跟随项沿用教室端原行为。" :
            _catalog?.SupportsClassroomActionInheritance == true ? "各班跟随年级的项目会采用这里的设置。" :
            _catalog?.SupportsClassroomModeSwitch == true ? "此服务器的班级覆盖包含整套策略。课堂模式需由支持此项的大屏应用。" :
            "当前服务器仍沿用教室端的课堂模式规则。升级服务器后可统一设置。";
        string savedStatus = scope.SavedClassActionOverrides is not null ? "已发布：逐项设置" :
            scope.SavedActions is not null ? (target.ScopeKind == "GRADE" ? "已发布：年级默认" : "已发布：整套班级设置") :
            inherited?.Source == "GRADE" ? "当前生效：继承年级默认" : "当前生效：沿用原教室端规则";
        ActionPolicySource.Text = savedStatus;
        ActionPolicyInherit.Content = target.ScopeKind == "GRADE" ? "撤下年级默认" : ClassInheritance ? "全部恢复继承" : "恢复继承";
        ActionPolicyUsbRegistry.ItemsSource = scope.UsbKeys.Select(key => new Choice(key.KeyId, key.Label)).ToArray();
        var evidence = Evidence(scope, _catalog?.SupportsManagedBackgroundPolicy == true).ToArray();
        ActionPolicyScreenEvidence.ItemsSource = evidence.Length == 0 ? new[] {"所选范围当前没有启用的大屏。"} : evidence;
        UpdateManagedBgMigration(scope);
        ActionPolicyStatus.Text = $"已读取 {scope.Rooms.Length} 个班、{scope.Screens.Length} 台大屏。设备回执可在「逐屏核对」查看。";
        if (_pending.Write is { } pending) ShowPending(pending);
        UpdateActions();
    }

    private void LoadRow(PolicyControls row, ClassroomActionRule? rule, string? origin)
    {
        row.Source.SelectedItem = ClassInheritance && origin != "CLASS" ? FollowGrade : ThisClass;
        DisplayRule(row, rule);
    }

    private bool EditIndependentGradeRules => _catalog?.SupportsStudyBanjianPolicy == true && _scope?.ScopeKind == "GRADE";

    private void DisplayRule(PolicyControls row, ClassroomActionRule? rule)
    {
        var choices = row.IsStudyBanjian ? StudyBanjianModes : row.IsUninstall ? UninstallModes :
            row.CanUseLegacy || EditIndependentGradeRules || Equals(row.Source.SelectedItem, FollowGrade) ? ClassroomModes : Modes;
        if (ReferenceEquals(row.Mode, ActionPolicyExitMode) && _catalog?.SupportsManagedBackgroundPolicy == true)
        {
            choices = choices.Where(item => item.Id != "ALLOW").ToArray();
            if (rule?.Mode == "ALLOW") choices = [new("ALLOW", "旧规则 · 允许直接退出"), .. choices];
        }
        row.Mode.ItemsSource = choices;
        string defaultMode = row.IsStudyBanjian ? "ALLOW" : row.IsUninstall ? "DENY" : LegacyMode.Id;
        row.Mode.SelectedItem = choices.Single(item => item.Id == (rule?.Mode ?? defaultMode));
        row.Factor.SelectedItem = Factors.FirstOrDefault(item => item.Id == rule?.Factor) ?? Factors[0];
    }

    private void SourceChanged(object? sender, SelectionChangedEventArgs args)
    {
        if (_loadingRules || !ClassInheritance || _policyRows.FirstOrDefault(row => row.Source == sender) is not { } row ||
            row.Source.SelectedItem is not Choice choice) return;
        var grade = _scope?.InheritedGradeActions;
        var rule = row.Source.Name switch
        {
            nameof(ActionPolicyStopSource) => grade?.StopScheduledMonitoring,
            nameof(ActionPolicyExitSource) => grade?.ExitBackground,
            nameof(ActionPolicyManualStudySource) => grade?.StartManualStudy,
            nameof(ActionPolicyManualRecordingSource) => grade?.StartManualRecording,
            nameof(ActionPolicyUninstallSource) => grade?.UninstallTools,
            nameof(ActionPolicyStudyBanjianSource) => grade?.OpenStudyBanjian,
            _ => grade?.SwitchClassroomMode
        };
        if (choice == ThisClass && !row.CanUseLegacy && !row.IsUninstall && !row.IsStudyBanjian && rule is null) rule = InitialRules.StopScheduledMonitoring;
        DisplayRule(row, rule);
        UpdateActions();
    }

    private async void LoadClicked(object? sender, RoutedEventArgs args)
    {
        if (SelectedTarget is { } target) await RunAsync(ct => ReadScopeAsync(target, ct));
    }

    private async void RefreshClicked(object? sender, RoutedEventArgs args) => await RunAsync(_showingHistory ? ReadHistoryAsync : LoadCatalogAsync);

    private async void RefreshReceiptClicked(object? sender, RoutedEventArgs args)
    {
        if (_scope is not { } scope) return;
        var target = new ClassroomActionTarget(scope.TermId, scope.ScopeKind, scope.ScopeId);
        await RunAsync(async ct =>
        {
            var started = _clock.GetTimestamp();
            var refreshed = await _client.GetClassroomActionScopeAsync(_school.Id, target, ct);
            if (_closed || _scope is not { } existing || existing.TermId != target.TermId ||
                existing.ScopeKind != target.ScopeKind || existing.ScopeId != target.ScopeId) return;
            // Refresh only observations. The saved rules, baseline and every open draft row stay untouched.
            _scope = refreshed with
            {
                SavedActions = existing.SavedActions,
                SavedClassActionOverrides = existing.SavedClassActionOverrides,
                InheritedGradeActions = existing.InheritedGradeActions,
                UsbKeys = existing.UsbKeys
            };
            _scopeCapturedAt = started;
            var evidence = Evidence(_scope, _catalog?.SupportsManagedBackgroundPolicy == true).ToArray();
            ActionPolicyScreenEvidence.ItemsSource = evidence.Length == 0 ? new[] { "所选范围当前没有启用的大屏。" } : evidence;
            UpdateManagedBgMigration(_scope);
            ActionPolicyStatus.Text = HasRuleDraft
                ? "已刷新逐屏回执；未发布的草稿保持不变。"
                : $"已刷新 {refreshed.Screens.Length} 台大屏回执。";
        });
    }

    private async void OpenHistoryClicked(object? sender, RoutedEventArgs args) => await RunAsync(async ct =>
    {
        _showingHistory = true;
        _verifyStep = false;
        UpdateActions();
        await ReadHistoryAsync(ct);
        if (!_closed) ActionPolicyHistoryList.Focus();
    });

    private async Task ReadHistoryAsync(CancellationToken ct)
    {
        var original = SelectedHistoricalKey?.KeyId;
        var registry = await _client.GetClassroomHistoricalUsbKeysAsync(_school.Id, ct);
        if (_closed || !_showingHistory) return;
        var rows = registry.Keys.Select(key => new HistoricalKeyRow(key)).ToArray();
        ActionPolicyHistoryList.ItemsSource = rows;
        ActionPolicyHistoryList.SelectedItem = rows.FirstOrDefault(row => row.Key.KeyId == original);
        ActionPolicyStatus.Text = rows.Length == 0 ? "本校没有仍有效的历史登记。" : $"找到 {rows.Length} 支仍有效的历史登记。请选择原登记预览挂失。";
        if (_pending.Write is { } pending) ShowPending(pending);
    }

    private void HistoryBackClicked(object? sender, RoutedEventArgs args)
    {
        _showingHistory = false;
        ActionPolicyHistoryList.ItemsSource = null;
        ActionPolicyStatus.Text = _scope is null ? "请选择要办理的范围。" : "已返回原策略范围。";
        UpdateActions();
        ActionPolicyOpenHistory.Focus();
    }

    private async void DiscardRuleClicked(object? sender, RoutedEventArgs args)
    {
        if (SelectedTarget is { } target)
            await RunAsync(ct => ReadScopeAsync(target, ct));
    }

    private async void PreviewHistoricalRevokeClicked(object? sender, RoutedEventArgs args)
    {
        if (_showingHistory && SelectedHistoricalKey is { } key)
            await RunAsync(ct => PreviewAsync(new(key.Term.Id, key.ScopeKind, key.ScopeId, "REVOKE_USB", null, null, key.KeyId), ct));
    }
    private void RuleChanged(object? sender, SelectionChangedEventArgs args)
    {
        if (!_loadingRules) UpdateActions();
    }
    private void UsbChanged(object? sender, RoutedEventArgs args) => UpdateActions();
    private void ConfirmedChanged(object? sender, RoutedEventArgs args) => UpdateActions();
    private void CloseClicked(object? sender, RoutedEventArgs args) => CloseRequested?.Invoke();

    private async void ScanUsbClicked(object? sender, RoutedEventArgs args) => await RunAsync(async ct =>
    {
        var volumes = await Task.Run(ClassroomUsbMedia.List, ct);
        if (_closed) return;
        var current = ActionPolicyUsbVolumes.SelectedItem as ClassroomUsbVolume;
        ActionPolicyUsbVolumes.ItemsSource = volumes;
        ActionPolicyUsbVolumes.SelectedItem = volumes.SingleOrDefault(volume => volume.Root == current?.Root && volume.MediaHash == current.MediaHash);
        ActionPolicyStatus.Text = volumes.Length == 0 ? "未找到可核对硬件序列号的 USB 存储设备。" : "请核对盘符和卷名，再选原盘。";
    });

    private ClassroomActionChange Change(string operation, ClassroomActionRules? rules = null, ClassroomUsbProof? usb = null,
        string? keyId = null, ClassroomActionOverrides? overrides = null)
    {
        var scope = _scope ?? throw new InvalidOperationException();
        return new(scope.TermId, scope.ScopeKind, scope.ScopeId, operation, rules, usb, keyId,
            IncludeClassroomModeSwitch: rules is not null && _catalog?.SupportsClassroomModeSwitch == true,
            ClassActionOverrides: overrides, IncludeManualStudyPolicy: _catalog?.SupportsManualStudyPolicy == true,
            IncludeManualRecordingPolicy: _catalog?.SupportsManualRecordingPolicy == true,
            IncludeManagedUninstallPolicy: _catalog?.SupportsManagedUninstallPolicy == true,
            IncludeStudyBanjianPolicy: _catalog?.SupportsStudyBanjianPolicy == true);
    }

    private static ClassroomActionRule? ReadRule(PolicyControls row)
    {
        return row.Mode.SelectedItem is not Choice choice || choice == LegacyMode ? null :
            new(choice.Id, choice.Id == "VERIFY" ? row.IsStudyBanjian ? "CLASS_PASSWORD" : ((Choice?)row.Factor.SelectedItem)?.Id : null);
    }

    private static ClassroomActionOverride? ReadOverride(PolicyControls row) => Equals(row.Source.SelectedItem, ThisClass) ?
        new(ReadRule(row)) : null;
    private ClassroomActionRules? ReadRules()
    {
        var uninstall = _catalog?.SupportsManagedUninstallPolicy == true ? ReadRule(_policyRows[5]) : null;
        var banjian = _catalog?.SupportsStudyBanjianPolicy == true ? ReadRule(_policyRows[6]) : null;
        // Defaults shown in the editor need not create rules for untouched actions.
        if (EditIndependentGradeRules && _scope?.SavedActions?.UninstallTools is null && uninstall?.Mode == "DENY") uninstall = null;
        if (banjian?.Mode == "ALLOW") banjian = _scope?.SavedActions?.OpenStudyBanjian is { Mode: "ALLOW" } saved ? saved : null;
        var rules = new ClassroomActionRules(ReadRule(_policyRows[0]), ReadRule(_policyRows[1]), ReadRule(_policyRows[2]),
            ReadRule(_policyRows[3]), ReadRule(_policyRows[4]), uninstall, banjian);
        return rules == new ClassroomActionRules(null, null) ? null : rules;
    }

    private ClassroomActionOverrides ReadOverrides()
    {
        var banjian = _catalog?.SupportsStudyBanjianPolicy == true ? ReadOverride(_policyRows[6]) : null;
        if (banjian?.Rule?.Mode == "ALLOW" && _scope?.SavedClassActionOverrides?.OpenStudyBanjian?.Rule?.Mode != "ALLOW")
            banjian = new ClassroomActionOverride(null);
        return new(ReadOverride(_policyRows[0]), ReadOverride(_policyRows[1]), ReadOverride(_policyRows[2]),
            ReadOverride(_policyRows[3]), ReadOverride(_policyRows[4]),
            _catalog?.SupportsManagedUninstallPolicy == true ? ReadOverride(_policyRows[5]) : null, banjian);
    }

    private async void PreviewRulesClicked(object? sender, RoutedEventArgs args) => await RunAsync(ct =>
    {
        var change = ClassInheritance ? Change("SET_POLICY", overrides: ReadOverrides()) : Change("SET_POLICY", ReadRules());
        return PreviewAsync(change, ct);
    });

    private async void PreviewInheritClicked(object? sender, RoutedEventArgs args) => await RunAsync(ct =>
        PreviewAsync(Change("SET_POLICY", overrides: ClassInheritance ? new(null, null, null) : null), ct));

    private async void PreviewRevokeClicked(object? sender, RoutedEventArgs args)
    {
        if (ActionPolicyUsbRegistry.SelectedItem is Choice key)
            await RunAsync(ct => PreviewAsync(Change("REVOKE_USB", keyId: key.Id), ct));
    }

    private async void PreviewEnrollmentClicked(object? sender, RoutedEventArgs args) => await BeginEnrollmentAsync(reissue: false);
    private async void PreviewReissueClicked(object? sender, RoutedEventArgs args) => await BeginEnrollmentAsync(reissue: true);

    private async Task BeginEnrollmentAsync(bool reissue)
    {
        if (ActionPolicyUsbVolumes.SelectedItem is not ClassroomUsbVolume volume || ActionPolicyUsbLabel.Text?.Trim() is not { Length: > 0 } label) return;
        await RunAsync(async ct =>
        {
            ClearPreview();
            var enrollment = await Task.Run(() => ClassroomUsbEnrollment.Prepare(volume, label, reissue), ct);
            try
            {
                ct.ThrowIfCancellationRequested();
                await PreviewAsync(Change("REGISTER_USB", usb: enrollment.Proof), ct, volume.ToString());
                if (_preview is not null && !_closed) { _enrollment = enrollment; enrollment = null; }
            }
            finally { enrollment?.Dispose(); }
        });
    }

    private async Task PreviewAsync(ClassroomActionChange change, CancellationToken ct, string? volume = null)
    {
        var preview = await _client.PreviewClassroomActionAsync(_school.Id, change, ct);
        if (_closed || !MatchesSelection(change)) return;
        if (_showingHistory != (preview.HistoricalTerm is not null))
            throw new ConsoleApiException(409, "原学期状态已改变，请刷新并在对应范围重新核对。", "ACTION_POLICY_TERM_CHANGED");
        var revokedKey = change.Operation == "REVOKE_USB" ? preview.UsbKeys.SingleOrDefault(key => key.KeyId == change.KeyId) : null;
        if (change.Operation == "REVOKE_USB" && revokedKey is null)
            throw new ConsoleApiException(409, "服务器未确认本次预览的原登记，请刷新并重新核对。", "ACTION_POLICY_USB_CHANGED");
        _change = change;
        _preview = preview;
        ActionPolicyConfirmed.IsChecked = false;
        var verb = change.Operation switch
        {
            "REGISTER_USB" => $"{(change.UsbKey?.Replaces is null ? "登记" : "重新登记")} {change.UsbKey?.Label} · {volume}",
            "REVOKE_USB" => $"撤销 {revokedKey!.Label}",
            _ when change.RestoresInheritedPolicy => change.ScopeKind == "GRADE" ? "撤下年级默认" : "恢复继承",
            _ => "发布操作权限"
        };
        int changed = preview.Rooms.Count(ActionsChanged);
        int screens = preview.Screens.Count(screen => preview.Rooms.Any(room => room.Id == screen.ClassId && ActionsChanged(room)));
        var note = change.Operation == "REVOKE_USB" ? "离线大屏同步后才会撤销。" :
            change.UsbKey?.Replaces is not null ? "确认时只替换这支盘上已撤销的本校钥匙。" : "离线大屏沿用上次已应用策略。";
        if (preview.CanApply && preview.Issues.Length > 0) note += " 受影响班级在补齐验证方式前，列出的现场操作将无法通过验证。";
        ActionPolicyReviewSummary.Text = preview.HistoricalTerm is { } history
            ? $"{verb} · {HistoricalTermText(history)} · {ScopeText(preview.ScopeKind, preview.ScopeName, preview.ScopeId, preview.HistoricalScopeState)}\n钥匙编号 {change.KeyId}\n原范围有 {changed} 个班的规则变化，涉及 {screens} 个大屏绑定。原学期与班级状态保持。离线大屏须等有效绑定同步；此处记录学校撤销。"
            : $"{verb} · {preview.ScopeName}\n{changed} 个班、{screens} 台大屏的有效策略将变化。{note}";
        if (change.Operation == "SET_POLICY" && !change.RestoresInheritedPolicy && preview.Rooms is [var onlyRoom] &&
            SingleActionChange(onlyRoom) is { } changeLine)
            ActionPolicyReviewSummary.Text = $"{changeLine}\n{ActionPolicyReviewSummary.Text}";
        var review = new List<string>();
        foreach (var room in preview.Rooms)
        {
            var problems = preview.Issues.Where(issue => issue.ClassId == room.Id).Select(issue =>
                $"{ActionName(issue.Action)}缺少验证条件（本班口令{(issue.PasswordConfigured ? "已设置" : "未设置")}，适用 U 盘 {issue.UsbCount} 支）");
            var targets = preview.Screens.Where(screen => screen.ClassId == room.Id).Select(screen =>
            {
                string device = screen.DeviceName ?? (_showingHistory ? "当前设备待核对" : "未配对");
                string schema = screen.ObservationCurrent && screen.Observed is { Error: null } receipt ? $" · 回执 v{receipt.SchemaVersion}" : "";
                return $"{screen.BindingName}（{device}{schema}）";
            });
            string screenText = string.Join("、", targets);
            var before = _showingHistory ? "原策略" : "当前";
            var after = change.Operation == "REVOKE_USB" ? "撤销后" : "发布后";
            string changeText = !ActionsChanged(room) && room.Before.ActionOrigins == room.After.ActionOrigins ?
                $"保持 {PolicyText(room.Before)}" :
                $"{before} {PolicyText(room.Before)}\n{after} {PolicyText(room.After)}";
            var screenLabel = _showingHistory ? "可核对原大屏" : "大屏";
            string compatibility = room.Before.PolicyId != room.After.PolicyId ? UpgradePreview(room.After) : "";
            review.Add($"{room.Name} · {room.Code}\n{screenLabel} {(screenText.Length == 0 ? "暂无" : screenText)}{compatibility}\n{changeText}" +
                (problems.Any() ? "\n" + string.Join("；", problems) : ""));
        }
        if (_showingHistory && review.Count == 0) review.Add("原范围目前无可核对的班级或大屏。仍可撤销此钥匙的原登记。");
        ActionPolicyReviewRows.ItemsSource = review;
        ActionPolicyApply.Content = _showingHistory ? "确认撤销原登记" : change.Operation == "REVOKE_USB" ? "确认撤销" : "确认发布";
        ActionPolicyStatus.Text = preview.CanApply ? change.Operation == "REVOKE_USB" ? "请核对原登记和影响，再确认撤销。" : "核对后再确认发布。" :
            "请先为列出的班级补齐验证条件，再重新预览。";
        _verifyStep = true;
        UpdateActions();
        ActionPolicyReviewRows.Focus();
    }

    private void ReviewBackClicked(object? sender, RoutedEventArgs args)
    {
        string? operation = _change?.Operation;
        ClearPreview();
        _verifyStep = false;
        UpdateActions();
        if (_showingHistory) ActionPolicyHistoryList.Focus();
        else (operation is "REGISTER_USB" ? ActionPolicyEnroll : operation is "REVOKE_USB" ? ActionPolicyRevoke : ActionPolicySavePreview).Focus();
    }

    private void ClearPreview()
    {
        _enrollment?.Dispose();
        _enrollment = null;
        _preview = null;
        _change = null;
    }

    private async void ApplyClicked(object? sender, RoutedEventArgs args)
    {
        if (ReceiptStorageWarning.IsVisible) return;
        if (_busy || _pending.Write is not null || _change is not { } change || _preview is not { CanApply: true } preview || ActionPolicyConfirmed.IsChecked != true) return;
        var pending = new PendingWrite(Guid.NewGuid(), change, preview.Version, preview.ScopeName,
            preview.HistoricalTerm?.Name ?? _catalog?.Term?.Name);
        await RunAsync(async ct =>
        {
            _posting = true;
            UpdateActions();
            try
            {
                var owner = await _client.IdentifyDeviceOperationOwnerAsync(ct);
                ct.ThrowIfCancellationRequested();
                if (_owner is not null && _owner != owner)
                {
                    ActionPolicyStatus.Text = "登录账号已变化，请重新进入课堂策略。";
                    return;
                }
                _owner = owner;
                if (!TryPersistPending(pending))
                {
                    ActionPolicyStatus.Text = "无法保存请求编号，未提交。请检查是否有待核对的申请或本机目录不可写。";
                    return;
                }
                // Keep the preview intact until the request ID is durable.
                using var enrollment = _enrollment;
                _enrollment = null;
                try
                {
                    if (enrollment is not null) await Task.Run(enrollment.WriteAndVerify, ct);
                    ct.ThrowIfCancellationRequested();
                }
                catch
                {
                    ForgetPersisted(pending.RequestId);
                    ClearPreview();
                    throw;
                }
                _pending.Write = pending;
            }
            finally { _posting = false; }
            if (change.Operation == "REVOKE_USB")
            {
                _verifyStep = true;
                ActionCredentialProgress.Open(pending.RequestId);
            }
            _missingReceipt = false;
            ClearPreview();
            UpdateActions();
            await SubmitAsync(pending, ct);
        });
    }

    private async Task SubmitAsync(PendingWrite pending, CancellationToken ct)
    {
        ClassroomActionReceipt? receipt;
        _posting = true;
        try { receipt = await _client.ApplyClassroomActionAsync(_school.Id, pending.Change, pending.Version, pending.RequestId, ct); }
        catch (ConsoleApiException error) when (!_closed && error.StatusCode is 401 or 403 || !_closed && error.Code is
            "ACTION_POLICY_STALE" or "ACTION_POLICY_TERM_CHANGED" or "ACTION_POLICY_SCOPE_NOT_FOUND" or "ACTION_POLICY_NO_CHANGE" or
            "ACTION_POLICY_CLIENT_UPGRADE_REQUIRED" or "IDEMPOTENCY_CONFLICT" or
            "ACTION_POLICY_USB_REGISTERED" or "ACTION_POLICY_USB_CHANGED" or "ACTION_POLICY_USB_LIMIT" or "ACTION_POLICY_USB_REISSUE_UNAVAILABLE" or "INVALID_REQUEST")
        {
            _pending.Write = null;
            _missingReceipt = false;
            if (error.StatusCode is not (401 or 403)) ForgetPersisted(pending.RequestId);
            throw;
        }
        catch (ConsoleApiException) when (!_closed) { receipt = null; }
        finally { _posting = false; UpdateActions(); }
        if (_closed) return;
        if (receipt is not null) await ShowReceiptAsync(receipt, ct);
        else await ReadBackAsync(pending, ct);
    }

    private async void ReadReceiptClicked(object? sender, RoutedEventArgs args)
    {
        if (_pending.Write is { } pending) await RunAsync(ct => ReadBackAsync(pending, ct));
    }

    private async void RetryClicked(object? sender, RoutedEventArgs args)
    {
        if (_missingReceipt && _pending.Write is { Restored: false } pending && MatchesSelection(pending.Change))
            await RunAsync(ct => SubmitAsync(pending, ct));
    }

    private void ForgetPendingClicked(object? sender, RoutedEventArgs args)
    {
        if (_posting || _pending.Write is not { } pending) return;
        ForgetPersisted(pending.RequestId);
        _pending.Write = null;
        _pending.CredentialRequest = null;
        _missingReceipt = false;
        _verifyStep = false;
        ActionPolicyStatus.Text = "已清除本机保存的原请求核对记录。";
        UpdateActions();
    }

    private async Task ReadBackAsync(PendingWrite pending, CancellationToken ct)
    {
        _missingReceipt = false;
        ShowPending(pending);
        UpdateActions();
        try { await ShowReceiptAsync(await _client.ReadClassroomActionReceiptAsync(_school.Id, pending.Change, pending.RequestId, ct), ct); }
        catch (ConsoleApiException error) when (!_closed && error.Code == "ACTION_POLICY_RECEIPT_NOT_FOUND")
        {
            _missingReceipt = true;
            ActionPolicyStatus.Text = $"未查到本人的原回执 {pending.RequestId:D}。可在原范围显式重试同一编号。";
        }
    }

    private async Task ShowReceiptAsync(ClassroomActionReceipt receipt, CancellationToken ct)
    {
        if (_closed) return;
        ForgetPersisted(receipt.RequestId);
        _pending.Write = null;
        _missingReceipt = false;
        var target = new ClassroomActionTarget(receipt.TermId, receipt.ScopeKind, receipt.ScopeId);
        if (receipt.Operation == "REVOKE_USB")
        {
            _pending.CredentialRequest = receipt.RequestId;
            _verifyStep = true;
            ActionCredentialProgress.Open(receipt.RequestId);
            LookupCredentialProgress(receipt.RequestId);
        }
        var message = $"本人已发布 · 版本 {receipt.Revision} · {receipt.ChangedClasses} 个班的有效策略变化。回执 {receipt.RequestId:D}。";
        if (!_showingHistory && receipt.Operation == "SET_POLICY" && SelectedTarget is null && _catalog?.Term?.Id == target.TermId)
        {
            _updatingChoices = true;
            ActionPolicyKind.SelectedIndex = target.ScopeKind == "GRADE" ? 0 : 1;
            _updatingChoices = false;
            UpdateTargets(target.ScopeId);
        }
        if (_showingHistory)
        {
            if (receipt.Operation == "REVOKE_USB") message = $"已撤销原登记 · 版本 {receipt.Revision}。离线大屏仍需同步。";
            try { await ReadHistoryAsync(ct); }
            catch (ConsoleApiException error) when (error.StatusCode is not (401 or 403)) { message += " 历史列表暂不可刷新。"; }
        }
        else if (SelectedTarget == target)
        {
            try { await ReadScopeAsync(target, ct); }
            catch (ConsoleApiException error) when (ScopeChanged(error))
            {
                await ReloadChangedScopeAsync($"{message} {error.Message}", ct);
                return;
            }
            catch (ConsoleApiException error) when (error.StatusCode is not (401 or 403)) { message += " 当前范围暂不可读。"; }
        }
        if (!_closed) ActionPolicyStatus.Text = message;
    }

    private static bool ScopeChanged(ConsoleApiException error) => error.StatusCode is 404 or 409 &&
        error.Code is "ACTION_POLICY_TERM_CHANGED" or "ACTION_POLICY_SCOPE_NOT_FOUND";

    private async Task ReloadChangedScopeAsync(string message, CancellationToken ct)
    {
        if (_closed) return;
        _catalog = null;
        _verifyStep = false;
        UpdateTargets(null);
        ActionPolicyContext.Text = _school.Name;
        ActionPolicyStatus.Text = message;
        try
        {
            await LoadCatalogAsync(ct);
            if (!_closed) ActionPolicyStatus.Text = _catalog?.Term is null ? message + " 暂无启用学期。" : message;
        }
        catch (OperationCanceledException) when (_closed) { }
        catch (ConsoleApiException error)
        {
            if (_closed) return;
            if (error.StatusCode is 401 or 403) LoseAccess(error);
            else ActionPolicyStatus.Text = message + " 范围目录暂不可用，请稍后刷新。";
        }
    }

    private void LoseAccess(ConsoleApiException error)
    {
        _pending.Write = null;
        End();
        AccessLost?.Invoke(error);
    }

    private void ShowPending(PendingWrite pending)
    {
        _verifyStep = true;
        ActionPolicyStatus.Text = pending.Restored
            ? $"已恢复原请求待核对 · {pending.RequestId:D}。仅可只读查本人回执。"
            : $"原请求待核对 · {pending.RequestId:D}。可只读查本人回执。";
    }

    private async Task RunAsync(Func<CancellationToken, Task> work)
    {
        if (_closed || _busy) return;
        _busy = true;
        UpdateActions();
        try { await work(_lifetime.Token); }
        catch (OperationCanceledException) when (_closed) { }
        catch (ConsoleApiException error)
        {
            if (_closed) return;
            if (error.StatusCode is 401 or 403) LoseAccess(error);
            else if (_pending.Write is null && !_showingHistory && ScopeChanged(error))
                await ReloadChangedScopeAsync(error.Message, _lifetime.Token);
            else ActionPolicyStatus.Text = _pending.Write is { } pending ? $"{error.Message} 原请求 {pending.RequestId:D} 待核对。" : error.Message;
        }
        catch (Exception error) when (!_closed && error is IOException or UnauthorizedAccessException)
        { ActionPolicyStatus.Text = error is IOException && error.Message.StartsWith("原", StringComparison.Ordinal) ? error.Message : "没有完成 U 盘文件核对或写入，请检查原盘后重新预览。"; }
        finally { _busy = false; UpdateActions(); }
    }

    private void UpdateActions()
    {
        if (_closed || ActionPolicyTabs is null) return;
        bool previewing = _preview is not null;
        bool canRead = !_busy && !previewing;
        bool draft = HasRuleDraft;
        bool pending = _pending.Write is not null;
        bool canEdit = canRead && !_showingHistory && _scope is not null && _pending.Write is null;
        ActionPolicyKind.IsEnabled = ActionPolicyTarget.IsEnabled = canRead && !_showingHistory && (!draft || pending) &&
            (!pending || _missingReceipt) && _catalog?.Term is not null;
        ActionPolicyLoad.IsEnabled = ActionPolicyKind.IsEnabled && SelectedTarget is not null;
        ActionPolicyOpenHistory.IsEnabled = canRead && !_showingHistory && (!pending || _missingReceipt);
        ActionPolicyRefresh.IsEnabled = canRead && (_showingHistory || !draft && !pending);
        ActionPolicyRefresh.IsVisible = _showingHistory || !draft && !pending && !previewing;
        ActionPolicyTabs.IsVisible = _scope is not null && !_showingHistory;
        ActionPolicyHistoryPane.IsVisible = _showingHistory;
        ActionPolicyDiscardRule.IsVisible = draft && !pending && !previewing && !_showingHistory;
        ActionPolicyDiscardRule.IsEnabled = canRead;
        ActionPolicyHistoryBack.IsEnabled = canRead;
        ActionPolicyHistoryRevoke.IsEnabled = canRead && !draft && !pending && SelectedHistoricalKey is not null;
        ActionPolicyReviewPane.IsVisible = previewing;
        ActionPolicyScreenEvidence.IsVisible = !previewing && !pending && _scope is not null && !_showingHistory;
        ActionPolicyEvidencePane.IsVisible = !previewing;
        EvidenceHeading.Text = pending ? "原申请待核对" : "逐屏核对";
        EvidenceEmpty.IsVisible = !ActionPolicyScreenEvidence.IsVisible;
        EvidenceEmpty.Text = pending ? "按原编号查询学校保存结果。" :
            _showingHistory ? "设备回执在当前策略范围内核对。" : "读取范围后，可在这里查看逐屏策略回执。";
        ActionPolicyReviewBack.IsVisible = previewing;
        ActionPolicyReviewBack.IsEnabled = !_busy;
        ActionPolicyConfirmed.IsVisible = ActionPolicyApply.IsVisible = _preview?.CanApply == true;
        ActionPolicyApply.IsEnabled = !ReceiptStorageWarning.IsVisible && !_busy && _pending.Write is null && ActionPolicyConfirmed.IsChecked == true;
        foreach (var row in _policyRows)
        {
            bool available = row.Source.Name switch
            {
                nameof(ActionPolicyManualStudySource) => _catalog?.SupportsManualStudyPolicy == true,
                nameof(ActionPolicyManualRecordingSource) => _catalog?.SupportsManualRecordingPolicy == true,
                nameof(ActionPolicyUninstallSource) => _catalog?.SupportsManagedUninstallPolicy == true,
                nameof(ActionPolicyStudyBanjianSource) => _catalog?.SupportsStudyBanjianPolicy == true,
                _ => true
            };
            row.Source.IsVisible = available && ClassInheritance;
            row.Source.IsEnabled = canEdit;
            bool follows = ClassInheritance && !Equals(row.Source.SelectedItem, ThisClass);
            bool verifies = row.Mode.SelectedItem is Choice { Id: "VERIFY" };
            row.Mode.IsVisible = available && !follows;
            row.Mode.IsEnabled = available && canEdit && !follows &&
                (row.Source != ActionPolicyClassroomSource || _catalog?.SupportsClassroomModeSwitch == true);
            row.ModeRead.IsVisible = available && follows;
            row.ModeRead.Text = (row.Mode.SelectedItem as Choice)?.Label;
            row.Factor.IsVisible = available && !row.IsStudyBanjian && !follows && verifies;
            row.Factor.IsEnabled = row.Factor.IsVisible && row.Mode.IsEnabled;
            row.FactorRead.IsVisible = available && verifies && (row.IsStudyBanjian || follows);
            row.FactorRead.Text = !verifies ? null : row.IsStudyBanjian ? "本班现行口令" : (row.Factor.SelectedItem as Choice)?.Label;
        }
        ActionPolicyStudyBanjianLabel.IsVisible = ActionPolicyStudyBanjianNote.IsVisible = _catalog?.SupportsStudyBanjianPolicy == true;
        ActionPolicyManualStudyLabel.IsVisible = _catalog?.SupportsManualStudyPolicy == true;
        ActionPolicyManualRecordingLabel.IsVisible = _catalog?.SupportsManualRecordingPolicy == true;
        ActionPolicyUninstallLabel.IsVisible = ActionPolicyUninstallNote.IsVisible = _catalog?.SupportsManagedUninstallPolicy == true;
        ActionPolicyDraft.IsVisible = draft && !pending;
        ActionPolicySavePreview.IsVisible = ActionPolicyInherit.IsVisible = !previewing && !pending &&
            ActionPolicyTabs.IsVisible && ActionPolicyTabs.SelectedIndex == 0 && (!_narrow || !_verifyStep);
        ActionPolicySavePreview.IsEnabled = canEdit;
        ActionPolicyInherit.IsEnabled = canEdit && (_scope?.SavedActions is not null || _scope?.SavedClassActionOverrides is not null);
        ActionPolicyScanUsb.IsEnabled = canEdit;
        ActionPolicyEnroll.IsEnabled = ActionPolicyReissue.IsEnabled = canEdit && !draft && ActionPolicyUsbVolumes.SelectedItem is ClassroomUsbVolume &&
            !string.IsNullOrWhiteSpace(ActionPolicyUsbLabel.Text);
        ActionPolicyRevoke.IsEnabled = canEdit && !draft && ActionPolicyUsbRegistry.SelectedItem is Choice;
        ActionPolicyReadReceipt.IsVisible = _pending.Write is not null;
        ActionPolicyReadReceipt.IsEnabled = !_busy;
        ActionPolicyRefreshReceipt.IsVisible = _scope is not null && !_showingHistory;
        ActionPolicyRefreshReceipt.IsEnabled = !_busy && !_posting && _scope is not null && !_showingHistory;
        ActionPolicyForgetPending.IsVisible = _pending.Write is not null;
        ActionPolicyForgetPending.IsEnabled = !_busy && !_posting;
        var waiting = _pending.Write;
        ActionPolicyRetry.IsVisible = _missingReceipt && waiting is { Restored: false } && MatchesSelection(waiting.Change);
        ActionPolicyRetry.IsEnabled = !_busy;
        ActionPolicyClose.IsEnabled = !_posting;
        UpdateWorkspaceLayout(draft);
    }

    private void UpdateWorkspaceLayout(bool draft)
    {
        var waiting = _pending.Write;
        var target = waiting?.Change.Target ?? (_showingHistory ? _change?.Target : SelectedTarget);
        string? label = waiting?.ScopeLabel ?? (_showingHistory ? _preview?.ScopeName : _scope?.ScopeName);
        ScopePicker.IsVisible = !_showingHistory && (waiting is null || _missingReceipt) &&
            (!draft && (!_narrow || !_verifyStep || _scope is null) || _missingReceipt);
        WorkingScope.IsVisible = target is not null && (!ScopePicker.IsVisible || waiting is not null);
        bool compactRuleSummary = _narrow && WorkingScope.IsVisible && waiting is null && _scope is not null && !_showingHistory;
        RuleSummary.IsVisible = !compactRuleSummary;
        if (target is not null)
        {
            string kind = target.ScopeKind == "GRADE" ? "年级默认" : "班级策略";
            WorkingScope.Text = waiting is not null ?
                $"原范围 · {waiting.TermLabel ?? target.TermId} · {kind} {label ?? target.ScopeId}" :
                $"{kind} · {label ?? target.ScopeId}";
            if (compactRuleSummary)
                WorkingScope.Text += $" · {ActionPolicySource.Text}{(draft ? " · 草稿未发布" : "")}";
        }
        StepBar.IsVisible = _narrow && (_verifyStep || _scope is not null || _showingHistory || waiting is not null || _preview is not null);
        ActionPolicyCredentialJump.IsVisible = _narrow && !_verifyStep && _preview is null;
        EditStepButton.Classes.Set("selected", !_verifyStep);
        VerifyStepButton.Classes.Set("selected", _verifyStep);
        EditStepButton.IsEnabled = !_busy && (waiting is null || _missingReceipt);
        VerifyStepButton.IsEnabled = !_showingHistory || _preview is not null || waiting is not null;
        Grid.SetColumn(VerifyPane, _narrow ? 0 : 1);
        Grid.SetColumnSpan(EditorPane, _narrow ? 2 : 1);
        Grid.SetColumnSpan(VerifyPane, _narrow ? 2 : 1);
        EditorPane.IsVisible = !_narrow || !_verifyStep;
        VerifyPane.IsVisible = !_narrow || _verifyStep;
    }

    private static bool ActionsChanged(ClassroomActionRoom room) => room.Before.PolicyId != room.After.PolicyId ||
        room.Before.Actions?.UninstallTools != room.After.Actions?.UninstallTools ||
        room.Before.Actions?.UninstallTools?.Factor is not null && room.Before.UsbCount != room.After.UsbCount;

    private static string? SingleActionChange(ClassroomActionRoom room)
    {
        var before = room.Before;
        var after = room.After;
        var actions = new (string Name, ClassroomActionRule? Before, string? BeforeSource, ClassroomActionRule? After, string? AfterSource)[]
        {
            ("停止本场学校监测", before.Actions?.StopScheduledMonitoring, before.ActionOrigins?.StopScheduledMonitoring,
                after.Actions?.StopScheduledMonitoring, after.ActionOrigins?.StopScheduledMonitoring),
            ("退出后台", before.Actions?.ExitBackground, before.ActionOrigins?.ExitBackground,
                after.Actions?.ExitBackground, after.ActionOrigins?.ExitBackground),
            ("切换课堂模式", before.Actions?.SwitchClassroomMode, before.ActionOrigins?.SwitchClassroomMode,
                after.Actions?.SwitchClassroomMode, after.ActionOrigins?.SwitchClassroomMode),
            ("发起手动自习", before.Actions?.StartManualStudy, before.ActionOrigins?.StartManualStudy,
                after.Actions?.StartManualStudy, after.ActionOrigins?.StartManualStudy),
            ("自习内打开班笺", before.Actions?.OpenStudyBanjian, before.ActionOrigins?.OpenStudyBanjian ?? "LEGACY",
                after.Actions?.OpenStudyBanjian, after.ActionOrigins?.OpenStudyBanjian ?? "LEGACY"),
            ("开始手动录课", before.Actions?.StartManualRecording, before.ActionOrigins?.StartManualRecording,
                after.Actions?.StartManualRecording, after.ActionOrigins?.StartManualRecording),
            ("卸载 NPEduTools", before.Actions?.UninstallTools, before.ActionOrigins?.UninstallTools,
                after.Actions?.UninstallTools, after.ActionOrigins?.UninstallTools)
        };
        if (actions.Where(action => action.Before != action.After || action.BeforeSource != action.AfterSource).ToArray() is not [var changed])
            return null;
        return $"{changed.Name} · {Shown(changed.Before)}{OriginText(changed.BeforeSource)} → {Shown(changed.After)}{OriginText(changed.AfterSource)}";
        string Shown(ClassroomActionRule? rule) => changed.Name switch
        {
            "卸载 NPEduTools" => UninstallRuleText(rule),
            "自习内打开班笺" => StudyBanjianRuleText(rule),
            _ => RuleText(rule)
        };
    }

    private void UpdateManagedBgMigration(ClassroomActionScope scope)
    {
        _freshScreens = scope.Screens.Count(screen => ReceiptFresh(scope, screen));
        var paired = scope.Screens.Where(screen => screen.DeviceId is not null).ToArray();
        var rooms = scope.Rooms.ToDictionary(room => room.Id);
        bool allExpired = paired.Length > 0 && paired.All(screen => screen.ObservationCurrent &&
            screen.ObservedAt <= scope.ServerTime && !ReceiptFresh(scope, screen));
        int ready = paired.Count(screen => ReceiptFresh(scope, screen) &&
            screen.Observed is { Error: null, ManagedBackground: { Startup: "REGISTERED", PolicyPending: false } } receipt &&
            rooms.TryGetValue(screen.ClassId, out var room) && ReceiptMatches(room.Before, receipt));
        int review = scope.Rooms.Count(room => room.Before.Actions?.ExitBackground?.Mode == "ALLOW");
        int missing = scope.Rooms.Count(ExitFactorsMissing);
        ManagedBgBanner.IsVisible = scope.Rooms.Length > 0 && _catalog?.SupportsManagedBackgroundPolicy == true;
        ManagedBgSummary.Text = !allExpired
            ? $"登录自启与退出 · {ready} 台设备已回报就绪，{paired.Length - ready} 台待核对"
            : $"登录自启与退出 · 历史回执已超过 90 秒，{paired.Length} 台设备待同步确认";
        var notices = new List<string>();
        if (review > 0) notices.Add($"{review} 个班仍设为允许直接退出，请调整为验证或禁止");
        if (missing > 0) notices.Add($"{missing} 个班缺少所需验证方式");
        if (notices.Count == 0) notices.Add("无发布规则时使用已配置的本班口令");
        ManagedBgWarning.Text = string.Join("。", notices) + "。";
        ManagedBgWarning.IsVisible = true;
    }

    private static bool ExitFactorsMissing(ClassroomActionRoom room) => room.Before.Actions?.ExitBackground switch
    {
        null => !room.PasswordConfigured,
        { Mode: "VERIFY", Factor: "CLASS_PASSWORD" } => !room.PasswordConfigured,
        { Mode: "VERIFY", Factor: "USB" } => room.Before.UsbCount == 0,
        { Mode: "VERIFY", Factor: "ANY" } => !room.PasswordConfigured && room.Before.UsbCount == 0,
        { Mode: "VERIFY", Factor: "ALL" } => !room.PasswordConfigured || room.Before.UsbCount == 0,
        _ => false
    };

    private void FocusExitBackgroundRow(object? sender, RoutedEventArgs e)
    {
        if (_scope is null) return;
        var control = ActionPolicyExitSource.IsVisible ? ActionPolicyExitSource : ActionPolicyExitMode;
        control.BringIntoView();
        control.Focus();
    }

    private static bool ReceiptMatches(ClassroomEffectiveAction policy, ClassroomActionDeviceReceipt receipt) =>
        receipt.SchemaVersion >= MinimumReceiptSchema(policy) &&
        receipt.PolicyId == policy.PolicyId && receipt.Revision >= policy.RequiredRevision;

    private IEnumerable<string> Evidence(ClassroomActionScope scope, bool managedBackgroundSupported)
    {
        foreach (var screen in scope.Screens)
        {
            bool fresh = ReceiptFresh(scope, screen);
            var room = scope.Rooms.Single(row => row.Id == screen.ClassId);
            int minimumSchema = MinimumReceiptSchema(room.Before);
            bool stale = screen.ObservationCurrent && !fresh && screen.ObservedAt <= scope.ServerTime;
            var current = screen.ObservationCurrent && fresh ? screen.Observed : null;
            string state = screen.DeviceId is null ? "未配对" :
                stale ? StaleReceiptText :
                current?.Error is { } error ? PolicyReceiptError(error) :
                current is not null && current.SchemaVersion < minimumSchema ? UpgradeReceipt(room.Before, current.SchemaVersion) :
                current is not null && ReceiptMatches(room.Before, current) ?
                    "设备已应用策略" : "等待同步或支持此策略的回执";
            string observed = screen.ObservedAt is { } receiptAt
                ? $" · 观测 {receiptAt.ToLocalTime().ToString("yyyy-MM-dd HH:mm:ss", CultureInfo.InvariantCulture)}" : "";
            string historical = screen.LastApplied is { } last && screen.LastAppliedAt is { } at ?
                $" · 上次回报版本 {last.Revision}（{at.ToLocalTime():MM-dd HH:mm:ss}）" : "";
            string managed = !managedBackgroundSupported || screen.DeviceId is null ? "" :
                stale ? " · 历史受管回执，待同步确认" : (current?.ManagedBackground) switch
            {
                not null when current.Error is not null || !ReceiptMatches(room.Before, current) => " · 受管状态待核对",
                { PolicyPending: true } => " · 退出策略待确认",
                { Startup: "REGISTERED" } => " · 登录启动任务已登记",
                not null => " · 登录启动未确认",
                null when current is not null => " · 当前版本未报告受管启动，请核对升级",
                _ => " · 暂无当前受管回执"
            };
            yield return $"{room.Name} · {screen.BindingName} · {state}{managed}\n{(screen.DeviceName ?? "暂无原生设备")}{historical}{observed} · 大屏编号 {screen.BindingId}";
        }
    }

    private static string PolicyReceiptError(string error) => error == "CLASSROOM_POLICY_STORE_UNAVAILABLE" ?
        "设备策略存储异常 · 请检查大屏本地存储" : $"设备待核对（{error}）";

    private static int MinimumReceiptSchema(ClassroomEffectiveAction policy) => policy.MinimumReceiptSchema ?? (policy.Actions switch
    {
        { OpenStudyBanjian: not null } => 7,
        { StartManualRecording: not null } => 5,
        { StartManualStudy: not null } => 4,
        { SwitchClassroomMode: not null } => 2,
        _ => 1
    });

    private static string MissingActions(ClassroomEffectiveAction policy, int schema)
    {
        if (policy.Actions is not { } actions) return "";
        return string.Join("、", new[]
        {
            schema < 2 && actions.SwitchClassroomMode is not null ? "课堂模式" : null,
            schema < 4 && actions.StartManualStudy is not null ? "手动自习" : null,
            schema < 5 && actions.StartManualRecording is not null ? "手动录课" : null,
            schema < 7 && MinimumReceiptSchema(policy) >= 7 ? "自习班笺" : null
        }.Where(action => action is not null));
    }

    private static string UpgradePreview(ClassroomEffectiveAction policy)
    {
        var versions = Enumerable.Range(1, MinimumReceiptSchema(policy) - 1).Where(schema => schema != 6)
            .Select(schema => (Schema: schema, Missing: MissingActions(policy, schema),
                Held: schema < 3 && HasLegacyHold(policy) ? HeldActions(policy) : ""))
            .Where(version => version.Missing.Length > 0 || version.Held.Length > 0)
            .GroupBy(version => (version.Missing, version.Held));
        return string.Concat(versions.Select(group =>
        {
            int first = group.First().Schema;
            int last = group.Last().Schema;
            string range = first == last ? $"v{first}" : $"v{first}–v{last}";
            string missing = group.Key.Missing.Length > 0 ? $"需升级才能应用{group.Key.Missing}规则。" : "";
            string held = group.Key.Held.Length > 0 ? $"同步后，{group.Key.Held}暂按禁止处理。" : "";
            return $"\n{range} 大屏{missing}{held}";
        }));
    }

    private static string UpgradeReceipt(ClassroomEffectiveAction policy, int observedSchema)
    {
        string missing = MissingActions(policy, observedSchema);
        string text = $"旧版大屏回执 v{observedSchema} · 此屏需升级";
        if (missing.Length > 0) text += $"才能应用{missing}规则";
        if (observedSchema < 3 && HasLegacyHold(policy)) text += $"。旧版同步本策略后，{HeldActions(policy)}暂按禁止处理";
        return text;
    }

    private static bool HasLegacyHold(ClassroomEffectiveAction policy) => policy.Actions is { } actions &&
        (actions.StopScheduledMonitoring is null || actions.ExitBackground is null) && policy.ActionOrigins is { } origins &&
        (origins.StopScheduledMonitoring != "LEGACY" || origins.ExitBackground != "LEGACY" || origins.SwitchClassroomMode != "LEGACY");

    private static string HeldActions(ClassroomEffectiveAction policy) => policy.Actions is { } actions ?
        string.Join("、", new[]
        {
            actions.StopScheduledMonitoring is null ? "停止本场学校监测" : null,
            actions.ExitBackground is null ? "退出后台" : null
        }.Where(action => action is not null)) : "";

    private static string PolicyText(ClassroomEffectiveAction policy)
    {
        if (policy.Actions is not { } actions) return "沿用原教室端规则";
        var origins = policy.ActionOrigins;
        string manual = origins?.StartManualStudy is { } startOrigin ?
            $"\n手动自习 {RuleText(actions.StartManualStudy)}{OriginText(startOrigin)}" : "";
        string recording = origins?.StartManualRecording is { } recordingOrigin ?
            $"\n手动录课 {RuleText(actions.StartManualRecording)}{OriginText(recordingOrigin)}" : "";
        string banjian = origins?.OpenStudyBanjian is { } banjianOrigin ?
            $"\n自习班笺 {StudyBanjianRuleText(actions.OpenStudyBanjian)}{OriginText(banjianOrigin)}" : "";
        string uninstall = origins?.UninstallTools is { } uninstallOrigin ?
            $"\n卸载 {UninstallRuleText(actions.UninstallTools)}{OriginText(uninstallOrigin)}（办理时联网核对）" : "";
        return $"{(policy.Source == "CLASS" ? "班级策略" : "年级默认")} · 停止 {RuleText(actions.StopScheduledMonitoring)}{OriginText(origins?.StopScheduledMonitoring)} · " +
            $"退出 {RuleText(actions.ExitBackground)}{OriginText(origins?.ExitBackground)}\n课堂模式 {RuleText(actions.SwitchClassroomMode)}{OriginText(origins?.SwitchClassroomMode)}{manual}{banjian}{recording}{uninstall}\n本班适用 U 盘 {policy.UsbCount} 支";
    }

    private static string OriginText(string? origin) => origin switch
    {
        "CLASS" => "（本班自定）",
        "GRADE" => "（年级默认）",
        _ => ""
    };

    private static string RuleText(ClassroomActionRule? rule) => rule is null ? LegacyMode.Label : rule.Mode == "VERIFY" ? Factors.Single(item => item.Id == rule.Factor).Label :
        Modes.Single(item => item.Id == rule.Mode).Label;
    private static string StudyBanjianRuleText(ClassroomActionRule? rule) =>
        StudyBanjianModes.Single(choice => choice.Id == (rule?.Mode ?? "ALLOW")).Label;
    private static string UninstallRuleText(ClassroomActionRule? rule) => rule?.Mode == "VERIFY" ? RuleText(rule) : "禁止卸载";

    private static string ActionName(string action) => action switch
    {
        "exitBackground" => "退出后台",
        "switchClassroomMode" => "切换课堂模式",
        "startManualStudy" => "发起手动自习",
        "startManualRecording" => "开始手动录课",
        "uninstallTools" => "卸载 NPEduTools",
        "openStudyBanjian" => "自习内打开班笺",
        _ => "停止本场"
    };

    private static string HistoricalTermText(ClassroomActionHistoricalTerm term) => term.Status switch
    {
        "DRAFT" => $"{term.Name}（草稿）", "ACTIVE" => $"{term.Name}（启用中）", "ARCHIVED" => $"{term.Name}（已归档）",
        _ => $"原学期 {term.Id}（资料待核对）"
    };

    private static string ScopeText(string kind, string name, string id, string? state) =>
        $"{(kind == "GRADE" ? "年级" : "班级")} {name}{(state == "INACTIVE" ? "（已停用）" : state == "MISSING" ? $"（{id}）" : "")}";
    private void CredentialJumpClicked(object? sender, RoutedEventArgs args)
    {
        _verifyStep = true;
        UpdateActions();
        ActionCredentialProgress.Reveal();
    }

    private int _credentialLookup;
    private async void LookupCredentialProgress(Guid id)
    {
        if (_closed) return;
        int lookup = ++_credentialLookup;
        ActionCredentialProgress.SetBusy(true);
        try
        {
            var progress = await _client.ReadCredentialProgressAsync(_school.Id, id, _lifetime.Token);
            if (!_closed && lookup == _credentialLookup) ActionCredentialProgress.ShowProgress(progress);
        }
        catch (OperationCanceledException) when (_closed || _lifetime.IsCancellationRequested) { }
        catch (ConsoleApiException error)
        {
            if (_closed || lookup != _credentialLookup) return;
            if (error.StatusCode is 401 or 403)
            {
                AccessLost?.Invoke(error);
                return;
            }
            ActionCredentialProgress.ShowProblem(id, error.StatusCode is 404 or 426
                ? "查不到本校本人这笔申请，或服务端尚未提供逐屏核对。请核对原编号。"
                : "暂时无法读取原申请，请稍后用同一编号核对。");
        }
        finally
        {
            if (!_closed && lookup == _credentialLookup) ActionCredentialProgress.SetBusy(false);
        }
    }
}
