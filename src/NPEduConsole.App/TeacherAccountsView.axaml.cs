using System.Runtime.CompilerServices;
using Avalonia;
using Avalonia.Automation;
using Avalonia.Data.Converters;
using Avalonia.Layout;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Interactivity;
using Avalonia.Media;
using Avalonia.Threading;
using NPEduConsole.Core;

namespace NPEduConsole.App;

internal sealed record TeacherAccountDestination(string Kind, string TermId, string TargetId, string? SubjectId, string AccountId);

public sealed partial class TeacherAccountsView : UserControl
{
    internal static void ForgetPending(ConsoleClient client, string school)
    {
        if (!PendingBySession.TryGetValue(client, out var pending)) return;
        pending.Remove(school);
    }
    private sealed record StatusIntent(string AccountId, string Display, string Action, Guid RequestId);
    private static readonly ConditionalWeakTable<ConsoleClient, Dictionary<string, StatusIntent>> PendingBySession = new();
    private readonly ConsoleClient _client = null!;
    private readonly School _school = null!;
    private readonly CancellationTokenSource _lifetime = new();
    private readonly string? _entryAccountId;
    private TeacherAccountDirectory? _directory;
    private string? _selectedId;
    private string? _confirmation;
    private Vector _listOffset;
    private bool _busy, _writing, _closed, _showDetails, _binding;

    private Button? _filter;
    public static FuncValueConverter<ManagedTeacherAccount, string> RowSummary { get; } = new(account =>
    {
        if (account is null) return "";
        var labels = account.Assignments.Select(a => a.SubjectName).Distinct().ToList();
        if (account.Duties.Count > 0) labels.Add($"{account.Duties.Count} 项岗位");
        if (!account.Disabled && account.LastLoginAt is null) labels.Add("从未登录");
        return labels.Count > 0 ? string.Join(" · ", labels) :
            account.LastLoginAt is { } last ? $"最近登录 {last.ToLocalTime():yyyy-MM-dd}" : "从未登录";
    });

    public TeacherAccountsView() => InitializeComponent();

    internal TeacherAccountsView(ConsoleClient client, School school, string? targetId) : this()
    {
        _client = client;
        _school = school;
        _entryAccountId = _selectedId = targetId;
        _showDetails = targetId is not null;
        TeacherAccountsScope.Text = school.Name;
        AddHandler(KeyDownEvent, OnConfirmationKeyDown, RoutingStrategies.Tunnel);
        SizeChanged += (_, _) => LayoutPanes();
        Render();
    }

    internal Action<ConsoleApiException>? SessionExpired { get; set; }
    internal Action<ConsoleApiException>? AuthorizationLost { get; init; }
    internal Action? CloseRequested { get; set; }
    internal Func<TeacherAccountEditor, Task<bool>>? OpenEditor { get; init; }
    internal Func<TeacherAccountDestination, Task>? OpenDestination { get; init; }
    internal Func<Task>? OpenRoles { get; init; }
    internal Func<Task>? OpenReview { get; init; }
    internal Func<Task<bool>>? OpenBulkAllocation { get; init; }
    internal Uri? AllocationLegacyWebLink => SchoolAdminBrowser.Link(_directory?.AdminUrl, _school.Id, _directory?.ActiveTermId, "teachers");
    internal Func<string?, Task>? OpenSchoolAccount { get; init; }
    internal Func<Task<bool>>? OpenSchoolProfile { get; init; }

    internal async Task StartAsync()
    {
        CloseTeacherAccountsButton.Content = "返回";
        TeacherAccountsSchoolProfile.IsVisible = OpenSchoolProfile is not null;
        await RunAsync(() => PendingForSelection is { } pending ? ReadReceiptAsync(pending, keepSelection: false) : LoadAsync());
        if (!_closed) Focus(_entryAccountId is null ? TeacherAccountSearch : Narrow ? BackToTeacherList : TeacherAccountRows);
    }

    internal bool CanClose() => !_writing;

    internal void End()
    {
        if (_closed) return;
        _closed = true;
        _lifetime.Cancel();
        _lifetime.Dispose();
    }

    private async void OpenSchoolProfileClicked(object? sender, RoutedEventArgs e)
    {
        if (OpenSchoolProfile is not { } open || Pending is not null) return;
        await RunAsync(async () => { if (await open() && !_closed) await LoadAsync(); });
        if (!_closed) Focus(TeacherAccountsSchoolProfile);
    }

    private async void OpenSchoolAccountClicked(object? sender, RoutedEventArgs e)
    {
        if (OpenSchoolAccount is not { } open || sender is not Button entry) return;
        RememberListPosition();
        string? accountId = entry == SchoolPermissionsButton ? null : Current?.Id;
        if (entry != SchoolPermissionsButton && accountId is null) return;
        await RunAsync(async () =>
        {
            await open(accountId);
            if (!_closed) await LoadAsync();
        });
        if (!_closed) { RestoreListPosition(); Focus(entry); }
    }

    private async void OpenStaffClicked(object? sender, RoutedEventArgs args)
    {
        if (sender is not Button entry || !entry.IsEnabled ||
            (entry == PeopleRolesButton ? OpenRoles : OpenReview) is not { } open) return;
        RememberListPosition();
        await RunAsync(async () =>
        {
            await open();
            if (!_closed) await LoadAsync();
        });
        if (!_closed) { RestoreListPosition(); Focus(entry); }
    }

    private async void OpenBulkClicked(object? sender, RoutedEventArgs args)
    {
        if (OpenBulkAllocation is not { } open) return;
        await RunAsync(async () => { if (await open() && !_closed) await LoadAsync(); });
        if (!_closed) TeacherAccountBulk.Focus();
    }
    private Dictionary<string, StatusIntent> Operations => PendingBySession.GetOrCreateValue(_client);
    private StatusIntent? Pending => Operations.GetValueOrDefault(_school.Id);
    private StatusIntent? PendingForSelection => Pending is { } pending &&
        ((_selectedId ?? _entryAccountId) is not { } selected || pending.AccountId == selected) ? pending : null;
    private ManagedTeacherAccount? Current => _directory?.Accounts.SingleOrDefault(account => account.Id == _selectedId);

    private async Task LoadAsync()
    {
        var directory = await _client.GetTeacherAccountsAsync(_school.Id, _lifetime.Token);
        if (_closed) return;
        _confirmation = null;
        _directory = directory;
        if (directory.ActiveTermId is null && _filter == TeacherWithDuties) _filter = null;
        TeacherAccountsScope.Text = $"{_school.Name} · 教师登录 · " + (directory.Mode switch
        {
            "LOCAL_PIN" => "个人 PIN", "SHARED_PASSWORD" => "学校通用口令", _ => "OAuth 邮箱"
        });
        Filter();
    }

    private void ClearDirectory()
    {
        _directory = null;
        TeacherAccountsScope.Text = _school.Name;
        Filter();
    }

    private static bool FirstLogin(ManagedTeacherAccount row) => !row.Disabled && row.LastLoginAt is null;

    private static bool Matches(ManagedTeacherAccount account, string[] words) => words.All(word =>
        account.Display.Contains(word, StringComparison.OrdinalIgnoreCase) ||
        account.Assignments.Any(a => a.Label.Contains(word, StringComparison.OrdinalIgnoreCase)) ||
        account.Duties.Any(d => d.Label.Contains(word, StringComparison.OrdinalIgnoreCase)));

    private void ChooseFilter(object? sender, RoutedEventArgs args)
    {
        if (_busy || sender is not Button button) return;
        _filter = button == ReviewFirstLogin ? TeacherFirstLogin : button == ReviewDisabled ? TeacherDisabled :
            button == ReviewDuties ? TeacherWithDuties : button == TeacherAll ? null : button;
        Filter(userChange: true);
        if (button == ReviewFirstLogin || button == ReviewDisabled || button == ReviewDuties) Focus(TeacherAccountSearch);
    }

    private void ClearSearchClicked(object? sender, RoutedEventArgs args)
    {
        _filter = null;
        TeacherAccountSearch.Clear();
        Filter(userChange: true);
        Focus(TeacherAccountSearch);
    }

    private void SearchKeyDown(object? sender, KeyEventArgs args)
    {
        if (args.Key != Key.Enter || _busy) return;
        Filter(userChange: true);
        if (TeacherAccountRows.ItemCount != 1) return;
        args.Handled = true;
        TeacherAccountRows.SelectedIndex = 0;
        if (Narrow) OpenDetailsClicked(sender, args);
        else Focus(TeacherAccountRows);
    }

    private void Filter(bool userChange = false)
    {
        if (TeacherAccountRows is null || _client is null) return;
        var words = (TeacherAccountSearch.Text ?? "").Split((char[]?)null, StringSplitOptions.RemoveEmptyEntries);
        var candidates = _directory?.Accounts.Where(a => Matches(a, words)).ToArray() ?? [];
        var rows = _filter == TeacherFirstLogin ? candidates.Where(FirstLogin).ToArray() :
            _filter == TeacherDisabled ? candidates.Where(a => a.Disabled).ToArray() :
            _filter == TeacherWithDuties ? candidates.Where(a => a.Duties.Count > 0).ToArray() : candidates;
        if (_selectedId is not null && rows.All(a => a.Id != _selectedId))
        {
            if (!userChange && Current is not null)
            {
                // A confirmed action can change the account's filter membership. Keep its identity visible.
                _filter = null;
                TeacherAccountSearch.Clear();
                Filter();
                return;
            }
            if (userChange && Current is not null)
            {
                _selectedId = _confirmation = null;
                _showDetails = false;
            }
        }
        _binding = true;
        TeacherAccountRows.ItemsSource = rows;
        TeacherAccountRows.SelectedItem = rows.FirstOrDefault(account => account.Id == _selectedId);
        _binding = false;
        bool filtered = words.Length > 0 || _filter is not null;
        int first = candidates.Count(FirstLogin), disabled = candidates.Count(a => a.Disabled);
        int duties = candidates.Count(a => a.Duties.Count > 0);
        TeacherFilters.IsVisible = _directory?.Accounts.Count > 0;
        TeacherAll.Content = $"全部 {candidates.Length}";
        TeacherFirstLogin.Content = $"从未登录 {first}";
        TeacherDisabled.Content = $"停用 {disabled}";
        TeacherWithDuties.Content = $"有岗位 {duties}";
        TeacherWithDuties.IsVisible = _directory?.ActiveTermId is not null;
        foreach (var button in TeacherFilters.Children.OfType<Button>())
            button.Classes.Set("current", button == (_filter ?? TeacherAll));
        ClearTeacherSearch.IsVisible = filtered;
        TeacherCount.Text = _directory is null ? "教师目录" : filtered
            ? $"找到 {rows.Length} 位教师" : $"教师目录 · {rows.Length} 人";
        TeacherListMessage.Text = _directory?.Mode == "OAUTH_EMAIL" ? "本校教师通过 OAuth 邮箱登录，可在「按邮箱分配」查看账号和待认领邀请。" :
            rows.Length > 0 ? null : _directory is null ? "暂无可显示的本校目录。" : filtered ? "没有匹配的账号。" : "本校暂无普通本地教师账号。";
        TeacherListMessage.IsVisible = TeacherListMessage.Text is not null;
        ReviewFirstLogin.Content = $"从未登录的启用账号　{first} 人　›";
        ReviewDisabled.Content = $"已停用的账号　{disabled} 人　›";
        ReviewDuties.Content = $"本学期承担岗位　{duties} 人　›";
        ReviewFirstLogin.IsEnabled = first > 0;
        ReviewDisabled.IsEnabled = disabled > 0;
        ReviewDuties.IsEnabled = duties > 0;
        ShowDetails();
    }

    private bool Narrow => Bounds.Width < 850;

    private void LayoutPanes()
    {
        bool narrow = Narrow;
        if (narrow && TeacherAccountsWorkspace.ColumnDefinitions.Count == 2 && (_confirmation is not null || TeacherDetailsPane.IsKeyboardFocusWithin && Current is not null)) _showDetails = true;
        bool details = _showDetails;
        if (TeacherAccountsWorkspace.ColumnDefinitions.Count != (narrow ? 1 : 2))
            TeacherAccountsWorkspace.ColumnDefinitions = new(narrow ? "*" : "1*,1.35*");
        TeacherListPane.IsVisible = !narrow || !details;
        TeacherDetailsPane.IsVisible = !narrow || details;
        Grid.SetColumn(TeacherDetailsPane, narrow ? 0 : 1);
        TeacherDetailsPane.Margin = narrow ? new Thickness(0) : new Thickness(10, 0, 0, 0);
        BackToTeacherList.IsVisible = narrow && details;
        OpenTeacherDetails.IsVisible = narrow && TeacherAccountRows.SelectedItem is ManagedTeacherAccount;
        OpenTeacherDetails.IsEnabled = !_busy;
    }

    private void ShowDetails()
    {
        var account = Current;
        TeacherDetailName.Text = account?.Display ?? (_directory is null ? "教师目录待读取" :
            _selectedId is null ? "教师概况" : "该账号暂不在本校目录");
        TeacherDetailData.IsVisible = account is not null;
        TeacherOverview.IsVisible = _directory is not null && _selectedId is null;
        bool empty = _directory?.Accounts.Count == 0;
        ReviewDisabled.IsVisible = ReviewFirstLogin.IsVisible = !empty;
        ReviewDuties.IsVisible = !empty && TeacherWithDuties.IsVisible;
        TeacherOverviewHint.Text = empty ? _directory?.Mode == "OAUTH_EMAIL" ? "在「管理账号与权限」中查看本校账号的角色和登录状态。" :
            "新建教师或批量导入后，可在这里查看账号、任课和岗位。" :
            string.IsNullOrWhiteSpace(TeacherAccountSearch.Text)
            ? "选择教师，查看登录状态、任课和岗位。" : "以下人数按当前搜索结果统计。";
        TeacherTeachingCount.Text = $"本学期任课 · {account?.Assignments.Count ?? 0}";
        TeacherDutyCount.Text = $"本学期岗位 · {account?.Duties.Count ?? 0}";
        TeacherDetailsScroll.Offset = default;
        TeacherDetailState.Text = account?.StateLabel;
        TeacherDetailLogin.Text = account is null ? null : account.LastLoginAt?.ToLocalTime().ToString("yyyy-MM-dd HH:mm:ss") ?? "从未登录";
        TeacherDetailAccess.Text = account is null ? null : account.Disabled ? "教师当前无法登录。恢复后可用原账号重新登录，仍保留原任课和岗位。" :
            account.LastLoginAt is null ? "请让教师用学校代码和短账号登录。首次登录后，学校总览会更新提醒。" : null;
        TeacherDetailAccess.IsVisible = TeacherDetailAccess.Text is not null;
        TeacherDetailAssignments.Children.Clear();
        TeacherDetailDuties.Children.Clear();
        if (account is not null && _directory is { } directory)
        {
            foreach (var row in account.Assignments)
                AddReference(TeacherDetailAssignments, row.WorkspaceType == "COURSE_GROUP" ? $"走班 · {row.Label}" : row.Label,
                    row.WorkspaceType switch
                    {
                        "ADMIN_CLASS" => new("teaching", row.TermId, row.WorkspaceId, row.SubjectId, account.Id),
                        "COURSE_GROUP" => new("group", row.TermId, row.WorkspaceId, row.SubjectId, account.Id),
                        _ => null
                    });
            if (directory.ActiveTermId is { } term)
                foreach (var row in account.Duties)
                    AddReference(TeacherDetailDuties, row.Label, new(row.Kind, term, row.TargetId, null, account.Id));
            foreach (var panel in new[] { TeacherDetailAssignments, TeacherDetailDuties })
                if (panel.Children.Count == 0) AddReference(panel, directory.ActiveTermId is null ? "当前无启用学期。" : "暂无安排。", null);
        }
        Render();
    }

    private void AddReference(Panel panel, string label, TeacherAccountDestination? destination)
    {
        if (destination is null || OpenDestination is not { } open)
        {
            panel.Children.Add(new TextBlock { Text = label, TextWrapping = TextWrapping.Wrap, Classes = { "muted" } });
            return;
        }
        var link = new Grid { ColumnDefinitions = new ColumnDefinitions("*,Auto"), ColumnSpacing = 8 };
        link.Children.Add(new TextBlock { Text = label, TextWrapping = TextWrapping.Wrap, VerticalAlignment = VerticalAlignment.Center });
        var arrow = new TextBlock { Text = "›", FontSize = ConsoleType.Section, Classes = { "muted" } };
        Grid.SetColumn(arrow, 1);
        link.Children.Add(arrow);
        var button = new Button
        {
            Content = link, Classes = { "action", "account-reference" }, Tag = destination,
            IsEnabled = !_busy && Pending is null
        };
        AutomationProperties.SetName(button, label);
        button.Click += async (_, _) =>
        {
            if (_busy || _confirmation is not null || Pending is not null || Current?.Id != destination.AccountId) return;
            RememberListPosition();
            await RunAsync(async () =>
            {
                await open(destination);
                if (!_closed) await LoadAsync();
            });
            if (_closed) return;
            RestoreListPosition();
            Focus(panel.Children.OfType<Button>().FirstOrDefault(row => Equals(row.Tag, destination)) ?? TeacherAccountRefresh);
        };
        panel.Children.Add(button);
    }

    private void Render()
    {
        var account = Current;
        bool writable = !_busy && _directory?.SupportsLocalWrites == true && Pending is null;
        NewTeacherAccountButton.IsVisible = _directory?.SupportsLocalWrites == true;
        NewTeacherAccountButton.IsEnabled = writable && _confirmation is null;
        TeacherAccountBulk.Content = _directory?.Mode == "OAUTH_EMAIL" ? "按邮箱分配" : "批量导入与分配";
        TeacherAccountBulk.IsEnabled = !_busy && _confirmation is null && Pending is null && _directory is not null && OpenBulkAllocation is not null;
        TeacherSchoolAccount.IsVisible = SchoolPermissionsButton.IsVisible = OpenSchoolAccount is not null;
        PeopleRolesButton.IsVisible = OpenRoles is not null;
        PeopleReviewButton.IsVisible = OpenReview is not null;
        PeopleRolesButton.IsEnabled = PeopleReviewButton.IsEnabled = _directory is not null &&
            !_busy && _confirmation is null && Pending is null;
        TeacherSchoolAccount.IsEnabled = SchoolPermissionsButton.IsEnabled = !_busy && _confirmation is null && Pending is null;
        TeacherAccountRefresh.IsEnabled = !_busy && _confirmation is null;
        TeacherAccountRefresh.Content = PendingForSelection is null ? "刷新目录" : "核对操作回执";
        TeacherAccountRefresh.Classes.Set("accent", PendingForSelection is not null);
        TeacherOtherReceipt.IsVisible = Pending is not null && PendingForSelection is null;
        TeacherOtherReceipt.IsEnabled = !_busy;
        if (TeacherOtherReceipt.IsVisible)
        {
            string label = $"核对 {Pending!.Display} 的操作回执";
            ToolTip.SetTip(TeacherOtherReceipt, label);
            AutomationProperties.SetName(TeacherOtherReceipt, label);
        }
        TeacherFilters.IsEnabled = ClearTeacherSearch.IsEnabled = TeacherOverview.IsEnabled = !_busy;
        TeacherAccountRows.IsEnabled = TeacherAccountSearch.IsEnabled = !_busy;
        CloseTeacherAccountsButton.IsEnabled = !_writing;
        TeacherDetailActions.IsVisible = account is not null && _confirmation is null;
        ChangeTeacherStatus.IsVisible = _directory?.SupportsLocalWrites == true;
        ChangeTeacherStatus.IsEnabled = ConfirmTeacherStatus.IsEnabled = writable && account is not null;
        ChangeTeacherStatus.Content = account?.Disabled == true ? "恢复账号" : "停用账号";
        ResetTeacherPin.IsVisible = _directory?.UsesPin == true;
        ResetTeacherPin.IsEnabled = writable && account is not null;
        TeacherDetailAssignments.IsEnabled = TeacherDetailDuties.IsEnabled = _confirmation is null;
        TeacherStatusConfirmation.IsVisible = account is not null && _confirmation is not null;
        LayoutPanes();
    }

    private void SearchChanged(object? sender, TextChangedEventArgs args) => Filter(userChange: true);

    private void Selected(object? sender, SelectionChangedEventArgs args)
    {
        if (_binding || TeacherAccountRows.SelectedItem is not ManagedTeacherAccount account) return;
        _selectedId = account.Id;
        _confirmation = null;
        ShowDetails();
    }

    private void RowsKeyDown(object? sender, KeyEventArgs args)
    {
        if (args.Key != Key.Enter || TeacherAccountRows.SelectedItem is not ManagedTeacherAccount) return;
        args.Handled = true;
        OpenDetailsClicked(sender, args);
    }

    private void OpenDetailsClicked(object? sender, RoutedEventArgs args)
    {
        if (_busy || TeacherAccountRows.SelectedItem is not ManagedTeacherAccount) return;
        RememberListPosition();
        _showDetails = true;
        Render();
        if (BackToTeacherList.IsVisible) Focus(BackToTeacherList);
    }

    private void RememberListPosition()
    {
        if (TeacherAccountRows.Scroll is ScrollViewer scroll) _listOffset = scroll.Offset;
    }

    private void BackClicked(object? sender, RoutedEventArgs args)
    {
        _confirmation = null;
        _showDetails = false;
        Render();
        RestoreListPosition(focus: true);
    }

    private void RestoreListPosition(bool focus = false) => Dispatcher.UIThread.Post(() =>
    {
        if (_closed || !TeacherListPane.IsEffectivelyVisible) return;
        if (TeacherAccountRows.Scroll is ScrollViewer scroll) scroll.Offset = _listOffset;
        if (!focus) return;
        if (TeacherAccountRows.SelectedItem is { } account && TeacherAccountRows.ContainerFromItem(account) is ListBoxItem row) row.Focus();
        else TeacherAccountSearch.Focus();
    }, DispatcherPriority.Loaded);

    private async void CreateClicked(object? sender, RoutedEventArgs args)
    {
        if (NewTeacherAccountButton.IsEffectivelyEnabled) await ShowFormAsync(null);
    }

    private async void ResetClicked(object? sender, RoutedEventArgs args)
    {
        if (ResetTeacherPin.IsEffectivelyEnabled && Current is { } account) await ShowFormAsync(account.Id);
    }

    private async Task ShowFormAsync(string? resetId)
    {
        RememberListPosition();
        await RunAsync(async () =>
        {
            var editor = new TeacherAccountEditor(_client, _school, resetId) { SessionExpired = SessionExpired };
            if (OpenEditor is not { } open || !await open(editor)) return;
            if (_closed || editor.Receipt is not { } receipt) return;
            if (resetId is null) { _filter = null; TeacherAccountSearch.Clear(); }
            await RefreshAfterConfirmedAsync(receipt, resetId is null ? $"已创建 {receipt.Account.Display}。" : "PIN 已重置，教师需重新登录。");
        });
        if (_closed) return;
        RestoreListPosition();
        Focus(resetId is not null && ResetTeacherPin.IsEffectivelyVisible ? ResetTeacherPin :
            BackToTeacherList.IsEffectivelyVisible ? BackToTeacherList : TeacherAccountSearch);
    }

    private void ChangeStatusClicked(object? sender, RoutedEventArgs args)
    {
        if (Current is not { } account || !ChangeTeacherStatus.IsEnabled) return;
        _confirmation = account.Disabled ? "RESTORE" : "DISABLE";
        ConfirmTeacherStatus.Classes.Set("accent", account.Disabled);
        ConfirmTeacherStatus.Classes.Set("disable", !account.Disabled);
        TeacherStatusConfirmation.Classes.Set("disable", !account.Disabled);
        ConfirmTeacherStatus.Content = account.Disabled ? "确认恢复" : "确认停用";
        TeacherStatusExplanation.Text = account.Disabled
            ? $"恢复 {account.Display} 后，教师可用原账号重新登录。"
            : $"停用 {account.Display}？现有会话会退出，任课和岗位仍保留。";
        Render();
        Focus(account.Disabled ? ConfirmTeacherStatus : CancelTeacherStatus);
    }

    private void OnConfirmationKeyDown(object? sender, KeyEventArgs args)
    {
        if (args.Key != Key.Escape || _confirmation is null || _busy) return;
        args.Handled = true;
        CancelStatusClicked(sender, args);
    }

    private void CancelStatusClicked(object? sender, RoutedEventArgs args)
    {
        _confirmation = null;
        Render();
        Focus(ChangeTeacherStatus);
    }

    private async void ConfirmStatusClicked(object? sender, RoutedEventArgs args)
    {
        if (_confirmation is not { } action || Current is not { } account || _directory is not { } directory || !ConfirmTeacherStatus.IsEnabled) return;
        await RunAsync(async () =>
        {
            _writing = true;
            _confirmation = null;
            var pending = new StatusIntent(account.Id, account.Display, action, Guid.NewGuid());
            Operations[_school.Id] = pending;
            Render();
            TeacherAccountReceipt result;
            try
            {
                try { result = await _client.UpdateTeacherAccountAsync(directory, account.Id, action, null, pending.RequestId, _lifetime.Token); }
                finally
                {
                    _writing = false;
                    if (!_closed) Render();
                }
            }
            catch (ConsoleApiException error) when (TeacherAccountEditor.Uncertain(error))
            {
                await ReadReceiptAsync(pending, keepSelection: false);
                return;
            }
            catch (ConsoleApiException error)
            {
                Operations.Remove(_school.Id);
                if (error.StatusCode == 409) await LoadAsync();
                throw;
            }
            await ApplyReceiptAsync(pending, result, keepSelection: false);
        });
    }

    private async Task ReadReceiptAsync(StatusIntent pending, bool keepSelection)
    {
        Notice($"正在按原请求编号只读核对 {pending.Display} 的操作结果…");
        var receipt = await _client.GetTeacherAccountReceiptAsync(_school.Id, pending.RequestId, pending.Action, _lifetime.Token);
        if (_closed) return;
        if (receipt is not null) { await ApplyReceiptAsync(pending, receipt, keepSelection); return; }
        await LoadAsync();
        if (_closed) return;
        Operations.Remove(_school.Id);
        var observed = _directory?.Accounts.SingleOrDefault(account => account.Id == pending.AccountId);
        Notice($"暂无 {pending.Display} 的操作回执。服务器当前{(observed is null ? "已无此目录项" : $"显示{observed.StateLabel}")}，可刷新复核后再决定。");
    }

    private async Task ApplyReceiptAsync(StatusIntent pending, TeacherAccountReceipt receipt, bool keepSelection)
    {
        if (_closed) return;
        if (receipt.Account.Id != pending.AccountId) throw new ConsoleApiException(0, "账号回执与原操作不一致，请重新核对。");
        Operations.Remove(_school.Id);
        bool disabledByOperation = pending.Action == "DISABLE";
        string confirmation = $"回执确认本次已{(disabledByOperation ? "停用" : "恢复")} {receipt.Account.Display}。";
        await RefreshAfterConfirmedAsync(receipt, confirmation, disabledByOperation, keepSelection);
    }

    private async Task RefreshAfterConfirmedAsync(TeacherAccountReceipt receipt, string confirmation, bool? disabledByOperation = null,
        bool keepSelection = false)
    {
        if (!keepSelection)
        {
            _selectedId = receipt.Account.Id;
            _showDetails = true;
        }
        try { await LoadAsync(); }
        catch (ConsoleApiException error) when (error.StatusCode is not (401 or 403))
        {
            if (_closed) return;
            ClearDirectory();
            Notice(confirmation + "目录暂未刷新，请稍后重新读取。", error: true);
            return;
        }
        if (_closed) return;
        if (disabledByOperation is { } expected)
        {
            var current = _directory?.Accounts.SingleOrDefault(account => account.Id == receipt.Account.Id);
            if (current is null) confirmation += "当前目录中已无此账号。";
            else if (current.Disabled != expected) confirmation += $"该账号当前{current.StateLabel}。";
            else confirmation += expected ? "任课和岗位保留。" : "教师可以重新登录。";
        }
        Notice(confirmation);
    }

    private async void RefreshClicked(object? sender, RoutedEventArgs args) => await RunAsync(async () =>
    {
        if (PendingForSelection is { } pending) await ReadReceiptAsync(pending, keepSelection: false);
        else { await LoadAsync(); if (!_closed) Notice("目录已刷新。"); }
    });

    private async void OtherReceiptClicked(object? sender, RoutedEventArgs args)
    {
        if (Pending is not { } pending || PendingForSelection is not null) return;
        RememberListPosition();
        await RunAsync(() => ReadReceiptAsync(pending, keepSelection: true));
        if (_closed) return;
        RestoreListPosition();
        Focus(TeacherOtherReceipt.IsEffectivelyVisible ? TeacherOtherReceipt : TeacherAccountRefresh);
    }

    private async Task RunAsync(Func<Task> work)
    {
        if (_busy || _closed) return;
        _busy = true;
        Render();
        try { await work(); }
        catch (OperationCanceledException) when (_closed) { }
        catch (ConsoleApiException error)
        {
            if (_closed) return;
            if (error.StatusCode is 401 or 403)
            {
                Operations.Remove(_school.Id);
                _selectedId = null;
                ClearDirectory();
            }
            Notice(Pending is null ? error.Message : $"操作回执待核对。{error.Message}", error: true);
            if (error.StatusCode == 401) SessionExpired?.Invoke(error);
            else if (error.StatusCode == 403) AuthorizationLost?.Invoke(error);
        }
        finally
        {
            _busy = _writing = false;
            if (!_closed) ShowDetails();
        }
    }

    private void Notice(string message, bool error = false)
    {
        TeacherAccountsNotice.Text = message;
        TeacherAccountsNotice.IsVisible = true;
        TeacherAccountsNotice.Classes.Set("error", error);
    }

    private void Focus(Control target) => Dispatcher.UIThread.Post(() =>
    {
        if (!_closed && target.IsEffectivelyVisible && target.IsEffectivelyEnabled) target.Focus();
    }, DispatcherPriority.Loaded);

    private void CloseClicked(object? sender, RoutedEventArgs args) { if (CanClose()) CloseRequested?.Invoke(); }
}
