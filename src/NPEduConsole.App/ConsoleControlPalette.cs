using Avalonia;
using Avalonia.Controls;

namespace NPEduConsole.App;

/// <summary>Map Fluent template parts to the same brushes as the workspace, including system contrast palettes.</summary>
internal static class ConsoleControlPalette
{
    internal static void Bind(ResourceDictionary palette)
    {
        void Use(string source, params string[] targets)
        {
            var brush = palette[source];
            foreach (var key in targets) palette[key] = brush;
        }

        Use("SurfaceBrush", "ComboBoxDropDownBackground", "MenuFlyoutPresenterBackground", "FlyoutPresenterBackground",
            "ToolTipBackground", "CalendarViewBackground", "DatePickerFlyoutPresenterBackground",
            "ExpanderContentBackground", "ExpanderHeaderBackground", "TextControlBackgroundFocused");
        Use("LineBrush", "ComboBoxDropDownBorderBrush", "MenuFlyoutPresenterBorderBrush", "FlyoutBorderThemeBrush",
            "ToolTipBorderBrush", "CalendarViewBorderBrush", "DatePickerFlyoutPresenterBorderBrush",
            "ExpanderContentBorderBrush", "ExpanderHeaderBorderBrush");
        Use("FieldBrush", "ComboBoxBackground", "ComboBoxBackgroundUnfocused", "CalendarDatePickerBackground",
            "DatePickerButtonBackground", "TextControlBackground", "CheckBoxCheckBackgroundFillUnchecked", "RadioButtonOuterEllipseFill");
        Use("FieldEdgeBrush", "ComboBoxBorderBrush", "ComboBoxBackgroundBorderBrushUnfocused", "CalendarDatePickerBorderBrush",
            "DatePickerButtonBorderBrush", "TextControlBorderBrush", "CheckBoxCheckBackgroundStrokeUnchecked",
            "RadioButtonOuterEllipseStroke", "ToggleSwitchStrokeOff");
        Use("MutedBrush", "ComboBoxPlaceHolderForeground", "ComboBoxDropDownGlyphForeground", "TextControlPlaceholderForeground",
            "TabItemHeaderForegroundUnselected", "CalendarViewOutOfScopeForeground", "ToggleSwitchKnobFillOff");
        Use("InkBrush", "ToolTipForeground", "CalendarViewForeground", "CalendarViewCalendarItemForeground",
            "CalendarDatePickerForeground", "CalendarDatePickerCalendarGlyphForeground", "DatePickerButtonForeground",
            "TextControlForeground", "TextControlForegroundFocused", "ComboBoxForeground", "ComboBoxForegroundFocused",
            "ComboBoxDropDownGlyphForegroundFocused", "ExpanderChevronForeground", "ToggleSwitchContentForeground");
        Use("FocusBrush", "ComboBoxBackgroundBorderBrushFocused", "TextControlBorderBrushFocused",
            "CalendarViewSelectedBorderBrush", "CalendarViewHoverBorderBrush");
        Use("AccentBrush", "TabItemHeaderSelectedPipeFill", "ComboBoxBorderBrushPointerOver", "ComboBoxBorderBrushPressed",
            "CalendarViewSelectedHoverBorderBrush", "CalendarViewSelectedPressedBorderBrush");
        Use("AccentSoftBrush", "ComboBoxBackgroundPointerOver", "ComboBoxItemBackgroundPointerOver", "ButtonBackgroundPointerOver",
            "MenuFlyoutItemBackgroundPointerOver", "ExpanderHeaderBackgroundPointerOver", "TabItemHeaderBackgroundUnselectedPointerOver");
        Use("AccentTintBrush", "ComboBoxBackgroundPressed", "ComboBoxItemBackgroundPressed", "ButtonBackgroundPressed",
            "MenuFlyoutItemBackgroundPressed", "ExpanderHeaderBackgroundPressed", "TabItemHeaderBackgroundSelected",
            "TabItemHeaderBackgroundSelectedPointerOver", "TabItemHeaderBackgroundSelectedPressed");
        Use("RaisedBrush", "ButtonBackground");
        Use("AccentBrush", "SelectionEdgeBrush");
        palette["SelectionEdgeThickness"] = new Thickness(1);
        Use("LineBrush", "ButtonBorderBrush");
        foreach (var state in new[] { "", "PointerOver", "Pressed" })
        {
            Use("InkBrush", "ButtonForeground" + state, "ComboBoxItemForeground" + state, "MenuFlyoutItemForeground" + state,
                "ExpanderHeaderForeground" + state, "CheckBoxForegroundChecked" + state, "CheckBoxForegroundUnchecked" + state,
                "CheckBoxForegroundIndeterminate" + state, "RadioButtonForeground" + state);
            Use("AccentButtonBackground" + state, "AccentButtonBorderBrush" + state, "ToggleSwitchFillOn" + state,
                "CheckBoxCheckBackgroundFillChecked" + state, "CheckBoxCheckBackgroundFillIndeterminate" + state,
                "RadioButtonOuterEllipseCheckedFill" + state, "RadioButtonOuterEllipseCheckedStroke" + state,
                "ToggleButtonBackgroundChecked" + state);
            if (state.Length > 0) Use("AccentButtonForeground", "AccentButtonForeground" + state);
            Use("AccentButtonForeground", "CheckBoxCheckGlyphForegroundChecked" + state,
                "CheckBoxCheckGlyphForegroundIndeterminate" + state, "RadioButtonCheckGlyphFill" + state,
                "ToggleSwitchKnobFillOn" + state, "ToggleButtonForegroundChecked" + state);
            Use("AccentTintBrush", "ComboBoxItemBackgroundSelected" + state);
            Use("AccentStrongBrush", "ComboBoxItemForegroundSelected" + state, "TabItemHeaderForegroundSelected" + state);
            Use("AccentBrush", "ComboBoxItemBorderBrushSelected" + state);
        }
    }
}
