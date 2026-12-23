using System.Text.RegularExpressions;
using Avalonia;
using Avalonia.Automation;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Input.Platform;
using Avalonia.Interactivity;
using Avalonia.Layout;
using Avalonia.Threading;
using NPEduConsole.Core;

namespace NPEduConsole.App;

public sealed partial class TeacherAllocationView
{
    private sealed class TeacherRow(AllocationTeacher value)
    {
        internal string Identity = value.Username ?? value.Email ?? "", Name = value.Name ?? "", Pin = value.Pin ?? "";
        internal string? AccountId = value.AccountId;
        internal bool ConfirmSameName = value.ConfirmSameName;
        internal readonly List<AllocationAccess> Access = [.. value.Access];

        internal AllocationTeacher Snapshot(string mode) => new(
            mode == "OAUTH_EMAIL" ? null : Identity.Trim(), mode == "OAUTH_EMAIL" ? Identity.Trim() : null, AccountId,
            string.IsNullOrWhiteSpace(Name) ? null : Name.Trim(), mode == "LOCAL_PIN" && Pin.Length != 0 ? Pin : null,
            ConfirmSameName, [.. Access]);
    }

    private sealed record WorkspaceOption(AllocationWorkspace? Room, string Text)
    {
        public override string ToString() => Text;
    }

    private readonly List<TeacherRow> _teachers = [];
    private readonly Dictionary<string, Control> _allocationFields = new();
    private bool _buildingRows;
    private TeacherRow? SelectedTeacher => AllocationTeachers.SelectedIndex is var index && index >= 0 && index < _teachers.Count ?
        _teachers[index] : null;
    private static readonly string[] RoleValues = ["TEACHER", "ASSISTANT", "VIEWER"];
    private static readonly string[] Roles = ["教师", "助教", "只读"];

    private static string RoleLabel(string? value) => value switch
    { "TEACHER" => "教师", "ASSISTANT" => "助教", "VIEWER" => "只读", "OWNER" => "所有者", _ => "—" };

    private void SetTable(IEnumerable<AllocationTeacher> rows, bool dirty)
    {
        foreach (var row in _teachers) row.Pin = "";
        _teachers.Clear();
        _teachers.AddRange(rows.Select(row => new TeacherRow(row with
        {
            Access = row.Access.Select(access =>
            {
                if (access.WorkspaceId is not null || access.WorkspaceCode is null) return access;
                var room = _catalog?.Workspaces.FirstOrDefault(board => board.Code == access.WorkspaceCode);
                return room is null ? access : access with { WorkspaceId = room.Id };
            }).ToArray()
        })));
        RebuildEditors();
        if (dirty) Edited();
    }

    private void ClearPins()
    {
        foreach (var row in _teachers) row.Pin = "";
        if (!_closed) RebuildEditors();
    }

    private void RebuildEditors()
    {
        AllocationTableEmpty.IsVisible = _teachers.Count == 0;
        AllocationTableEmpty.Text = _archivedCorrection ? "从目录选择已有教师，核对历史班级访问。" :
            "从目录选择已有教师，或添加教师行。多人分配可从 Excel 粘贴。";
        var previous = AllocationTeachers.SelectedIndex;
        _buildingRows = true;
        try
        {
            _allocationFields.Clear();
            AllocationTeachers.ItemsSource = _teachers.Select((row, i) =>
            {
                var path = $"teachers[{i}]";
                var identity = _archivedCorrection ?
                    _catalog?.Accounts.FirstOrDefault(account => account.Id == row.AccountId)?.ToString() ?? row.AccountId ?? "" :
                    row.Identity;
                var person = Input(path + (EmailMode ? ".email" : ".username"), identity, EmailMode ? "邮箱" : "短账号",
                    EmailMode ? 191 : 32, changed =>
                    {
                        row.Identity = changed;
                        row.AccountId = null;
                        row.ConfirmSameName = false;
                        for (int j = 0; j < row.Access.Count; j++)
                            row.Access[j] = row.Access[j] with { ConfirmReduction = false };
                        if (SelectedTeacher == row)
                        {
                            ClearReview();
                            RebuildAccessEditor();
                        }
                    });
                var name = Input(path + ".name", row.Name, "姓名", 64, changed =>
                {
                    row.Name = changed;
                    row.ConfirmSameName = false;
                    if (SelectedTeacher == row)
                    {
                        UpdateAllocationEditorTitle(row);
                        AllocationConfirmName.IsChecked = false;
                        AllocationConfirmName.IsVisible = false;
                    }
                });
                if (_archivedCorrection)
                {
                    person.IsReadOnly = name.IsReadOnly = true;
                    _allocationFields[path + ".accountId"] = person;
                }
                var known = _catalog?.Accounts.Any(item => item.Username is not null &&
                    string.Equals(item.Username, row.Identity, StringComparison.OrdinalIgnoreCase)) == true;
                var pin = PinMode ? Input(path + ".pin", row.Pin, known ? "沿用原凭据" : "初始 PIN", 8, value => row.Pin = value, secret: true) :
                    new TextBlock { IsVisible = false } as Control;
                if (known) pin.IsEnabled = false;
                var line = Columns(PinMode ? "1.3*,1*,1*,100" : "1.3*,1*,0,100",
                    person, name, pin, RemoveButton("移出此行", () => { row.Pin = ""; _teachers.Remove(row); RebuildEditors(); Edited(); }));
                line.GotFocus += (_, _) => { if (AllocationTeachers.SelectedIndex != i) AllocationTeachers.SelectedIndex = i; };
                _allocationFields[path] = person;
                return line;
            }).ToArray();
            AllocationTeachers.SelectedIndex = _teachers.Count == 0 ? -1 : Math.Clamp(previous, 0, _teachers.Count - 1);
        }
        finally { _buildingRows = false; }
        RebuildAccessEditor();
    }

    private void UpdateAllocationEditorTitle(TeacherRow? teacher)
    {
        if (teacher is null) { AllocationEditorHeading.Text = "班级访问"; return; }
        var identity = string.IsNullOrWhiteSpace(teacher.Identity) ? teacher.Name :
            string.IsNullOrWhiteSpace(teacher.Name) ? teacher.Identity : $"{teacher.Name}（{teacher.Identity}）";
        if (string.IsNullOrWhiteSpace(identity)) identity = $"第 {AllocationTeachers.SelectedIndex + 1} 行";
        AllocationEditorHeading.Text = $"{identity} · 班级访问 {teacher.Access.Count} 项";
    }

    // Confirmations belong to the exact teacher and access row flagged by the server preview.
    private bool RequiresConfirmation(string path) =>
        _reviewRows.Any(row => row.Action == "BLOCK" && row.Path == path);

    private void RebuildAccessEditor()
    {
        if (_buildingRows) return;
        var teacher = SelectedTeacher;
        _buildingRows = true;
        try
        {
            UpdateAllocationEditorTitle(teacher);
            var path = $"teachers[{AllocationTeachers.SelectedIndex}]";
            AllocationConfirmName.IsVisible = teacher is not null && !EmailMode && !_archivedCorrection &&
                (teacher.ConfirmSameName || RequiresConfirmation(path + ".confirmSameName"));
            AllocationConfirmName.IsChecked = teacher?.ConfirmSameName ?? false;
            AllocationAddAccess.IsVisible = teacher is not null && Term is not null;
            AllocationAccessRows.Children.Clear();
            if (teacher is null)
            {
                AllocationAccessRows.Children.Add(new TextBlock
                {
                    Text = _archivedCorrection ? "从目录加入教师，核对原学期的班级访问。" :
                        EmailMode ? "加入教师邮箱后，选择行政班或走班教学班。" :
                        "选中教师后，在这里分配行政班或走班教学班。只创建账号时可留空。",
                    Classes = { "muted" }, TextWrapping = Avalonia.Media.TextWrapping.Wrap
                });
                return;
            }
            _allocationFields[path + ".confirmSameName"] = AllocationConfirmName;
            if (teacher.Access.Count == 0)
                AllocationAccessRows.Children.Add(new TextBlock
                {
                    Text = _archivedCorrection ? "请选择要办理直接访问的行政班或走班教学班。" :
                        EmailMode ? "选择至少一个行政班或走班教学班。" : "留空只建普通学校账号。班级访问可稍后分配。",
                    Classes = { "muted" }, TextWrapping = Avalonia.Media.TextWrapping.Wrap
                });
            for (var i = 0; i < teacher.Access.Count; i++)
            {
                var index = i;
                var row = teacher.Access[index];
                var at = path + $".access[{index}]";
                var options = (_catalog?.Workspaces ?? []).Select(item => new WorkspaceOption(item, item.ToString())).ToList();
                var selected = options.FirstOrDefault(item => row.WorkspaceId is not null ? item.Room?.Id == row.WorkspaceId :
                    item.Room?.Code == row.WorkspaceCode);
                if (selected is null && (row.WorkspaceId is not null || row.WorkspaceCode is not null))
                {
                    selected = new(null, $"原范围 · {row.WorkspaceCode ?? row.WorkspaceId}");
                    options.Insert(0, selected);
                }
                var workspace = new ComboBox { ItemsSource = options, SelectedItem = selected,
                    HorizontalAlignment = HorizontalAlignment.Stretch, PlaceholderText = "选择行政班或走班教学班", MinWidth = 0 };
                var confirm = new CheckBox
                {
                    Content = "确认降低该教学空间的角色", IsChecked = row.ConfirmReduction,
                    IsVisible = row.Operation == "SET" && (row.ConfirmReduction || RequiresConfirmation(at + ".confirmReduction"))
                };
                AutomationProperties.SetName(workspace, "目标教学空间");
                workspace.IsEnabled = row.Operation != "REVOKE";
                workspace.SelectionChanged += (_, _) =>
                {
                    if (workspace.SelectedItem is WorkspaceOption { Room: { } room } && teacher.Access[index].WorkspaceId != room.Id)
                    {
                        teacher.Access[index] = teacher.Access[index] with { WorkspaceId = room.Id, WorkspaceCode = room.Code, ConfirmReduction = false };
                        confirm.IsChecked = false;
                        confirm.IsVisible = false;
                        Edited();
                    }
                };
                ComboBox operation;
                if (row.Operation == "REVOKE")
                {
                    operation = new ComboBox { ItemsSource = new[] { "撤回指定邀请" }, SelectedIndex = 0, IsEnabled = false };
                }
                else
                {
                    operation = new ComboBox { ItemsSource = new[] { "分配角色", "移除直接成员" },
                        SelectedIndex = row.Operation == "SET" ? 0 : 1 };
                    operation.SelectionChanged += (_, _) =>
                    {
                        var selectedOperation = operation.SelectedIndex == 1 ? "REMOVE" : "SET";
                        if (operation.SelectedIndex < 0 || teacher.Access[index].Operation == selectedOperation) return;
                        teacher.Access[index] = teacher.Access[index] with
                        {
                            Operation = selectedOperation,
                            Role = operation.SelectedIndex == 1 ? null : teacher.Access[index].Role ?? (_archivedCorrection ? "VIEWER" : "TEACHER"),
                            ConfirmReduction = false
                        };
                        RebuildAccessEditor();
                        Edited();
                    };
                }
                AutomationProperties.SetName(operation, "访问操作");
                var role = new ComboBox { ItemsSource = Roles, SelectedIndex = Array.IndexOf(RoleValues, row.Role),
                    PlaceholderText = "角色", IsVisible = row.Operation == "SET", MinWidth = 0 };
                AutomationProperties.SetName(role, "空间角色");
                role.SelectionChanged += (_, _) =>
                {
                    if (role.SelectedIndex >= 0 && teacher.Access[index].Role != RoleValues[role.SelectedIndex])
                    {
                        teacher.Access[index] = teacher.Access[index] with { Role = RoleValues[role.SelectedIndex], ConfirmReduction = false };
                        confirm.IsChecked = false;
                        confirm.IsVisible = false;
                        Edited();
                    }
                };
                confirm.IsCheckedChanged += (_, _) =>
                {
                    teacher.Access[index] = teacher.Access[index] with { ConfirmReduction = confirm.IsChecked == true };
                    Edited();
                };
                _allocationFields[at] = workspace;
                _allocationFields[at + ".workspaceId"] = workspace;
                _allocationFields[at + ".role"] = role.IsVisible ? role : operation;
                _allocationFields[at + ".confirmReduction"] = confirm;
                var actions = Columns("1.5*,1*,Auto", operation, role,
                    RemoveButton("移出草稿", () => { teacher.Access.RemoveAt(index); RebuildAccessEditor(); Edited(); }));
                var panel = new StackPanel {Spacing = 4, Children = {workspace, actions, confirm}};
                AllocationAccessRows.Children.Add(new Border {Classes = { "card" }, Padding = new Thickness(7), Child = panel});
            }
        }
        finally { _buildingRows = false; }
    }

    private static Grid Columns(string columns, params Control[] items)
    {
        var grid = new Grid {ColumnDefinitions = new(columns), ColumnSpacing = 5, Margin = new Thickness(0, 2)};
        for (var index = 0; index < items.Length; index++)
        {
            Grid.SetColumn(items[index], index);
            grid.Children.Add(items[index]);
        }
        return grid;
    }

    private TextBox Input(string path, string value, string label, int max, Action<string> change, bool secret = false)
    {
        var box = new TextBox { Text = value, PlaceholderText = label, MaxLength = max, MinWidth = 0 };
        box.Classes.Add("compact-field");
        if (secret) box.PasswordChar = '●';
        AutomationProperties.SetName(box, label);
        _allocationFields[path] = box;
        box.PropertyChanged += (_, args) =>
        {
            if (args.Property != TextBox.TextProperty) return;
            change(box.Text ?? "");
            Edited();
        };
        return box;
    }

    private static Button RemoveButton(string text, Action remove)
    {
        var button = new Button { Content = text, Classes = { "action" }, VerticalAlignment = VerticalAlignment.Center };
        button.Click += (_, _) => remove();
        return button;
    }

    private void SearchExistingChanged(object? sender, TextChangedEventArgs args) { if (_client is not null) RefreshExisting(); }

    private void RefreshExisting()
    {
        var query = AllocationSearchExisting.Text?.Trim() ?? "";
        AllocationExisting.ItemsSource = (_catalog?.Accounts ?? []).Where(row => row.Manageable &&
            (row.ToString().Contains(query, StringComparison.OrdinalIgnoreCase))).ToArray();
    }

    private void ExistingChosen(object? sender, SelectionChangedEventArgs args)
    {
        if (_binding || !CanEdit || AllocationExisting.SelectedItem is not AllocationAccount account) return;
        var row = GetOrAdd(account.Id, account.Username, account.Email, account.Name);
        RebuildEditors();
        AllocationTeachers.SelectedIndex = _teachers.IndexOf(row);
        AllocationExisting.SelectedIndex = -1;
        if (account.Disabled) Status("该账号已停用，请先在教师账号目录核对并恢复。");
        Edited();
    }

    private TeacherRow GetOrAdd(string? id, string? username, string? email, string? name)
    {
        var identity = EmailMode ? email : username;
        var row = _teachers.FirstOrDefault(item => id is not null && item.AccountId == id ||
            !_archivedCorrection && identity is not null && item.Identity.Equals(identity, StringComparison.OrdinalIgnoreCase));
        if (row is not null) return row;
        row = new(new(username, email, id, name, null, false, []));
        _teachers.Add(row);
        return row;
    }

    private void AddTeacherClicked(object? sender, RoutedEventArgs args)
    {
        _teachers.Add(new(new(null, null, null, null, null, false, [])));
        RebuildEditors();
        AllocationTeachers.SelectedIndex = _teachers.Count - 1;
        FocusAllocationField($"teachers[{AllocationTeachers.SelectedIndex}]");
        Edited();
    }

    private void TeacherSelected(object? sender, SelectionChangedEventArgs args)
    {
        if (!_buildingRows && ReferenceEquals(args.Source, AllocationTeachers)) RebuildAccessEditor();
    }

    private void AddAccessClicked(object? sender, RoutedEventArgs args)
    {
        if (SelectedTeacher is not { } teacher || Term is null) return;
        var initial = teacher.Access.Count == 0 ?
            _catalog?.Workspaces.FirstOrDefault(room => room.Id == _initialWorkspaceId) : null;
        teacher.Access.Add(new(initial?.Id, initial?.Code, "SET", _archivedCorrection ? "VIEWER" : "TEACHER"));
        RebuildAccessEditor();
        FocusAllocationField($"teachers[{AllocationTeachers.SelectedIndex}].access[{teacher.Access.Count - 1}]");
        Edited();
    }

    private void ConfirmNameChanged(object? sender, RoutedEventArgs args)
    {
        if (_buildingRows || SelectedTeacher is not { } teacher) return;
        teacher.ConfirmSameName = AllocationConfirmName.IsChecked == true;
        Edited();
    }

    private void LocateClicked(object? sender, RoutedEventArgs args)
    {
        if (AllocationDifferences.SelectedItem is AllocationDifference row) FocusAllocationIssue(row);
    }

    private void FocusAllocationIssue(AllocationDifference row)
    {
        if (!CanEdit) return;
        _locatedIssueKey = row.Key;
        SetStage(Stage.Edit);
        var match = Regex.Match(row.Path, @"^(teachers\[(\d+)\])");
        if (!match.Success || !int.TryParse(match.Groups[2].Value, out var index) || index >= _teachers.Count)
        {
            FocusLater(AllocationTerm.IsEnabled ? AllocationTerm : AllocationExisting);
            return;
        }
        AllocationTeachers.SelectedIndex = index;
        if (_archivedCorrection && row.Path.EndsWith(".accountId", StringComparison.Ordinal))
        {
            RevealArchivedIdentity();
            Status(row.Message ?? "请在教师目录重新核对原账号。");
        }
        else if (row.Path.Contains(".access", StringComparison.Ordinal) || row.Path.EndsWith(".confirmSameName", StringComparison.Ordinal))
            RevealAllocationAccess();
        FocusAllocationField(row.Path, match.Groups[1].Value);
    }

    private AllocationDifference WithReviewIdentity(AllocationDifference row)
    {
        var match = Regex.Match(row.Path, @"^teachers\[(\d+)\]");
        if (match.Success && int.TryParse(match.Groups[1].Value, out var index) && index < _teachers.Count)
        {
            var teacher = _teachers[index];
            var identity = string.IsNullOrWhiteSpace(teacher.Identity) ? teacher.AccountId : teacher.Identity.Trim();
            if (!string.IsNullOrEmpty(identity) && row.Teacher != identity)
                row = row with { Teacher = $"{row.Teacher}（{identity}）" };
        }
        if (row.WorkspaceId is { } id && _catalog?.Workspaces.FirstOrDefault(workspace => workspace.Id == id) is { } room)
        {
            row = row with { Workspace = room.ToString() };
            if (!EmailMode && row.Action == "ADD" && row.Current is null)
                row = row with { Current = "无直接访问" };
        }
        return row;
    }

    private void FocusAllocationField(string path, string? fallback = null)
    {
        Dispatcher.UIThread.Post(() =>
        {
            if (_closed) return;
            var field = _allocationFields.GetValueOrDefault(path);
            if (field?.IsEffectivelyEnabled != true && fallback is not null) field = _allocationFields.GetValueOrDefault(fallback);
            field?.BringIntoView();
            field?.Focus(NavigationMethod.Tab);
        }, DispatcherPriority.Loaded);
    }

    internal Func<Task<string?>>? ReadClipboardText { get; set; }

    private void OpenPasteClicked(object? sender, RoutedEventArgs args)
    {
        if (_closed || _inline is not null || _archivedCorrection || !CanEdit || _stage != Stage.Edit || _discard) return;
        var columns = Mode switch
        {
            "LOCAL_PIN" => "短账号　姓名　初始 PIN　班级代码　角色",
            "SHARED_PASSWORD" => "短账号　姓名　班级代码　角色",
            _ => "邮箱　姓名（可空）　班级代码　角色"
        };
        OpenInline(AllocationPaste, "从 Excel 粘贴教师", "按以下顺序复制各列。多个班级代码用逗号分隔，角色可填教师、助教或只读。",
            _teachers.Count > 0 ? "粘贴并替换教师表" : "粘贴到教师表", PasteAsync);
        AllocationInlineFields.Children.Add(new TextBlock { Text = columns, Classes = { "label" }, TextWrapping = Avalonia.Media.TextWrapping.Wrap });
        if (PinMode) AllocationInlineFields.Children.Add(Description("已有教师的初始 PIN 可留空。"));
        if (_teachers.Count > 0) AllocationInlineFields.Children.Add(Description($"粘贴成功后会替换表中的 {_teachers.Count} 行。预览并确认保存后才会更新学校数据。"));
    }

    private async Task PasteAsync()
    {
        var step = _inline;
        var catalog = _catalog;
        bool Current() => !_closed && step is not null && ReferenceEquals(_inline, step) && ReferenceEquals(_catalog, catalog)
            && _stage == Stage.Edit && CanEdit && !_discard && IsEffectivelyVisible;
        AllocationInlineIssue.Text = "正在读取剪贴板…";
        try
        {
            var text = ReadClipboardText is { } read ? await read() :
                HostWindow.Clipboard is { } clipboard ? await clipboard.TryGetTextAsync() : null;
            if (!Current()) return;
            if (string.IsNullOrWhiteSpace(text)) throw new ArgumentException("请先在 Excel 中复制教师数据。");
            LoadAllocationText(text, legacy: false);
            DismissInline();
        }
        catch (ArgumentException error) { if (Current()) AllocationInlineIssue.Text = error.Message; }
        catch (Exception error) when (error is InvalidOperationException or IOException or System.Runtime.InteropServices.ExternalException or OperationCanceledException)
        {
            if (Current()) AllocationInlineIssue.Text = "暂时无法读取剪贴板，请重新复制后再试。";
        }
    }
}
