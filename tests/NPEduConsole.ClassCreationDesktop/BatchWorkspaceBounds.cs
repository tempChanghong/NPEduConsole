using Avalonia;
using Avalonia.Controls;
using NPEduConsole.App;

internal static partial class Program
{
    private static bool FitsBatchWindow(Window window, Control control)
    {
        if (!control.IsEffectivelyVisible || control.Bounds.Width <= 0 || control.Bounds.Height <= 0 ||
            control.TranslatePoint(default, window) is not { } origin) return false;
        var size = window.ClientSize;
        return origin.X >= -1 && origin.Y >= -1 &&
            origin.X + control.Bounds.Width <= size.Width + 1 && origin.Y + control.Bounds.Height <= size.Height + 1;
    }
}
