using System.Globalization;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Interactivity;
using Avalonia.Threading;
using NPEduConsole.Core;

namespace NPEduConsole.App;

public sealed partial class SchoolStudyDisplayView
{
    private sealed record DisplayPage(StudyDisplayItem Item, string Body, int Part, int Parts);

    private async Task ReadDisplayAsync()
    {
        _savedDisplay = null;
        DisplayScreenRows.ItemsSource = null;
        SetDisplay(null);
        var display = await _client.ReadSchoolStudyDisplayAsync(_scope, _date, _lifetime.Token);
        if (_closed) return;
        _savedDisplay = display;
        SetDisplay(display);
    }

    private async void ReloadClicked(object? sender, RoutedEventArgs args) => await RunAsync(ReloadAsync);
    private async Task ReloadAsync()
    {
        if (_catalogStale && _confirmedSave is { } saved)
        {
            await RefreshAfterConfirmedSaveAsync(saved);
            return;
        }
        var target = Selected;
        var previous = _original;
        var local = ReadControls();
        var current = await _client.ReadSchoolStudyAsync(_school.Id, _lifetime.Token);
        if (_closed) return;
        if (current.TermId != _scope.TermId || current.Classes.All(row => row.Id != _scope.ClassId))
            throw new ConsoleApiException(409, "当前学期或班级已变化，请返回学校自习重新选择。", "TERM_NOT_ACTIVE");
        _review = null; _edit = null; _draftBeforeReview = null;
        _catalog = current;
        BindTargets(target);
        if (Selected is { } next && next.Type == target?.Type && next.Id == target.Id && local is not null && !local.SameSettings(previous))
        {
            var latest = _original;
            var retained = latest with
            {
                NoiseDisplay = local.NoiseDisplay == previous.NoiseDisplay ? latest.NoiseDisplay : local.NoiseDisplay,
                HomeworkEnabled = local.HomeworkEnabled == previous.HomeworkEnabled ? latest.HomeworkEnabled : local.HomeworkEnabled,
                SourceMode = local.SameSources(previous) ? latest.SourceMode : local.SourceMode,
                SourceClassIds = local.SameSources(previous) ? latest.SourceClassIds : local.SourceClassIds,
                RotationSeconds = local.RotationSeconds == previous.RotationSeconds ? latest.RotationSeconds : local.RotationSeconds,
            };
            BindTarget(next, retained);
            _targetWithDraft = next;
            Notice(!latest.SameSettings(previous) ? "本次未保存。已保留你改过的字段，学校当前值已重新读取，请再次预览。" :
                "已保留草稿并重新读取学校当前设置，请再次预览。");
        }
        else Notice("已重新读取学校当前设置。");
        await ReadDisplayAsync();
    }

    private void DiscardDraft(object? sender, RoutedEventArgs args)
    {
        if (Selected is not { } target || _busy || Pending is not null) return;
        _review = null; _edit = null; _draftBeforeReview = null;
        BindTarget(target);
        DropDraftPreview();
        Render();
    }

    private async void PlanClicked(object? sender, RoutedEventArgs args) => await RunAsync(async () =>
    {
        if (_scopeLost || _catalogStale || Selected is not { Editable: true } target || Pending is not null) return;
        if (ReadControls() is not { } options)
        {
            DisplayRotation.Focus();
            throw new ArgumentException("请输入整数秒数（15 至 600）。");
        }
        var edit = ConsoleClient.BuildStudyDisplayEdit(_school.Id, _catalog, target.Type, target.Id, options, target.Independent);
        SchoolStudyReview preview;
        try { preview = await _client.PreviewSchoolStudyAsync(edit, _date, _lifetime.Token, _scope.ClassId); }
        catch (ConsoleApiException error) when (NeedsNewPreview(error))
        {
            if (!_closed) await RefreshStalePreviewAsync();
            return;
        }
        if (_closed) return;
        _edit = edit;
        _review = preview;
        _draftBeforeReview = options;
        DisplayImpacts.ItemsSource = preview.Items.Select(row => new StudyDisplayLine(row.Name, row.Changed ?
            $"{Summary(row.Before)}\n保存后 · {Summary(row.Effective)}" :
            $"保持 · {SchoolStudyView.SourceText(row.Effective.Source, row.LegacyNoiseAfter)}")).ToArray();
        DisplayImpactPanel.IsExpanded = true;
        SetDisplay(preview.Display);
        _showPreview = true;
        Arrange();
        DisplaySettingsScroll.Offset = default;
        DisplayPreviewScroll.Offset = default;
        Notice($"将改变 {preview.ChangedClasses} 班，共核对 {preview.TotalClasses} 班。请确认作用范围和实际来源。");
    });

    private string Summary(StudyImpactPolicy policy)
    {
        var source = SchoolStudyView.SourceText(policy.Source);
        if (policy.Settings is not { } settings) return source;
        var h = settings.GetProperty("homework");
        var style = settings.GetProperty("presentation").GetProperty("noiseDisplay").GetString();
        var homework = !h.GetProperty("enabled").GetBoolean() ? "作业关闭" : h.GetProperty("sourceMode").GetString() == "OwnClass" ? "各班本班作业" :
            string.Join("、", h.GetProperty("sourceClassIds").EnumerateArray().Select(id => _catalog.Classes
                .FirstOrDefault(room => room.Id == id.GetString())?.Name ?? "已不可用来源"));
        return $"{source} · {NoiseStyles.FirstOrDefault(row => row.Id == style)?.Label ?? "噪音样式待核对"} · {homework} · 每页 {h.GetProperty("rotationSeconds").GetInt32()} 秒";
    }

    private async void SaveClicked(object? sender, RoutedEventArgs args)
    {
        if (_closed || _scopeLost || _catalogStale || _busy || Pending is not null || Selected is not { } target ||
            _edit is not { } edit || _review is not { } preview ||
            _draftBeforeReview is not { } draft || ReadControls() is not { } current || !draft.SameSettings(current)) return;
        var operation = new Operation(edit, preview, target, Guid.NewGuid());
        Operations[OperationKey] = operation;
        await RunAsync(() => SubmitAsync(operation));
    }

    private async Task SubmitAsync(Operation operation)
    {
        _checkedMissing = false;
        int revision;
        try
        {
            _sending = true;
            Render();
            try { revision = await _client.SaveSchoolStudyAsync(operation.Edit, operation.Preview, operation.Id, _lifetime.Token); }
            finally { _sending = false; if (!_closed) Render(); }
        }
        catch (ConsoleApiException error) when (error.StatusCode is 0 or 408 or >= 500)
        {
            if (_closed) return;
            Notice("保存结果待核对，正在读取本账号回执。");
            await VerifyAsync(operation);
            return;
        }
        catch (ConsoleApiException error)
        {
            if (_closed) return;
            Operations.Remove(OperationKey);
            _review = null; _edit = null;
            if (NeedsNewPreview(error)) await RefreshStalePreviewAsync();
            else throw;
            return;
        }
        if (!_closed) await ConfirmedAsync(operation, revision);
    }

    private static bool NeedsNewPreview(ConsoleApiException error) => error.Code is "STUDY_PREVIEW_CHANGED" or
        "STUDY_SETTING_VERSION_CONFLICT" or "STUDY_SOURCE_UNAVAILABLE" or "STUDY_DISPLAY_BASE_CHANGED" or "STUDY_DISPLAY_INHERITANCE_CHANGED";

    private async Task RefreshStalePreviewAsync()
    {
        var previous = _original;
        await ReloadAsync();
        if (_closed) return;
        _showPreview = false;
        Arrange();
        string source = "学校设置或来源已变化。";
        if (Selected is { Independent: true } && !_original.SameSources(previous))
        {
            var sources = _original.SourceClassIds.Select(id => _catalog.Classes.FirstOrDefault(room => room.Id == id)?.Name ?? "不可用班级");
            var names = _original.SourceMode == "OwnClass" ? "各班自己的作业" :
                string.Join("、", sources.Take(3)) + (_original.SourceClassIds.Length > 3 ? $"等 {_original.SourceClassIds.Length} 班" : "");
            source = $"年级当前来源为{names}。";
        }
        Notice($"本次未保存。{source}已保留你改过的字段，请重新预览。");
    }

    private async Task VerifyAsync(Operation operation)
    {
        int? revision = await _client.ReadSchoolStudySaveAsync(operation.Edit, operation.Preview, operation.Id, _lifetime.Token);
        if (_closed) return;
        if (revision is { } saved)
        {
            await ConfirmedAsync(operation, saved);
            return;
        }
        _checkedMissing = true;
        Notice("暂未找到本账号的回执。可再次核对，或由服务器按原编号和原预览重新检查。");
    }

    private async Task ConfirmedAsync(Operation operation, int revision)
    {
        Operations.Remove(OperationKey);
        _checkedMissing = false;
        var saved = new ConfirmedSave(operation.Target, operation.Id, revision);
        _confirmedSave = saved;
        _catalogStale = true;
        Published = true;
        _review = null; _edit = null; _draftBeforeReview = null;
        _savedDisplay = null;
        SetDisplay(null);
        DisplayScreenRows.ItemsSource = null;
        if (DisplayScopeChoice.Items.OfType<Target>().Any(target => target.Type == saved.Target.Type && target.Id == saved.Target.Id))
        {
            var edit = operation.Edit;
            var options = StudyDisplayOptions.Read(new(edit.TargetType, edit.TargetId, revision, edit.Policy));
            BindTargets(saved.Target, options);
            _original = options;
        }
        Notice("正在重新读取学校当前设置。");
        Render();
        await RefreshAfterConfirmedSaveAsync(saved);
    }

    private async Task RefreshAfterConfirmedSaveAsync(ConfirmedSave saved)
    {
        SchoolStudyCatalog current;
        try { current = await _client.ReadSchoolStudyAsync(_school.Id, _lifetime.Token); }
        catch (ConsoleApiException error) when (!IsDisplayScopeLost(error))
        {
            if (!_closed) Notice($"目录未能刷新，请重新读取后再编辑。{error.Message}");
            return;
        }
        if (_closed) return;
        var room = current.Classes.FirstOrDefault(row => row.Id == _scope.ClassId);
        if (current.TermId != _scope.TermId || room is null ||
            saved.Target.Type == "GRADE" && (room.GradeId != saved.Target.Id || current.Grades.All(row => row.Id != saved.Target.Id)))
            throw new ConsoleApiException(409, "本页的学期、班级或原办理年级已变化，请返回学校自习重新选择。", "TERM_NOT_ACTIVE");
        if (current.Policy(saved.Target.Type, saved.Target.Id) is not { } latest || latest.Revision < saved.Revision)
        {
            Notice("目录尚未读到本次保存的版本，请重新读取后再编辑。");
            return;
        }
        if (saved.Target.Type == "GRADE" && latest.Mode != "Override")
            throw new ConsoleApiException(409, "原办理年级的展示设置已不能继续编辑，请返回学校自习重新选择。", "TERM_NOT_ACTIVE");
        _catalog = current;
        BindTargets(saved.Target);
        _catalogStale = false;
        Notice("已重新读取学校当前设置。教室应用请逐屏核对。");
        await ReadDisplayAsync();
        if (_closed) return;
        await ReadScreenEvidenceAsync();
    }

    private async void CheckReceipt(object? sender, RoutedEventArgs args)
    {
        if (Pending is { } operation) await RunAsync(() => VerifyAsync(operation));
    }
    private async void Retry(object? sender, RoutedEventArgs args)
    {
        if (_checkedMissing && Pending is { } operation) await RunAsync(() => SubmitAsync(operation));
    }

    private void SetDisplay(StudyDisplaySnapshot? display)
    {
        _display = display;
        _page = 0;
        _pages = display?.Items.SelectMany(item =>
        {
            var indexes = StringInfo.ParseCombiningCharacters(item.Content);
            int count = Math.Max(1, (indexes.Length + 819) / 820);
            return Enumerable.Range(0, count).Select(index =>
            {
                int begin = indexes.Length == 0 ? 0 : indexes[index * 820];
                int end = (index + 1) * 820 < indexes.Length ? indexes[(index + 1) * 820] : item.Content.Length;
                return new DisplayPage(item, item.Content[begin..end], index + 1, count);
            });
        }).ToArray() ?? [];
        DisplayPreviewContext.Text = display is null ? "学校当天的作业待核对" :
            $"{(_review is null ? "学校当前设置" : "保存后的预览")} · {SchoolStudyView.SourceText(display.Source)}";
        DisplayHomeworkState.Text = display?.State switch
        {
            "Available" => $"{display.Items.Length} 项已发布作业 · 每页 {display.Homework?.RotationSeconds} 秒",
            "Off" => "当天作业展示已关闭",
            "NoPolicy" => "此班暂无生效的学校自习展示策略",
            "Empty" => "当天暂无可展示的已发布作业",
            "Unavailable" => "作业暂不可读取，请核对来源或稍后刷新",
            _ => "作业读取状态待核对"
        };
        DisplayExpandedSources.IsVisible = display?.Sources.Length > 0;
        DisplaySourceLabels.Text = display is null ? "" : string.Join("\n", display.Sources.Select(row =>
            $"{(row.Type == "COURSE_GROUP" ? "走班" : "行政班")} · {row.Name} {row.Code}" +
            (row.SubjectName is { } subject ? $" · {subject}" : "")));
        RenderSample();
        RenderPage();
    }

    private void RenderPage()
    {
        AssignmentCard.IsVisible = _pages.Length > 0;
        DisplayPaging.IsVisible = _pages.Length > 1;
        DisplayPrevious.IsEnabled = _page > 0;
        DisplayNext.IsEnabled = _page + 1 < _pages.Length;
        DisplayPageNumber.Text = _pages.Length > 0 ? $"内容预览第 {_page + 1}/{_pages.Length} 段" : null;
        var page = _pages.Length == 0 ? null : _pages[_page];
        DisplayAssignmentTitle.Text = page is null ? "" : $"{page.Item.Subject}　{page.Item.Title}" +
            (page.Parts > 1 ? $"（{page.Part}/{page.Parts}）" : "");
        DisplayAssignmentText.Text = page?.Body;
        DisplayAssignmentSources.Text = page is null ? "" : string.Join(" · ", page.Item.Sources.Select(row => row.Name));
    }
    private void PreviousPage(object? sender, RoutedEventArgs args) => TurnPage(-1);
    private void NextPage(object? sender, RoutedEventArgs args) => TurnPage(1);

    private void TurnPage(int direction)
    {
        int next = _page + direction;
        if (next < 0 || next >= _pages.Length) return;
        _page = next;
        RenderPage();
        Dispatcher.UIThread.Post(() =>
        {
            if (!_closed) DisplayAssignmentText.BringIntoView(new Rect(0, 0, 1, Math.Min(65, DisplayAssignmentText.Bounds.Height)));
        }, DispatcherPriority.Loaded);
    }
    private void ToggleSignal(object? sender, RoutedEventArgs args) { _sampleSignal = !_sampleSignal; RenderSample(); }

    private void RenderSample()
    {
        string? style = (_display?.Presentation?.NoiseDisplay ?? (DisplayNoiseStyle.SelectedItem as Choice)?.Id);
        bool estimated = _catalog?.BasePolicy("CLASS", _scope.ClassId)?.Monitoring.Estimated == true;
        DisplayNoiseSample.Text = !_sampleSignal ? "样例 · 暂无有效噪音信号" : style != "StatusDbfs" ? "样例 · 安静" :
            estimated ? "样例 · 安静 · 42 dB(A)（按本机参考值校准时）" : "样例 · 安静 · −57 dBFS";
        DisplaySampleTrend.IsVisible = _sampleSignal && style == "StatusTrend";
        DisplayToggleSignal.Content = _sampleSignal ? "试看无信号" : "恢复示例信号";
    }

    private async void RefreshScreens(object? sender, RoutedEventArgs args) => await RunAsync(async () =>
    {
        _showPreview = true;
        Arrange();
        await ReadScreenEvidenceAsync();
        Dispatcher.UIThread.Post(() =>
        {
            if (!_closed && DisplayScreenRows.IsEffectivelyVisible)
                DisplayScreenRows.BringIntoView(new Rect(0, 0, 1, Math.Min(DisplayScreenRows.Bounds.Height, DisplayPreviewScroll.Viewport.Height)));
        }, DispatcherPriority.Loaded);
    });
    private async Task ReadScreenEvidenceAsync()
    {
        DisplayDevicePanel.IsExpanded = true;
        DisplayScreenRows.ItemsSource = new StudyDisplayLine[] { new("正在核对本班绑定", "") };
        try
        {
            var metadata = await _client.ReadSchoolSeatingAsync(_scope, _lifetime.Token);
            if (_closed) return;
            var lines = await Task.WhenAll(metadata.Bindings.Select(ReadBindingAsync));
            if (!_closed) DisplayScreenRows.ItemsSource = lines.Length > 0 ? lines : [new("本班暂无已登记的大屏", "")];
        }
        catch (ConsoleApiException error) when (!IsDisplayScopeLost(error))
        {
            if (!_closed) DisplayScreenRows.ItemsSource = new StudyDisplayLine[]
                { new("本班大屏待核对", error.Message) };
        }
    }

    private async Task<StudyDisplayLine> ReadBindingAsync(StudySeatingBinding binding)
    {
        string school = $"绑定编号 {binding.BindingId}\n";
        if (binding.DeviceId is not { } device) return new(binding.Name, school + "无有效教室终端。应用与窗口状态待核对。");
        try
        {
            var receipt = await _client.ReadStudyReceiptAsync(_scope, device, _lifetime.Token);
            var seen = receipt.ReceivedAt?.ToOffset(TimeSpan.FromHours(8)).ToString("M/d HH:mm:ss");
            bool applied = receipt.ObservationFresh && receipt.ConfigurationApplied && receipt.Observation?.Version == receipt.Current.Version;
            var application = applied ? $"设备已应用当前配置 · {seen}" : "设备应用待核对" + (seen is null ? "" : $" · 最近策略回执 {seen}");
            var window = receipt.VisibleWindowAgeMs is { } visibleAge
                ? $"近期观测到自习窗口可见 · {DateTimeOffset.UtcNow.ToOffset(TimeSpan.FromHours(8)):M/d HH:mm:ss}，约 {Math.Ceiling(visibleAge / 1000)} 秒前"
                : "窗口可见性待核对";
            return new(binding.Name, school + application + "\n" + window, binding);
        }
        catch (ConsoleApiException error) when (!IsDisplayScopeLost(error))
        {
            return new(binding.Name, school + "暂未读取本屏当前回执，应用与窗口状态待核对。", binding);
        }
    }

    private async void OpenFieldAction(object? sender, RoutedEventArgs args)
    {
        if (_closed || _busy || _fieldAction is not null || sender is not Button { DataContext: StudyDisplayLine selected } anchor ||
            selected.Registration is not { DeviceId: { } device } binding) return;
        string classroom = _catalog.Classes.First(row => row.Id == _scope.ClassId).Name;
        if (TopLevel.GetTopLevel(this) is not MainWindow owner) return;
        var window = new DeviceFieldActionView(_client, new(_scope.SchoolId, _scope.TermId, _scope.ClassId, binding.BindingId, device),
            _school.Name, classroom, binding.Name, device) { SessionExpired = error => owner.HandleStudyEvidenceError(error, _client, _school.Id) };
        _fieldAction = window;
        try { await owner.ShowDeviceFieldActionAsync(window); }
        finally { if (_fieldAction == window) _fieldAction = null; }
        if (_closed) return;
        if (window.Revoked) await RunAsync(ReadScreenEvidenceAsync);
        if (!_closed)
        {
            var control = anchor.IsEffectivelyVisible ? anchor : DisplayRefreshScreens;
            control.BringIntoView();
            control.Focus();
        }
    }
}
