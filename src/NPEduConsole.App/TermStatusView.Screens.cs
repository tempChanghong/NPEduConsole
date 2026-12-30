using Avalonia.Controls;
using Avalonia.Interactivity;
using Avalonia.Threading;
using NPEduConsole.Core;

namespace NPEduConsole.App;

public sealed partial class TermStatusView
{
    private bool CurrentActivation => _result is { IsCurrentRound: true, Receipt.Operation: "ACTIVATE" } result &&
        result.ActiveTerm?.Id == result.Receipt.Term.Id;

    private static bool NeedsPlacement(TermStatusScreen row) =>
        row is { PlacementNeeded: true, IntentionallyRetained: false, Placement: null, Status: "RETAINED_ORIGINAL" } &&
        row.FromClass is { } original && row.Live?.ClassId == original.Id;

    private string? CurrentClass(TermStatusScreen row)
    {
        if (row.IntentionallyRetained || row.Live is not { } live || live.TermId != _result?.Receipt.Term.Id ||
            live.State == "TERM_INACTIVE") return null;
        string? target = row.Placement switch
        {
            { BindingConfirmed: true } placed => placed.TargetClass.Id,
            null when !row.PlacementNeeded => row.Rebound ? row.TargetClass?.Id : row.FromClass?.Id,
            _ => null
        };
        return target == live.ClassId ? target : null;
    }

    private bool CanOpen(TermStatusScreen row) => _receiptVerified && CurrentActivation &&
        (NeedsPlacement(row) && OpenPlacement is not null || CurrentClass(row) is not null);

    private TermStatusScreen? NextScreen()
    {
        if (!CurrentActivation || _result is not { } result) return null;
        var rows = result.Screens;
        int index = Array.FindIndex(rows, row => row.BindingId == StatusScreens.SelectedBindingId);
        for (int i = 1; i <= rows.Length; i++)
        {
            int next = (index + i) % rows.Length;
            if (next != index && NeedsPlacement(rows[next])) return rows[next];
        }
        return null;
    }

    private void FilterChanged(object? sender, RoutedEventArgs args)
    {
        if (StatusPendingOnly.IsChecked == true && SelectedScreen is { } row && !NeedsPlacement(row))
            StatusScreens.SelectBinding(null);
        RenderScreens();
        RenderControls();
    }

    private void NextClicked(object? sender, RoutedEventArgs args)
    {
        if (_busy || !_receiptVerified || NextScreen() is not { } next) return;
        StatusScreens.SelectBinding(next.BindingId);
        RenderScreens();
        FocusScreen();
    }

    private void FocusScreen() => Dispatcher.UIThread.Post(() =>
    {
        if (!_closed && IsEffectivelyVisible && SelectedScreen is not null) StatusScreens.FocusSelected();
    }, DispatcherPriority.Loaded);

    private void RenderScreens()
    {
        bool receipt = _result is not null;
        var rows = _result?.Screens ?? _preview?.Screens ?? [];
        StatusScreensCard.IsVisible = _preview is not null || receipt;
        Grid.SetRow(StatusDetails, receipt ? 1 : 0);
        Grid.SetRow(StatusScreensCard, receipt ? 0 : 1);
        StatusScreensTitle.Text = receipt ? "大屏安排" : "逐台大屏影响";
        StatusQueue.IsVisible = CurrentActivation && rows.Length > 0;
        bool filtered = StatusQueue.IsVisible && StatusPendingOnly.IsChecked == true;
        int remaining = rows.Count(NeedsPlacement);
        int placed = rows.Count(row => row.PlacementNeeded && row.Placement?.BindingConfirmed == true);
        StatusScreenSummary.Text = $"共 {rows.Length} 台 · {(receipt ? "已改绑" : "拟改绑")} {rows.Count(row => row.Rebound)} 台" +
            (CurrentActivation ? $" · 后续已安排 {placed} 台 · 待安排 {remaining} 台" : "");
        // Keep the just-reviewed row until the user moves on, even if it left the queue.
        string? keep = StatusScreens.SelectedBindingId;
        if (filtered && SelectedScreen is { } selected && !NeedsPlacement(selected))
            StatusScreenSummary.Text += " · 已保留刚核对的大屏";
        var lines = rows.Where(row => !filtered || NeedsPlacement(row) || row.BindingId == keep)
            .Select(row => new TermStatusScreenLine(row.BindingId, row.Name,
                row.FromClass is { } from ? $"{from.TermName} · {from.Name}（{from.Code}）" : "原班待核对",
                row.TargetClass is { } target && row.Rebound ? $"{target.Name}（{target.Code}）" :
                row.FromClass is null ? "待核对" : "保留原班",
                DescribeImpact(row, _result?.IsCurrentRound))).ToArray();
        StatusQueueEmpty.IsVisible = filtered && lines.Length == 0;
        StatusScreens.IsVisible = !StatusQueueEmpty.IsVisible;
        StatusScreens.SetRows(lines);
    }
}
