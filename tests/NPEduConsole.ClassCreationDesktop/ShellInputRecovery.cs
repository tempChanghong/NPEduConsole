using Avalonia;
using Avalonia.Controls;
using Avalonia.Headless;
using Avalonia.Input;
using Avalonia.Layout;
using Avalonia.Threading;
using Avalonia.VisualTree;
using NPEduConsole.App;

internal static partial class Program
{
    private static int CheckShellInputRecovery()
    {
        AppBuilder.Configure<ConsoleApplication>().UseHeadless(new AvaloniaHeadlessPlatformOptions()).SetupWithoutStarting();
        int failures = 0;
        Run("C11 search activation and scrolling", CheckSearchInput);
        foreach (double scale in new[] { 1.25, 1.5 })
            Run($"C12 school migration at {scale:P0}", () => CheckSidebarInput(scale));
        return failures == 0 ? 0 : 1;

        void Run(string title, Action check)
        {
            try
            {
                check();
                Console.WriteLine($"PASS {title}");
            }
            catch (Exception error)
            {
                failures++;
                Console.Error.WriteLine($"FAIL {title}: {error}");
            }
        }
    }

    private static void CheckSearchInput()
    {
        var picker = new ShellObjectPicker { Width = 350, HorizontalAlignment = HorizontalAlignment.Left,
            VerticalAlignment = VerticalAlignment.Top };
        var window = new Window { Width = 840, Height = 600, Content = picker };
        var catalog = Enumerable.Range(1, 40).Select(i =>
            new ShellSearchItem($"class-{i}", $"screen-{i}", $"合成大屏 {i:00}", $"合成班级 {i:00}")).ToArray();
        var selected = new List<ShellSearchItem>();
        picker.TargetChosen += selected.Add;
        try
        {
            window.Show();
            window.SetRenderScaling(1.5);
            picker.SetCatalog(catalog, "");
            var list = Find<ListBox>(picker, "ResultsList");
            var trigger = Find<Button>(picker, "TriggerButton");
            var search = Find<TextBox>(picker, "SearchBox");
            picker.Open();
            Settle(window);
            Check(picker.Selection is null, "multiple screens require an explicit choice");
            var first = catalog[0];
            var (popup, point) = RowPoint(list, first);
            using (var finger = popup.TouchBegin(point))
                popup.TouchEnd(finger, point);
            Settle(window);
            Check(!picker.IsOpen && selected.SequenceEqual([first]) && trigger.IsFocused,
                "touch on a search result must open the exact screen once and return focus");

            picker.Open();
            Settle(window);
            var startItem = catalog[0];
            var (scrollPopup, origin) = RowPoint(list, catalog[4]);
            var scroll = (ScrollViewer)list.Scroll!;
            double offset = scroll.Offset.Y;
            using (var swipe = scrollPopup.TouchBegin(origin))
            {
                foreach (double distance in new[] { 12d, 34, 60, 86 })
                    scrollPopup.TouchMove(swipe, origin - new Point(0, distance));
                scrollPopup.TouchEnd(swipe, origin - new Point(0, 86));
            }
            Settle(window);
            Check(picker.IsOpen && selected.Count == 1 && scroll.Offset.Y > offset,
                $"vertical swipe must scroll the result list without opening a screen (offset was {offset:F1}, now {scroll.Offset.Y:F1})");

            picker.SearchText = $"{startItem.Title} ";
            Settle(window);
            var (mousePopup, mousePoint) = RowPoint(list, startItem);
            mousePopup.MouseDown(mousePoint, MouseButton.Right);
            mousePopup.MouseUp(mousePoint, MouseButton.Right);
            Settle(window);
            Check(picker.IsOpen && selected.Count == 1, "right mouse click must not open a screen");
            mousePopup.MouseDown(mousePoint, MouseButton.Left);
            mousePopup.MouseUp(mousePoint, MouseButton.Left);
            Settle(window);
            Check(!picker.IsOpen && selected.SequenceEqual([first, startItem]), "left mouse click must still activate exactly once");

            picker.SearchText = "";
            picker.Open();
            Settle(window);
            var searchHost = TopLevel.GetTopLevel(search)!;
            searchHost.KeyPressQwerty(PhysicalKey.ArrowDown, RawInputModifiers.None);
            searchHost.KeyPressQwerty(PhysicalKey.ArrowDown, RawInputModifiers.None);
            searchHost.KeyPressQwerty(PhysicalKey.Enter, RawInputModifiers.None);
            Settle(window);
            Check(!picker.IsOpen && selected.SequenceEqual([first, startItem, catalog[1]]),
                "keyboard navigation and Enter must open the highlighted screen");
        }
        finally { window.Close(); }

        static (TopLevel Host, Point Point) RowPoint(ListBox list, ShellSearchItem item)
        {
            var row = (ListBoxItem)list.ContainerFromItem(item)!;
            var host = TopLevel.GetTopLevel(row)!;
            return (host, Center(row, host));
        }
    }

    private static void CheckSidebarInput(double scale)
    {
        var window = new MainWindow { Width = 840, Height = 450 };
        var workspace = Find<Grid>(window, "Workspace");
        workspace.IsVisible = true;
        Find<Grid>(window, "LoginShell").IsVisible = false;
        var status = Find<Button>(window, "OpenPeopleWorkspaceButton");
        var migration = Find<Button>(window, "OpenSchoolAuditButton");
        var bottom = Find<Button>(window, "OpenSchoolServerStatusButton");
        status.IsEnabled = migration.IsEnabled = true;
        int activations = 0;
        migration.Click += (_, _) => activations++;
        try
        {
            window.Show();
            window.SetRenderScaling(scale);
            Settle(window);
            Check(window.ClientSize is { Width: 840, Height: 450 } && window.RenderScaling == scale,
                $"short test must run at 840×450 DIP and {scale:P0}");

            Check(FullyInViewport(migration) && migration.Bounds.Height >= 45.5 && migration.Bounds.Width >= 44,
                $"840×450 DIP at {scale:P0} must show the full hit target immediately (target={migration.Bounds.Size})");
            TapMigration();
            Check(activations == 1, "the system entry must receive a real touch tap");
            // Navigating the unauthenticated test shell resets school-scoped actions.
            status.IsEnabled = migration.IsEnabled = true;
            Console.WriteLine($"Sidebar 840×450: target={migration.Bounds.Size}, scale={window.RenderScaling:F2}.");

            // A smaller effective viewport still needs a usable fallback, e.g. if more navigation entries are added.
            window.MinHeight = 320;
            window.Height = 350;
            var scroll = migration.FindAncestorOfType<ScrollViewer>()!;
            scroll.Offset = default;
            Settle(window);
            Check(scroll.Extent.Height > scroll.Viewport.Height && !FullyInViewport(migration),
                "the fallback exercise must actually clip the target before scrolling");
            var start = Center(Find<Button>(window, "OpenStudyWorkspaceButton"), window);
            using (var swipe = window.TouchBegin(start))
            {
                foreach (double distance in new[] { 10d, 30, 55, 78 })
                    window.TouchMove(swipe, start - new Point(0, distance));
                window.TouchEnd(swipe, start - new Point(0, 78));
            }
            Settle(window);
            Check(FullyInViewport(migration) && activations == 1,
                $"swiping the overflow rail must reveal the whole target without activation (scroll={scroll.Offset.Y}/{scroll.Extent.Height-scroll.Viewport.Height}, count={activations})");
            TapMigration();
            Check(activations == 2, "school migration must also receive touch after a swipe");

            scroll.Offset = default;
            status.Focus(NavigationMethod.Tab);
            Settle(window);
            window.KeyPressQwerty(PhysicalKey.Tab, RawInputModifiers.None);
            Settle(window);
            Check(migration.IsFocused && FullyInViewport(migration), "Tab must focus and reveal the whole migration target");
            window.KeyPressQwerty(PhysicalKey.Enter, RawInputModifiers.None);
            Settle(window);
            Check(activations == 3, "Enter must activate the focused migration target");

            window.Width = 1160;
            window.Height = 780;
            Settle(window);
            Check(FullyInViewport(bottom) && window.ClientSize.Height - bottom.TranslatePoint(default, window)!.Value.Y < 75,
                "large windows keep the last navigation group at the bottom");
            var audit = Find<SchoolAuditView>(window, "SchoolAuditWorkspace");
            audit.IsVisible = true;
            window.Width = 840;
            window.Height = 450;
            migration = Find<Button>(audit, "OpenSchoolTransferButton");
            migration.IsEnabled = true;
            int transfers = 0;
            migration.Click += (_, _) => transfers++;
            Settle(window);
            Check(FullyInViewport(migration) && migration.IsEffectivelyVisible, "transfer entry in the system page");
            TapMigration();
            Check(transfers == 1, "the transfer action must receive one touch on the compact system page");
            Console.WriteLine($"Sidebar and system page transfer passed at {scale:P0}.");
        }
        finally { window.Close(); }

        void TapMigration()
        {
            var point = Center(migration, window);
            using var tap = window.TouchBegin(point);
            window.TouchEnd(tap, point);
            Settle(window);
        }

        bool FullyInViewport(Control element)
        {
            var scroll = element.FindAncestorOfType<ScrollViewer>();
            Visual viewport = scroll?.GetVisualDescendants().OfType<Avalonia.Controls.Presenters.ScrollContentPresenter>()
                .FirstOrDefault() as Visual ?? window;
            var origin = element.TranslatePoint(default, viewport)!.Value;
            return origin.Y >= -0.5 && origin.Y + element.Bounds.Height <= viewport.Bounds.Height + 0.5;
        }
    }

    private static Point Center(Control element, Visual relativeTo) =>
        element.TranslatePoint(new Point(element.Bounds.Width / 2, element.Bounds.Height / 2), relativeTo)!.Value;

    private static void Settle(Window window)
    {
        for (int pass = 0; pass < 5; pass++)
        {
            Dispatcher.UIThread.RunJobs();
            window.UpdateLayout();
        }
    }
}
