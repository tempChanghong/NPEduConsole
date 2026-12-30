using Avalonia;
using Avalonia.Controls;
using Avalonia.Media;
using Avalonia.Media.Immutable;
using Avalonia.Platform;
using Avalonia.Styling;
using Avalonia.Threading;
using System.Runtime.InteropServices;

namespace NPEduConsole.App;

public static class ConsoleHighContrast
{
    public static ThemeVariant Light { get; } = new("ConsoleContrastLight", ThemeVariant.Light);
    public static ThemeVariant Dark { get; } = new("ConsoleContrastDark", ThemeVariant.Dark);

    internal static void FollowPlatform(Application app)
    {
        var themes = app.Resources.ThemeDictionaries;
        themes[Light] = Palette(Colors.White, Colors.Black, Colors.Navy, Colors.White);
        themes[Dark] = Palette(Colors.Black, Colors.White, Colors.Yellow, Colors.Black);
        if (app.PlatformSettings is not { } settings) return;

        var standardTheme = app.RequestedThemeVariant;
        Apply(settings.GetColorValues());
        settings.ColorValuesChanged += (_, _) =>
        {
            // Read the current preference on the UI thread, including changes to the active contrast palette.
            if (Dispatcher.UIThread.CheckAccess()) Apply(settings.GetColorValues());
            else Dispatcher.UIThread.Post(() => Apply(settings.GetColorValues()));
        };

        void Apply(PlatformColorValues values)
        {
            if (values.ContrastPreference != ColorContrastPreference.High)
            {
                if (app.RequestedThemeVariant == Light || app.RequestedThemeVariant == Dark)
                    app.RequestedThemeVariant = standardTheme;
                return;
            }

            if (app.RequestedThemeVariant != Light && app.RequestedThemeVariant != Dark)
                standardTheme = app.RequestedThemeVariant;
            var variant = values.ThemeVariant == PlatformThemeVariant.Dark ? Dark : Light;
            if (OperatingSystem.IsWindows())
            {
                var surface = SystemColor(5); // COLOR_WINDOW
                var ink = SystemColor(8); // COLOR_WINDOWTEXT
                variant = 0.299 * surface.R + 0.587 * surface.G + 0.114 * surface.B < 128 ? Dark : Light;
                // Updating the live dictionary also notifies controls when Windows changes
                // the highlight colors without switching between dark and light contrast.
                var target = (ResourceDictionary)themes[variant];
                foreach (var entry in Palette(surface, ink, SystemColor(13), SystemColor(14)))
                    target[entry.Key] = entry.Value;
            }
            app.RequestedThemeVariant = variant;
        }
    }

    private static ResourceDictionary Palette(Color surface, Color ink, Color selected, Color onSelected)
    {
        var result = new ResourceDictionary();
        Set(surface, "LoginCanvasBrush", "FrameBrush", "FieldBrush", "CanvasBrush", "SidebarBrush", "SurfaceBrush",
            "RaisedBrush", "ScrollRailBrush", "AccentTintBrush", "AccentSoftBrush", "OverviewBannerBrush",
            "ErrorTintBrush", "WarningTintBrush", "SuccessTintBrush");
        Set(ink, "FieldEdgeBrush", "CaptionButtonForeground", "InkBrush", "MutedBrush", "LineBrush", "ScrollGripBrush",
            "MarkRibbonBrush", "TeachingBrush", "EquipmentBrush", "AccentBrush", "AccentStrongBrush", "FocusBrush", "ErrorBrush", "WarningBrush", "SuccessBrush");
        Set(selected, "AccentButtonBackground", "AccentButtonBackgroundPointerOver", "AccentButtonBackgroundPressed");
        Set(onSelected, "AccentButtonForeground");
        ConsoleControlPalette.Bind(result);
        result["PickerShadow"] = default(BoxShadows);
        result["SelectionEdgeThickness"] = new Thickness(2);
        Set(selected, "SelectionEdgeBrush", "TabItemHeaderSelectedPipeFill");
        foreach (var state in new[] { "", "PointerOver", "Pressed" })
        {
            Set(selected, "TabItemHeaderBackgroundSelected" + state, "ComboBoxItemBackgroundSelected" + state);
            Set(onSelected, "TabItemHeaderForegroundSelected" + state, "ComboBoxItemForegroundSelected" + state);
        }
        return result;

        void Set(Color color, params string[] keys)
        {
            var brush = new ImmutableSolidColorBrush(color);
            foreach (var key in keys) result[key] = brush;
        }
    }

    private static Color SystemColor(int index)
    {
        var value = GetSysColor(index);
        return Color.FromRgb((byte)value, (byte)(value >> 8), (byte)(value >> 16));
    }

    [DllImport("user32.dll")]
    private static extern uint GetSysColor(int index);
}
