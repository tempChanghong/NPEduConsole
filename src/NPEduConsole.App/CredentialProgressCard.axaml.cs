using System.Globalization;
using Avalonia.Controls;
using Avalonia.Controls.Shapes;
using Avalonia.Input;
using Avalonia.Input.Platform;
using Avalonia.Interactivity;
using Avalonia.Layout;
using Avalonia.Threading;
using NPEduConsole.Core;

namespace NPEduConsole.App;

public sealed partial class CredentialProgressCard : UserControl
{
    private const double NarrowBreakpoint = 400;
    private Guid? _expectedRequestId;
    private Guid? _displayedRequestId;
    private bool _busy;
    private bool _suppressInputChange;
    private bool _clearedByUserEdit;

    public CredentialProgressCard()
    {
        InitializeComponent();
        SizeChanged += CardSizeChanged;
    }

    internal event Action<Guid>? LookupRequested;

    internal void Reveal() => ProgressExpander.IsExpanded = true;

    internal void Open(Guid id)
    {
        ProgressExpander.IsExpanded = true;
        _clearedByUserEdit = false;
        _expectedRequestId = id == Guid.Empty ? null : id;
        SetInputText(id == Guid.Empty ? string.Empty : id.ToString("D"));
        ClearResultAndProblem();
    }

    internal void SetBusy(bool busy)
    {
        _busy = busy;
        LookupButton.IsEnabled = !busy;
        LookupButton.Content = busy ? "查询中…" : "查原申请";
        BusyNotice.IsVisible = busy;
    }

    internal void ShowProgress(CredentialProgress result)
    {
        if (result is null) return;
        if (!AcceptsResultFor(result.RequestId)) return;

        SetBusy(false);
        _clearedByUserEdit = false;
        _expectedRequestId = result.RequestId;
        _displayedRequestId = result.RequestId;
        if (string.IsNullOrWhiteSpace(RequestIdInput.Text))
            SetInputText(result.RequestId.ToString("D"));

        ProgressExpander.IsExpanded = true;
        HideProblem();

        ResultRequestIdText.Text = result.RequestId.ToString("D");
        CopyRequestIdButton.Content = "复制编号";
        ResultScopeText.Text = FormatScope(result);

        ScreenRowsPanel.Children.Clear();
        var screens = result.Screens;
        if (!result.HasSnapshot)
        {
            ResultSummaryText.Text = "旧回执未记录原范围屏快照";
            ScreensEmptyNote.Text = "该申请为旧回执，未保存发起时的原范围大屏清单，无法逐屏统计确认数量；请从当前目录核对。";
            ScreensEmptyNote.IsVisible = true;
            ScreensScroll.IsVisible = false;
        }
        else if (screens is null || screens.Count == 0)
        {
            ResultSummaryText.Text = "原批次无待核对大屏";
            ScreensEmptyNote.Text = "原申请快照中未包含可逐屏核对的大屏；若之后有新入班或新增大屏，请从当前目录核对。";
            ScreensEmptyNote.IsVisible = true;
            ScreensScroll.IsVisible = false;
        }
        else
        {
            ResultSummaryText.Text = FormatSummary(screens);
            ScreensEmptyNote.IsVisible = false;
            foreach (var screen in screens)
            {
                if (screen is not null)
                    ScreenRowsPanel.Children.Add(BuildScreenRow(screen));
            }
            ScreensScroll.IsVisible = ScreenRowsPanel.Children.Count > 0;
        }

        ResultSection.IsVisible = true;
        LookupHint.IsVisible = LookupInputGrid.IsVisible = false;
        Dispatcher.UIThread.Post(() =>
        {
            if (_displayedRequestId == result.RequestId) ResultSection.BringIntoView();
        }, DispatcherPriority.Background);
    }

    internal void ShowProblem(Guid requestId, string message)
    {
        if (_expectedRequestId != requestId) return;

        SetBusy(false);
        ProgressExpander.IsExpanded = true;
        ClearResultDisplay();
        DisplayProblem(string.IsNullOrWhiteSpace(message) ? "暂时无法读取该原申请的逐屏核对结果。" : message.Trim());
    }

    private bool AcceptsResultFor(Guid requestId)
    {
        if (_expectedRequestId is { } expected)
            return expected == requestId;

        if (_clearedByUserEdit)
            return false;

        var raw = RequestIdInput.Text?.Trim();
        if (string.IsNullOrEmpty(raw))
            return true;

        return Guid.TryParse(raw, out var typed) && typed == requestId;
    }

    private void RequestIdInputChanged(object? sender, TextChangedEventArgs args)
    {
        if (_suppressInputChange ||
            Guid.TryParse(RequestIdInput.Text?.Trim(), out var typed) && typed == _expectedRequestId) return;

        _expectedRequestId = null;
        _clearedByUserEdit = true;
        ClearResultAndProblem();
    }

    private void RequestIdInputKeyDown(object? sender, KeyEventArgs args)
    {
        if (args.Key != Key.Enter) return;
        args.Handled = true;
        TriggerLookup();
    }

    private void LookupClicked(object? sender, RoutedEventArgs args) => TriggerLookup();

    private void EditRequestClicked(object? sender, RoutedEventArgs args)
    {
        if (_busy) return;
        ClearResultAndProblem();
        RequestIdInput.Focus();
        RequestIdInput.SelectAll();
    }

    private void TriggerLookup()
    {
        if (_busy) return;

        var raw = RequestIdInput.Text?.Trim();
        if (!Guid.TryParse(raw, out var requestId) || requestId == Guid.Empty)
        {
            _expectedRequestId = null;
            ClearResultDisplay();
            DisplayProblem("请输入或粘贴有效的原申请编号（UUID）。");
            return;
        }

        _clearedByUserEdit = false;
        _expectedRequestId = requestId;
        ClearResultAndProblem();
        LookupRequested?.Invoke(requestId);
    }

    private async void CopyRequestIdClicked(object? sender, RoutedEventArgs args)
    {
        if (_displayedRequestId is not { } id) return;
        if (TopLevel.GetTopLevel(this)?.Clipboard is not { } clipboard) return;

        try
        {
            await clipboard.SetTextAsync(id.ToString("D"));
            if (_displayedRequestId == id)
                CopyRequestIdButton.Content = "已复制";
        }
        catch
        {
            // Ignore clipboard errors; the SelectableTextBlock remains selectable for manual copy.
        }
    }

    private void CardSizeChanged(object? sender, SizeChangedEventArgs args)
    {
        bool narrow = args.NewSize.Width > 0 && args.NewSize.Width < NarrowBreakpoint;
        Grid.SetColumnSpan(RequestIdInput, narrow ? 2 : 1);
        Grid.SetRow(LookupButton, narrow ? 1 : 0);
        Grid.SetColumn(LookupButton, narrow ? 0 : 1);
        LookupButton.HorizontalAlignment = narrow ? HorizontalAlignment.Left : HorizontalAlignment.Right;
    }

    private void SetInputText(string text)
    {
        _suppressInputChange = true;
        try
        {
            RequestIdInput.Text = text;
        }
        finally
        {
            _suppressInputChange = false;
        }
    }

    private void ClearResultAndProblem()
    {
        ClearResultDisplay();
        HideProblem();
    }

    private void ClearResultDisplay()
    {
        _displayedRequestId = null;
        ResultSection.IsVisible = false;
        LookupHint.IsVisible = LookupInputGrid.IsVisible = true;
        ResultRequestIdText.Text = string.Empty;
        ResultScopeText.Text = string.Empty;
        ResultSummaryText.Text = string.Empty;
        CopyRequestIdButton.Content = "复制编号";
        ScreensEmptyNote.Text = string.Empty;
        ScreensEmptyNote.IsVisible = false;
        ScreensScroll.IsVisible = false;
        ScreenRowsPanel.Children.Clear();
    }

    private void DisplayProblem(string message)
    {
        ProblemText.Text = message;
        ProblemBanner.IsVisible = true;
    }

    private void HideProblem()
    {
        ProblemBanner.IsVisible = false;
        ProblemText.Text = string.Empty;
    }

    private static string FormatScope(CredentialProgress result)
    {
        var kindLabel = FormatScopeKind(result.ScopeKind);
        var scopeId = (result.ScopeName ?? result.ScopeId).Trim();
        var scopePart = (string.IsNullOrEmpty(kindLabel), string.IsNullOrEmpty(scopeId)) switch
        {
            (false, false) => $"{kindLabel} · {scopeId}",
            (false, true) => kindLabel,
            (true, false) => scopeId!,
            _ => "未提供"
        };
        var operation = result.Kind == "ROTATE_PASSWORD" ? "班级口令轮换" : "U 盘挂失";
        return $"{operation} · 原范围 {scopePart} · 版本 {result.Revision}";
    }

    private static string FormatScopeKind(string? scopeKind)
    {
        var value = scopeKind?.Trim();
        if (string.IsNullOrEmpty(value)) return string.Empty;
        return value.ToUpperInvariant() switch
        {
            "SCHOOL" => "全校",
            "GRADE" => "年级",
            "CLASS" => "班级",
            "CLASSROOM" => "班级",
            "BINDING" => "单屏",
            "SCREEN" => "单屏",
            _ => value
        };
    }

    private static string FormatSummary(IReadOnlyList<CredentialProgressScreen> screens)
    {
        int total = 0, applied = 0, error = 0, superseded = 0, rebound = 0, pending = 0;
        foreach (var screen in screens)
        {
            if (screen is null) continue;
            total++;
            switch (NormalizeStatus(screen.Status))
            {
                case "APPLIED": applied++; break;
                case "ERROR": error++; break;
                case "SUPERSEDED": superseded++; break;
                case "REBOUND": rebound++; break;
                default: pending++; break;
            }
        }

        if (total == 0) return "原批次无待核对大屏";

        var parts = new List<string>(5) { $"原批次已确认 {applied} / {total} 屏" };
        if (error > 0) parts.Add($"设备已报错 {error} 屏");
        if (superseded > 0) parts.Add($"已由更新批次覆盖 {superseded} 屏");
        if (rebound > 0) parts.Add($"原范围或绑定已变化 {rebound} 屏");
        if (pending > 0) parts.Add($"暂缺确认 {pending} 屏");
        return string.Join(" · ", parts);
    }

    private static Border BuildScreenRow(CredentialProgressScreen screen)
    {
        var normalized = NormalizeStatus(screen.Status);
        var (statusLabel, dotClass, textClass, timePrefix) = DescribeStatus(normalized, screen.Status);

        var rowFlow = new WrapPanel
        {
            ItemSpacing = 8,
            LineSpacing = 3
        };

        var screenTitle = new TextBlock
        {
            Text = FormatScreenTitle(screen.ClassName, screen.BindingName),
            TextWrapping = Avalonia.Media.TextWrapping.Wrap,
            VerticalAlignment = VerticalAlignment.Center
        };
        screenTitle.Classes.Add("label");
        rowFlow.Children.Add(screenTitle);

        var statusGroup = new StackPanel
        {
            Orientation = Orientation.Horizontal,
            Spacing = 5,
            VerticalAlignment = VerticalAlignment.Center
        };
        var dot = new Ellipse();
        dot.Classes.Add("progress-dot");
        dot.Classes.Add(dotClass);
        statusGroup.Children.Add(dot);

        var statusText = new TextBlock { Text = statusLabel };
        statusText.Classes.Add("progress-status");
        statusText.Classes.Add(textClass);
        statusGroup.Children.Add(statusText);
        rowFlow.Children.Add(statusGroup);

        if (screen.ObservedAt is { } observedAt)
        {
            var timeText = new TextBlock
            {
                Text = $"{timePrefix} {FormatTime(observedAt)}",
                FontSize = 12,
                TextWrapping = Avalonia.Media.TextWrapping.Wrap,
                VerticalAlignment = VerticalAlignment.Center
            };
            timeText.Classes.Add("muted");
            rowFlow.Children.Add(timeText);
        }

        var border = new Border { Child = rowFlow };
        border.Classes.Add("progress-row");
        return border;
    }

    private static string FormatScreenTitle(string? className, string? bindingName)
    {
        var cls = className?.Trim();
        var binding = bindingName?.Trim();
        return (string.IsNullOrEmpty(cls), string.IsNullOrEmpty(binding)) switch
        {
            (false, false) => $"{cls} · {binding}",
            (false, true) => cls!,
            (true, false) => binding!,
            _ => "未命名大屏"
        };
    }

    private static string NormalizeStatus(string? status) =>
        status?.Trim().ToUpperInvariant() ?? string.Empty;

    private static (string Label, string DotClass, string TextClass, string TimePrefix) DescribeStatus(
        string normalized, string? rawStatus) => normalized switch
    {
        "APPLIED" => ("已生效", "applied", "applied", "回执"),
        "ERROR" => ("设备已报错", "error", "error", "报错回执"),
        "SUPERSEDED" => ("已应用后续版本", "muted", "muted", "记录"),
        "WAITING" => ("待同步或缺新回执", "pending", "warning", "最近观测"),
        "REBOUND" => ("原范围或绑定已变化", "attention", "warning", "记录"),
        "UNPAIRED" => ("发起时未配对", "muted", "muted", "记录"),
        _ => (string.IsNullOrWhiteSpace(rawStatus) ? "状态未知（暂缺证据）" : $"{rawStatus.Trim()}（暂缺证据）",
              "muted", "muted", "记录")
    };

    private static string FormatTime(DateTimeOffset value) =>
        value.ToLocalTime().ToString("yyyy-MM-dd HH:mm:ss", CultureInfo.InvariantCulture);
}
