using Avalonia;
using Avalonia.Automation;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Interactivity;
using Avalonia.Layout;
using Avalonia.Media;
using NPEduConsole.Core;

namespace NPEduConsole.App;

public sealed partial class GradeStaffingView
{
    private readonly TeachingBasket _basket = null!;
    private TeachingBatchReview? _review;
    private bool _checking, _receipt, _retryAllowed;
    internal string? TermLabel { get; private set; }
    internal bool CanClose() => !_checking;

    private void UpdateBatchButton()
    {
        BatchOpen.IsVisible = _basket.Entries.Count != 0;
        BatchOpen.IsEnabled = !_busy;
        BatchOpen.Content = _basket.Pending is null ? $"核对草稿 · {_basket.Entries.Count}" : "核对上次保存";
    }

    private async void OpenBatch(object? sender, RoutedEventArgs e)
    {
        if (_busy || _ended || _checking || _basket.Entries.Count == 0) return;
        _receipt = false;
        MatrixBody.IsVisible = false;
        BatchBody.IsVisible = true;
        BatchHeading.Text = "核对跨班草稿";
        BatchBack.Focus(NavigationMethod.Tab);
        await CheckAsync(false);
    }

    private async void BackToMatrix(object? sender, RoutedEventArgs e) => await ReturnToMatrixAsync();

    private async Task ReturnToMatrixAsync()
    {
        if (_checking || _ended) return;
        BatchBody.IsVisible = false;
        MatrixBody.IsVisible = true;
        _review = null;
        BatchRows.Children.Clear();
        await LoadAsync(Grade?.Id, reloadGrades: true);
        if (!_ended) (BatchOpen.IsVisible ? BatchOpen : MatrixBack).Focus(NavigationMethod.Tab);
    }

    private async void ReviewBatch(object? sender, RoutedEventArgs e) => await CheckAsync(false);
    private async void SaveBatch(object? sender, RoutedEventArgs e) => await CheckAsync(true);

    private async Task CheckAsync(bool save)
    {
        if (_ended || _checking || !BatchBody.IsVisible || _receipt || _basket.Term is not { } term || _basket.Entries.Count == 0) return;
        bool firstSubmission = save && _basket.Pending is null;
        if (save && (!SupportsTeachingBatches || (firstSubmission ? !CanSave : !_retryAllowed))) return;
        bool restoreFocus = BatchBody.IsKeyboardFocusWithin;
        _retryAllowed = false;
        var items = _basket.Entries.Select(entry => entry.Item).ToArray();
        bool drawn = false;
        if (save) _basket.Pending ??= new(Guid.NewGuid(), items, _review!);
        _checking = true;
        BatchRows.IsEnabled = BatchReview.IsEnabled = BatchSave.IsEnabled = BatchBack.IsEnabled = false;
        BatchNotice.Text = save ? "正在保存整份草稿…" : "正在核对各班当前任课…";
        BatchScope.Text = $"{_school.Name}  ·  {_basket.TermName ?? "原学期"}  ·  {items.Select(i => i.GradeId).Distinct().Count()} 个年级  ·  {items.Length} 项";
        try
        {
            if (_basket.Pending is { } pending)
            {
                _review = pending.Review;
                TeachingBatchResult? result = null;
                if (save)
                {
                    try
                    {
                        result = await _client.SaveTeachingBatchAsync(_school.Id, term, pending.Items, pending.Review,
                            pending.Id, _lifetime.Token);
                    }
                    catch (ConsoleApiException error) when (
                        firstSubmission && error.StatusCode is 400 or 404 or 405 or 426 or 429 ||
                        error is { StatusCode: 422, Code: "TEACHING_DRAFT_INVALID" } or
                            { StatusCode: 409, Code: "TEACHING_TERM_CHANGED" or "TEACHING_CLASS_CHANGED" or "TEACHING_SUBJECT_CHANGED" })
                    {
                        // A rejected POST is distinct from an unavailable receipt lookup.
                        _basket.Pending = null;
                        _review = null;
                        throw;
                    }
                    catch (Exception error) when (!_ended && error is HttpRequestException or OperationCanceledException
                        or ConsoleApiException { StatusCode: 0 or 408 or >= 500 }) { }
                }
                if (result is null && !_ended)
                {
                    BatchNotice.Text = "正在查询上次保存的回执…";
                    result = await _client.ReadTeachingBatchAsync(_school.Id, term, pending.Items, pending.Review,
                        pending.Id, _lifetime.Token);
                    if (result is null)
                    {
                        _retryAllowed = SupportsTeachingBatches;
                        BatchNotice.Text = _retryAllowed ? "暂未查到回执。按原编号重试会取回回执，或在安排未变化时完成保存。"
                            : "暂未查到回执。当前服务器不支持跨班保存，请稍后再查询。";
                        return;
                    }
                }
                if (_ended || result is null) return;
                _basket.Pending = null;
                if (result.State == "APPLIED")
                {
                    _receipt = true;
                    BatchHeading.Text = "跨班任课已保存";
                    BatchNotice.Text = $"已更新 {_review.Rows.Count(r => r.Changed)} 项任课。回执编号  {pending.Id}";
                    DrawBatch();
                    _basket.Entries.Clear();
                }
                else
                {
                    var previous = _review;
                    _review = new(result.Rows!);
                    BatchNotice.Text = "部分安排已变化，整批未保存。请检查标记项后重新核对。";
                    DrawBatch(previous);
                    drawn = true;
                    _review = null;
                }
            }
            else
            {
                _review = null;
                if (!SupportsTeachingBatches)
                {
                    BatchNotice.Text = "当前服务器不支持跨班保存。可返回班级详情，逐班办理。";
                    return;
                }
                var review = await _client.ReviewTeachingBatchAsync(_school.Id, term, items, _lifetime.Token);
                if (_ended) return;
                _review = review;
                var blocked = review.Rows.Count(row => row.Blocked);
                BatchNotice.Text = blocked > 0 ? $"有 {blocked} 项需要处理。修改或移除这些草稿后再保存。"
                    : CanSave ? "请核对各班任课及访问权限。保存后整批生效。"
                    : "当前安排与草稿一致，无需保存。可移除已完成的草稿。";
            }
        }
        catch (ConsoleApiException error) when (error.StatusCode is 401 or 403)
        {
            if (!_ended) AccessLost?.Invoke(error);
        }
        catch (Exception error) when (error is ConsoleApiException or HttpRequestException or OperationCanceledException)
        {
            if (_ended) return;
            BatchNotice.Text = error is ConsoleApiException { Code: "TEACHING_BATCH_MISMATCH" } mismatch ? mismatch.Message
                : _basket.Pending is not null ? "保存结果尚未确认。请查询原回执，勿另行提交。"
                : error is ConsoleApiException { StatusCode: 404 or 405 or 426 } ? "当前服务器不支持跨班保存。可返回班级详情，逐班办理。"
                : error is ConsoleApiException api ? api.Message : "暂时无法读取任课，请重新核对。";
        }
        finally
        {
            _checking = false;
            if (!_ended)
            {
                if (!_receipt && !drawn) DrawBatch();
                BatchRows.IsEnabled = BatchBack.IsEnabled = true;
                BatchReview.IsEnabled = true;
                BatchReview.IsVisible = !_receipt;
                BatchReview.Content = _basket.Pending is null ? "重新核对" : "查询回执";
                BatchSave.IsVisible = !_receipt && (_basket.Pending is null || _retryAllowed);
                BatchSave.IsEnabled = _basket.Pending is not null ? _retryAllowed : CanSave;
                BatchSave.Content = _basket.Pending is not null ? "按原编号重试" : "确认保存";
                BatchSummary.Text = _receipt ? "返回任课表查看最新安排" : _basket.Pending is { } retry ? $"原编号  {retry.Id}"
                    : "草稿仅在本次登录中保留";
                UpdateBatchButton();
                if (restoreFocus && BatchBody.IsEffectivelyVisible && !BatchBody.IsKeyboardFocusWithin)
                    (_receipt ? BatchBack : BatchReview).Focus(NavigationMethod.Tab);
            }
        }
    }

    private bool CanSave => _review is { } review && review.Rows.All(r => !r.Blocked) && review.Rows.Any(r => r.Changed);

    private void DrawBatch(TeachingBatchReview? previous = null)
    {
        BatchRows.Children.Clear();
        foreach (var (entry, index) in _basket.Entries.Select((entry, i) => (entry, i)))
        {
            var grid = new Grid { ColumnDefinitions = new("*,Auto"), ColumnSpacing = 12, Margin = new Thickness(8, 8) };
            var info = new StackPanel { Spacing = 2 };
            grid.Children.Add(info);
            var row = _review?.Rows[index];
            var grade = MatrixGrade.Items.OfType<GradePlanLabel>().FirstOrDefault(g => g.Id == entry.Item.GradeId);
            var room = row is null || row.State == "INVALID" ? entry.Room : row.ClassName;
            var scope = grade is not null && !room.StartsWith(grade.Name, StringComparison.Ordinal) ? grade.Name + "  /  " : "";
            var title = $"{scope}{room}  ·  {row?.SubjectName ?? entry.Subject}";
            info.Children.Add(new TextBlock { Text = title, FontSize = ConsoleType.Emphasis, FontWeight = FontWeight.SemiBold, TextWrapping = TextWrapping.Wrap });
            void Label(string value, bool warn = false)
            {
                var label = new TextBlock { Text = value, TextWrapping = TextWrapping.Wrap, Classes = { "muted" } };
                if (warn) label.Bind(TextBlock.ForegroundProperty, label.GetResourceObservable("WarningBrush"));
                info.Children.Add(label);
            }
            if (row is null) Label($"草稿　{entry.Summary}");
            else
            {
                var teacher = row.TeacherName is null ? entry.Teacher :
                    new TeachingTeacher(entry.Item.AccountId!, row.TeacherName, row.Username).ToString();
                var planned = TeachingPreviewRow.Planned(new(row.ClassId, entry.Room, row.State, row.Message, row.Version,
                    row.Assignments), teacher, entry.Draft(_basket.Term!));
                Label($"{(_receipt ? "原安排" : "当前")}　{planned.Before}");
                Label($"{(_receipt ? "已保存" : "草稿")}　{(row.Blocked ? entry.Summary : planned.After)}");
                bool changed = previous is not null && previous.Rows[index].Version != row.Version;
                if (row.Changed)
                {
                    string? access = row.State == "REMOVE" ? "原教师的班级访问权限保留" :
                        row.NextRole == row.MemberRole ? null :
                        (row.MemberRole is null ? "新增" : "提升为") + (row.NextRole == "TEACHER" ? "教师权限" : "助教权限");
                    if (access is not null)
                    {
                        Label(changed ? $"安排已变化  ·  {access}" : access, true);
                        changed = false;
                    }
                }
                if (changed) Label("自上次核对后有变化", true);
                if (row.Blocked || !row.Changed) Label(row.Message, row.Blocked);
            }
            if (!_receipt && _basket.Pending is null)
            {
                var actions = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 6, VerticalAlignment = VerticalAlignment.Center };
                Grid.SetColumn(actions, 1);
                grid.Children.Add(actions);
                void Action(string text, EventHandler<RoutedEventArgs> handler)
                {
                    var button = new Button { Content = text, Classes = { "action" }, Tag = entry };
                    AutomationProperties.SetName(button, $"{text}草稿 · {title}");
                    button.Click += handler;
                    actions.Children.Add(button);
                }
                if (SupportsTeachingBatches && _term == _basket.Term) Action("修改", EditEntry);
                Action("移除", RemoveEntry);
            }
            var line = new Border { BorderThickness = new Thickness(0, 0, 0, 1), Child = grid };
            line.Bind(Border.BorderBrushProperty, line.GetResourceObservable("LineBrush"));
            BatchRows.Children.Add(line);
        }
    }

    private async void EditEntry(object? sender, RoutedEventArgs e)
    {
        if (!SupportsTeachingBatches || _checking || _ended || _basket.Pending is not null || sender is not Button { Tag: BatchEntry entry } ||
            _term != _basket.Term || _term is null || OpenItem is null) return;
        _review = null;
        var item = entry.Item;
        await OpenItem(new(Target.Subject, item.ClassId, item.SubjectId, entry.Subject, entry.Room), _term, item.GradeId);
        _basket.ReviewOnReturn = false;
        if (!_ended && IsEffectivelyVisible) await CheckAsync(false);
    }

    private async void RemoveEntry(object? sender, RoutedEventArgs e)
    {
        if (_checking || _ended || _basket.Pending is not null || sender is not Button { Tag: BatchEntry entry }) return;
        if (!_basket.Entries.Remove(entry)) return;
        _review = null;
        if (_basket.Entries.Count == 0) await ReturnToMatrixAsync();
        else
        {
            await CheckAsync(false);
            if (!_ended && BatchReview.IsEffectivelyVisible) BatchReview.Focus(NavigationMethod.Tab);
        }
    }
}
