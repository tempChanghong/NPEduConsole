using System.Runtime.InteropServices;
using System.Text.Json;
using Avalonia;
using Avalonia.Automation;
using Avalonia.Controls;
using Avalonia.Controls.ApplicationLifetimes;
using Avalonia.Media.Imaging;
using Avalonia.Styling;
using Avalonia.Threading;
using Avalonia.VisualTree;
using NPEduConsole.App;
using NPEduConsole.Core;

internal static partial class Program
{
    private static int CheckDeviceDirectoryLayout(string output)
    {
        if (!OperatingSystem.IsWindows()) throw new PlatformNotSupportedException("This check needs the Win32 desktop renderer.");
        Directory.CreateDirectory(output);
        string preference = Path.Combine(output, "layout-test-last-server.txt");
        using var finished = new CancellationTokenSource();
        var lifetime = new ClassicDesktopStyleApplicationLifetime { ShutdownMode = ShutdownMode.OnExplicitShutdown };
        AppBuilder.Configure(() => new ConsoleApplication { LastServerFile = preference }).UsePlatformDetect()
            .With(new Win32PlatformOptions { OverlayPopups = true }).SetupWithLifetime(lifetime);
        Application.Current!.RequestedThemeVariant = ThemeVariant.Dark;
        var viewportResults = new List<object>();
        string? failure = null;

        Dispatcher.UIThread.Post(async () =>
        {
            Window? window = null;
            try
            {
                var directory = new SchoolDeviceDirectoryView();
                window = new Window
                {
                    Content = directory, Width = 976, Height = 734, ShowActivated = false,
                    ShowInTaskbar = false, WindowDecorations = WindowDecorations.None
                };
                nint handle = window.TryGetPlatformHandle()?.Handle ?? 0;
                int cloak = 1;
                Check(handle != 0 && SetDirectoryWindowAttribute(handle, 13, in cloak, sizeof(int)) >= 0,
                    "Cloak the directory test window before showing it.");
                var readAt = new DateTimeOffset(2026, 12, 3, 21, 45, 0, TimeSpan.FromHours(8));
                var seats = new SchoolOverviewScreen[]
                {
                    new("class-1", "高二一班", "binding-front", "前排大屏", new("ONLINE", readAt), new("REPORTED", readAt.AddDays(-37))),
                    new("class-1", "高二一班", "binding-rear", "后排待接入", new("ONLINE", readAt), new("AWAITING_PAIRING", null), NativeScreenLoginAt: readAt),
                    new("class-2", "高二二班", "binding-2", "教室大屏", new("OFFLINE", readAt.AddHours(-3)), new("REPORTED", readAt)),
                    new("class-3", "高二三班", "binding-3", "教室大屏", new("AWAITING_LOGIN", null), new("AWAITING_PAIRING", null)),
                    new("class-4", "高二四班", "binding-4", "教室大屏", new("DEGRADED", readAt), new("REPAIR_REQUIRED", readAt.AddDays(-3))),
                    new("class-5", "高二五班", "binding-5", "教室大屏", new("ONLINE", readAt), new("AWAITING_REPORT", null))
                };
                Check(seats[0].LoginEvidence == new SchoolScreenObservation("UNKNOWN", null) &&
                    seats[1].LoginEvidence == new SchoolScreenObservation("LOGIN_RECORDED", readAt),
                    "older KV browser activity never substitutes for a Banjian login");
                Check((seats[1] with { Banjian = new("FUTURE", readAt) }).LoginEvidence.State == "UNKNOWN" &&
                    (seats[1] with { Banjian = new("LOGIN_RECORDED", null) }).LoginEvidence.State == "UNKNOWN" &&
                    (seats[1] with { Banjian = new("BOUND", readAt) }).LoginEvidence == new SchoolScreenObservation("BOUND", null),
                    "unknown or incomplete evidence cannot promote a binding to a recorded login");
                var snapshot = new SchoolOverview(new School("local-layout", "教室设备验收学校"), new("term-test", "当前学期", "ACTIVE"),
                    new(1, 5, seats.Length), seats, [], readAt);
                directory.SetSnapshot(snapshot, $"核对时间 {readAt:yyyy-MM-dd HH:mm:ss}");
                window.Show();
                var rows = Find<ListBox>(directory, "DeviceDirectoryRows");
                var menu = DeviceDirectoryManagement(directory);
                var filter = Find<Button>(directory, "DeviceDirectoryFilterButton");
                var search = Find<TextBox>(directory, "DeviceSearch");
                var native = Find<ComboBox>(directory, "NativeFilter");
                var browser = Find<ComboBox>(directory, "BrowserFilter");
                await Until(() => rows.ContainerFromIndex(0) is not null && menu.Bounds.Height >= 40, "wide directory loaded");
                CheckDirectoryHeader(directory);
                CheckDirectoryWideRow(rows);
                Check(!filter.IsEffectivelyVisible && native.IsEffectivelyVisible && browser.IsEffectivelyVisible,
                    "the wide layout keeps both status filters available without expanding a panel");
                await CaptureViewport("01-device-directory-wide");

                string route = "";
                Control? anchor = null;
                string? searched = null;
                string? selectedScreen = null;
                directory.RefreshRequested += () => Record("refresh", null);
                directory.ActionPolicyRequested += source => Record("security", source);
                directory.WebsitePolicyRequested += source => Record("website", source);
                directory.ConnectionsRequested += source => Record("connections", source);
                directory.SchoolPresetRequested += source => Record("preset", source);
                directory.DiagnosticsRequested += (query, source) => { searched = query; Record("diagnostics", source); };
                directory.DutyRequested += (binding, _, _, source) => { selectedScreen = binding; Record("duty", source); };
                directory.ScreenRequested += (_, row) => { selectedScreen = row.ScreenId; Record("details", null); };
                var flyout = (Flyout)menu.Flyout!;
                flyout.ShowAt(menu);
                await Until(() => flyout.IsOpen, "management flyout opened");
                await CaptureViewport("02-device-directory-management");
                flyout.Hide();
                foreach (var (id, expected) in new[]
                {
                    ("DeviceActionPolicyButton", "security"), ("DeviceWebsitePolicyButton", "website"),
                    ("DeviceConnectionsButton", "connections"), ("SchoolPresetExportButton", "preset"),
                    ("DeviceDutyDirectory", "duty"), ("DeviceDiagnosticExport", "diagnostics")
                })
                {
                    if (expected == "diagnostics") search.Text = "后排";
                    await ClickDeviceDirectoryAction(directory, id);
                    Check(route == expected && ReferenceEquals(anchor, menu) && !flyout.IsOpen,
                        $"{id} closes the menu and hands off its visible return anchor");
                    if (expected == "duty") Check(selectedScreen is null, "the whole-school duty route has no binding restriction");
                }
                Check(searched == "后排", "diagnostics inherits the typed search");
                Click(Find<Button>(directory, "DeviceDirectoryRefresh"));
                Check(route == "refresh", "refresh remains direct");
                search.Clear();

                foreach (var width in new[] { 938d, 816d })
                {
                    window.Width = width;
                    await Until(() => Math.Abs(directory.Bounds.Width - width) <= 2, "sidebar boundary width settled");
                    CheckDirectoryHeader(directory);
                }
                window.Width = 659;
                window.Height = 404;
                await Until(() => filter.IsEffectivelyVisible && !native.IsEffectivelyVisible && rows.ContainerFromIndex(0) is not null,
                    "minimum-width directory collapses the filters");
                CheckDirectoryHeader(directory);
                var first = (ListBoxItem)rows.ContainerFromIndex(0)!;
                var labels = first.GetVisualDescendants().OfType<TextBlock>()
                    .Where(label => label.IsEffectivelyVisible).Select(label => label.Text).ToArray();
                Check(labels.Contains("工具上报") && labels.Contains("班笺登录"), "narrow rows identify both status columns locally");
                var identity = RowPart<StackPanel>(first, "row-identity");
                var rowActions = RowPart<StackPanel>(first, "row-actions");
                var nativeEvidence = RowPart<Grid>(first, "row-native-cell");
                var browserEvidence = RowPart<Grid>(first, "row-browser-cell");
                var identityBounds = RelativeBounds(identity, first);
                var actionsBounds = RelativeBounds(rowActions, first);
                var nativeBounds = RelativeBounds(nativeEvidence, first);
                var browserBounds = RelativeBounds(browserEvidence, first);
                Check(identityBounds.Right <= actionsBounds.Left + 1 &&
                    nativeBounds.Top >= Math.Max(identityBounds.Bottom, actionsBounds.Bottom) - 1 &&
                    browserBounds.Top >= nativeBounds.Bottom - 1 &&
                    browserBounds.Bottom <= first.Bounds.Height + 1 &&
                    nativeBounds.Right <= first.Bounds.Width + 1 && browserBounds.Right <= first.Bounds.Width + 1,
                    "compact evidence lines start after the identity and actions, with no overlap or clipped cells");
                await CaptureViewport("03-device-directory-minimum");
                Click(filter);
                await Until(() => native.IsEffectivelyVisible && browser.IsEffectivelyVisible, "narrow filter panel opens");
                await Dispatcher.UIThread.InvokeAsync(() => { }, DispatcherPriority.ContextIdle);
                var searchBounds = RelativeBounds(search, directory);
                var nativeFilterBounds = RelativeBounds(native, directory);
                var browserFilterBounds = RelativeBounds(browser, directory);
                Check(nativeFilterBounds.Top > searchBounds.Bottom && browserFilterBounds.Top > searchBounds.Bottom &&
                    nativeFilterBounds.Right <= browserFilterBounds.Left + 1,
                    $"expanded status filters ({nativeFilterBounds}; {browserFilterBounds}) start under search ({searchBounds}) and occupy separate columns");
                native.SelectedItem = native.Items.OfType<ComboBoxItem>().Single(item => Equals(item.Tag, "AWAITING_PAIRING"));
                browser.SelectedItem = browser.Items.OfType<ComboBoxItem>().Single(item => Equals(item.Tag, "LOGIN_RECORDED"));
                search.Text = "后排";
                await Until(() => rows.Items.Cast<OverviewScreenItem>().SingleOrDefault()?.ScreenId == "binding-rear", "filters isolate the rear screen");
                await CaptureViewport("04-device-directory-minimum-filters");
                Click(filter);
                await Until(() => !native.IsEffectivelyVisible && !browser.IsEffectivelyVisible, "narrow filter panel collapses");
                var detail = await RowAction(duty: false);
                var duty = await RowAction(duty: true);
                Click(detail);
                Check(route == "details" && selectedScreen == "binding-rear", "per-row details target the matching binding");
                directory.RestorePosition("binding-rear");
                await Until(() => detail.IsFocused, "details return to the exact row action in the filtered directory");
                Click(duty);
                Check(route == "duty" && selectedScreen == "binding-rear" && ReferenceEquals(anchor, duty), "per-row duty keeps the exact binding and opener");
                directory.RestorePosition("binding-rear");
                await Until(() => duty.IsFocused && search.Text == "后排" && rows.ItemCount == 1, "duty return retains all active filters and focus");

                Click(filter);
                await Until(() => native.IsEffectivelyVisible, "reopen the existing filters");
                Click(Find<Button>(directory, "ClearFilters"));
                var largeDirectory = seats.Concat(Enumerable.Range(1, 198).Select(index => new SchoolOverviewScreen(
                    "extra-class-" + index, "验收班 " + index, "extra-binding-" + index, "教室大屏",
                    new("AWAITING_LOGIN", null), new("AWAITING_PAIRING", null)))).ToArray();
                directory.SetSnapshot(snapshot with { Screens = largeDirectory, Counts = new(1, 203, largeDirectory.Length) }, "核对完成");
                await Until(() => rows.ItemCount == 204 && rows.ContainerFromIndex(0) is not null, "204 rows available on the same directory");
                await CaptureViewport("05-large-directory");
                int realizedRows = rows.GetVisualDescendants().OfType<ListBoxItem>().Count();
                Check(realizedRows is > 0 and < 102, "the compact directory keeps virtualizing its 204 rows");

                Click(Find<Button>(directory, "ByClass"));
                var grouped = Find<ListBox>(directory, "ClassScreenGroups");
                await Until(() => grouped.ItemCount >= 198 && grouped.ContainerFromIndex(0) != null, "grouped directory ready");
                await CaptureViewport("06-large-groups");
                Check(grouped.GetVisualDescendants().OfType<ListBoxItem>().Count() is > 0 and < 102,
                    "classroom groups remain virtualized");

                // The same display can report a read-only exam schedule. No command is sent by this fixture.
                var schedule = new ExamScheduleView();
                window.Content = schedule;
                schedule.SetSchedule([
                    new("语文", "2026-12-22T08:30:00", "2026-12-22T11:00:00", 15),
                    new("数学", "2026-12-22T14:00:00", "2026-12-22T16:00:00", 0),
                    new("跨日时段", "2026-12-22T23:00:00+08:00", "2026-12-23T00:30:00+08:00", 5)
                ]);
                await Until(() => schedule.FindControl<ScrollViewer>("ExamScheduleCompact")!.IsEffectivelyVisible, "compact schedule ready");
                await CaptureViewport("07-device-schedule");
                var cells = schedule.GetVisualDescendants().OfType<TextBlock>().Where(b => b.IsEffectivelyVisible)
                    .Select(b => b.Text ?? "").ToArray();
                Check(cells.Any(text => text.EndsWith("14:00–16:00")) &&
                    cells.Any(text => text.Contains("23 日") && text.Contains("+08:00")) && cells.Contains("不提醒"),
                    "the display schedule preserves the local day, time zone and optional reminders");
                window.Width = 1024;
                await Until(() => schedule.FindControl<Grid>("ExamScheduleWide")!.IsEffectivelyVisible, "wide schedule ready");
                await CaptureViewport("08-wide-device-schedule");
                Check(schedule.GetVisualDescendants().OfType<TextBlock>().Any(cell => cell.IsEffectivelyVisible &&
                    cell.Text == "2026-12-23  00:30 +08:00"), "wide schedule retains the reported date and offset");

                void Record(string value, Control? source) => (route, anchor) = (value, source);

                static T RowPart<T>(ListBoxItem item, string marker) where T : Control =>
                    item.GetVisualDescendants().OfType<T>().Single(control => control.Classes.Contains(marker));

                static Rect RelativeBounds(Control control, Control root) =>
                    new(control.TranslatePoint(default, root)!.Value, control.Bounds.Size);

                async Task<Button> RowAction(bool duty)
                {
                    Button? action = null;
                    await Until(() => (action = ((ListBoxItem?)rows.ContainerFromIndex(0))?.GetVisualDescendants().OfType<Button>()
                        .SingleOrDefault(button => button.IsEffectivelyVisible && button.Classes.Contains("screen-duty-entry") == duty)) is not null,
                        "the exact narrow row action is visible");
                    return action!;
                }

                async Task CaptureViewport(string name)
                {
                    await Task.Delay(150);
                    Check(DirectoryForegroundWindow() != handle, "the fixture does not activate its native window");
                    double scale = window.RenderScaling;
                    var size = PixelSize.FromSizeWithDpi(window.ClientSize, 96 * scale);
                    using var bitmap = new RenderTargetBitmap(size, new Vector(96 * scale, 96 * scale));
                    bitmap.Render(window);
                    bitmap.Save(Path.Combine(output, name + ".png"), new PngBitmapEncoderOptions());
                    viewportResults.Add(new { name, window.ClientSize.Width, window.ClientSize.Height, scale, pixels = size.ToString() });
                }
            }
            catch (Exception error)
            {
                failure = error.ToString();
                Console.Error.WriteLine(error);
            }
            finally
            {
                window?.Close();
                File.WriteAllText(Path.Combine(output, "result.json"), JsonSerializer.Serialize(new { success = failure is null, viewportResults, failure },
                    new JsonSerializerOptions { WriteIndented = true }));
                finished.Cancel();
            }
        });
        Dispatcher.UIThread.MainLoop(finished.Token);
        return failure is null ? 0 : 1;
    }

    [DllImport("dwmapi.dll", EntryPoint = "DwmSetWindowAttribute")]
    private static extern int SetDirectoryWindowAttribute(nint window, uint attribute, in int value, uint size);

    [DllImport("user32.dll", EntryPoint = "GetForegroundWindow")]
    private static extern nint DirectoryForegroundWindow();
}
