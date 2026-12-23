using Avalonia.Automation;
using Avalonia.Controls;
using Avalonia.Interactivity;

namespace NPEduConsole.App;

public sealed partial class TeacherAllocationView
{
    // The instance identifies one opening, even when the same action is reopened immediately.
    private sealed record InlineStep(Control Origin, Func<Task> Apply);
    private InlineStep? _inline;

    private void OpenInline(Control origin, string title, string description, string action, Func<Task> apply)
    {
        DismissInline(restoreFocus: false);
        _inline = new(origin, apply);
        AllocationInlineTitle.Text = title;
        AllocationInlineDescription.Text = description;
        AllocationInlineApply.Content = action;
        AllocationInlineApply.IsEnabled = true;
        AllocationInlineIssue.Text = null;
        AllocationBody.IsVisible = false;
        AllocationInline.IsVisible = true;
        AllocationInlineScroll.ScrollToHome();
        FocusLater(AllocationInlineCancel);
    }

    private void CancelInlineClicked(object? sender, RoutedEventArgs args) => DismissInline();

    private void DismissInline(bool restoreFocus = true)
    {
        if (_inline is not { } step) return;
        _inline = null;
        foreach (var input in AllocationInlineFields.Children.OfType<TextBox>()) input.Clear();
        AllocationInlineFields.Children.Clear();
        AllocationInlineTitle.Text = AllocationInlineDescription.Text = AllocationInlineIssue.Text = null;
        AutomationProperties.SetAutomationId(AllocationInlineApply, null);
        AllocationInline.IsVisible = false;
        AllocationBody.IsVisible = true;
        if (restoreFocus && !_closed) FocusLater(step.Origin);
    }

    private async void ApplyInlineClicked(object? sender, RoutedEventArgs args)
    {
        if (_closed || _inline is not { } step || !AllocationInlineApply.IsEffectivelyEnabled) return;
        AllocationInlineApply.IsEnabled = false;
        try { await step.Apply(); }
        finally
        {
            if (ReferenceEquals(_inline, step)) AllocationInlineApply.IsEnabled = true;
        }
    }
}
