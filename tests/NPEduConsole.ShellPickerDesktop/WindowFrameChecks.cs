using System.Runtime.InteropServices;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.ApplicationLifetimes;
using Avalonia.Controls.Presenters;
using Avalonia.Media;
using Avalonia.Media.Imaging;
using Avalonia.Media.TextFormatting;
using Avalonia.Styling;
using Avalonia.VisualTree;
using NPEduConsole.App;

internal static class WindowFrameChecks
{
    public static async Task Run(IClassicDesktopStyleApplicationLifetime desktop, string output)
    {
        try
        {
            if (!OperatingSystem.IsWindows()) throw new PlatformNotSupportedException("此回归需要 Windows。");
            var main = (MainWindow)desktop.MainWindow!;
            main.RequestedThemeVariant = ThemeVariant.Light;
            await Task.Delay(350);
            Require(main.IsExtendedIntoWindowDecorations, "主窗启用自绘标题区");
            var handle = main.TryGetPlatformHandle()!.Handle;
            var status = main.FindControl<Button>("OpenServerStatusButton")!;
            var buttonPosition = status.TranslatePoint(new Point(status.Bounds.Width / 2, status.Bounds.Height / 2), main)!.Value;
            Require(Hit(main, buttonPosition) == 1, "标题栏运维按钮仍接收普通鼠标输入");
            Require(Hit(main, new Point(main.ClientSize.Width / 2, 22)) == 2, "标题留白由 Windows 识别为拖动区");
            var chrome = main.GetVisualAncestors().Last();
            var captionButtons = chrome.GetVisualDescendants().OfType<Button>().Where(b => b.IsEffectivelyVisible &&
                b.Name is "PART_MinimizeButton" or "PART_MaximizeButton" or "PART_CloseButton" or "PART_FullScreenButton").ToArray();
            Require(captionButtons.Length == 3 && captionButtons.All(b => b.Name != "PART_FullScreenButton"), "顶栏正好显示三枚系统按钮");
            var titleText = chrome.GetVisualDescendants().OfType<Panel>().Single(p => p.Name == "PART_TitleTextPanel");
            Require(!titleText.IsEffectivelyVisible || titleText.Opacity == 0, "默认窗口标题不会覆盖品牌与运维按钮");
            var maximize = captionButtons.Single(b => b.Name == "PART_MaximizeButton");
            Require(Hit(main, maximize.TranslatePoint(new Point(maximize.Bounds.Width / 2, maximize.Bounds.Height / 2), main)!.Value) == 9,
                "Windows 将最大化按钮识别为 HTMAXBUTTON");
            Require(GetWindowRect(handle, out var outer), "读取 Windows 外框");
            Require(SendMessage(handle, 0x0084, 0, ((outer.Left + 1) & 65535) | ((outer.Top + 100) << 16)) == 10,
                "窗口左边缘保留系统缩放");
            Console.WriteLine($"显示缩放 {main.RenderScaling:P0}；系统 {Environment.OSVersion.Version}");
            var account = main.FindControl<TextBox>("Username")!;
            account.Text = "";
            account.PlaceholderText = "输入短账号";
            main.UpdateLayout();
            var placeholder = account.GetVisualDescendants().OfType<TextBlock>().Single(t => t.Name == "PART_Placeholder");
            RequireCentered(account, placeholder, placeholder.TextLayout.Height, "宽窗占位文字");
            Capture(main, output, "01-login-light");

            main.RequestedThemeVariant = ThemeVariant.Dark;
            main.Width = 840;
            main.Height = 480;
            account.Text = "001";
            account.Focus();
            await Task.Delay(180);
            Require(account.Text == "001" && account.IsFocused, "紧凑窗保留输入焦点及前导零");
            var field = main.FindControl<FormField>("AccountField")!;
            field.ReportError("请输入短账号。");
            account.Text = "教师001";
            await Task.Delay(70);
            Require(string.IsNullOrEmpty(field.ErrorMessage) && account.Text == "教师001", "更正中文与数字后清除字段错误");
            var presenter = account.GetVisualDescendants().OfType<TextPresenter>().Single();
            RequireCentered(account, presenter, presenter.TextLayout.Height, "窄窗聚焦后的中文与数字");
            account.Text = "001";
            Capture(main, output, "02-login-dark-compact");
            var password = main.FindControl<TextBox>("Password")!;
            Require(password.PasswordChar != default, "密码输入沿用遮盖模式");

            main.FindControl<Button>("OpenServerStatusButton")!.RaiseEvent(new Avalonia.Interactivity.RoutedEventArgs(Button.ClickEvent));
            await Task.Delay(150);
            var child = main.GetVisualDescendants().OfType<ServerStatusView>().Single();
            Require(desktop.Windows.Count == 1 && child.TranslatePoint(default, main) is { Y: >= 40 }, "运维诊断内页避让主窗口标题栏");
            Require(Hit(main, new Point(190, 22)) == 2, "诊断页保留标题栏拖动");
            Capture(main, output, "03-operations-dark");
            child.FindControl<Button>("StatusReturn")!.RaiseEvent(new Avalonia.Interactivity.RoutedEventArgs(Button.ClickEvent));

            main.Width = 720;
            main.Height = 450;
            await Task.Delay(150);
            var setup = main.FindControl<Button>("OpenFirstSchoolSetup")!;
            Require(setup.TranslatePoint(new Point(0, setup.Bounds.Height), main) is { } bottom &&
                bottom.Y <= main.ClientSize.Height, "最小窗口可见建校或迁入入口");
            Capture(main, output, "login-720");
            setup.RaiseEvent(new Avalonia.Interactivity.RoutedEventArgs(Button.ClickEvent));
            await Task.Delay(150);
            var connect = main.FindControl<SchoolConnectionSetupView>("SchoolConnectionSetup")!;
            Require(connect.IsEffectivelyVisible && desktop.Windows.Count == 1, "建校或迁入在主窗口打开");
            Capture(main, output, "setup-720");
            connect.FindControl<Button>("SetupConnectionBack")!.RaiseEvent(new Avalonia.Interactivity.RoutedEventArgs(Button.ClickEvent));
            Require(setup.IsFocused, "从首次配置返回登录入口");
            main.Width = 840;
            main.Height = 480;

            var temporary = new Window { Width = 390, Height = 200, Title = "确认操作", CanResize = false };
            temporary.Show(main);
            await Task.Delay(120);
            Require(temporary.IsExtendedIntoWindowDecorations && temporary.Padding.Top >= 40, "代码创建的对话框使用同一窗框");
            var childHandle = temporary.TryGetPlatformHandle()!.Handle;
            PostMessage(childHandle, 0x0104, 0x73, 0x203E0001); // WM_SYSKEYDOWN, Alt+F4
            for (int attempt = 0; temporary.IsVisible && attempt < 40; attempt++) await Task.Delay(25);
            Require(!temporary.IsVisible, "Alt+F4 通过正常关闭路径退出子窗口");
            main.Activate();
            await CheckSystemMenu(handle);

            var titlePoint = main.PointToScreen(new Point(main.ClientSize.Width / 2, 22));
            PostMessage(handle, 0x00A3, 2, (titlePoint.X & 65535) | (titlePoint.Y << 16));
            await WaitState(main, WindowState.Maximized);
            PostMessage(handle, 0x0112, 0xF120, 0);
            await WaitState(main, WindowState.Normal);
            foreach (var (command, expected) in new[] { (0xF030, WindowState.Maximized), (0xF120, WindowState.Normal),
                         (0xF020, WindowState.Minimized), (0xF120, WindowState.Normal) })
            {
                PostMessage(handle, 0x0112, command, 0);
                await WaitState(main, expected);
            }
            main.RequestedThemeVariant = ConsoleHighContrast.Dark;
            await Task.Delay(150);
            Require(main.FindControl<TextBox>("Username")!.Foreground is ISolidColorBrush ink && ink.Color == Colors.White,
                "高对比字段采用系统文字色");
            Capture(main, output, "04-login-high-contrast");
            VerifyChoiceControls(main, output);
            await VerifyDesignSystem(main, output);
            Console.WriteLine("PASS Window frame and input checks");
            desktop.Shutdown(0);
        }
        catch (Exception error)
        {
            Console.Error.WriteLine(error);
            desktop.Shutdown(1);
        }
    }

    private static void VerifyChoiceControls(Window window, string output)
    {
        var action = new Button { Content = "核对差异", Height = 46, Classes = { "action" } };
        var back = new Button { Content = "返回", Height = 42 };
        var check = new CheckBox { Content = "已核对本次变化", Height = 46, IsChecked = true };
        var radio = new RadioButton { Content = "仅当前班级", Height = 46, IsChecked = true };
        var date = new DatePicker { SelectedDate = new DateTimeOffset(2026, 11, 23, 0, 0, 0, TimeSpan.Zero), Height = 46 };
        var selected = new ComboBox { ItemsSource = new[] { "高二（08）班" }, SelectedIndex = 0, Height = 46 };
        var empty = new ComboBox { PlaceholderText = "选择年级", Height = 46 };
        var monitor = new ToggleSwitch { OnContent = "启用噪音监测", OffContent = "关闭噪音监测", Height = 46 };
        window.Content = new StackPanel { Margin = new Thickness(26, 48, 26, 0), Width = 380, Spacing = 4,
            Children = { action, back, check, radio, date, selected, empty, monitor } };
        window.RequestedThemeVariant = ThemeVariant.Light;
        window.UpdateLayout();
        foreach (var control in new Control[] { action, back, check, radio, date, selected, empty, monitor })
        {
            var labels = control.GetVisualDescendants().OfType<TextBlock>()
                .Where(t => t.IsEffectivelyVisible && !string.IsNullOrEmpty(t.Text)).ToArray();
            Require(labels.Length >= (control == date ? 3 : 1), $"{control.GetType().Name} 显示文字");
            foreach (var label in labels)
            {
                double y = label.Padding.Top + label.TextLayout.Height / 2;
                AssertCenter(control, label, y);
            }
        }
        foreach (var (control, name) in new (Control, string)[] { (check, "NormalRectangle"), (radio, "OuterEllipse"), (monitor, "OuterBorder") })
        {
            var glyph = control.GetVisualDescendants().OfType<Control>().Single(c => c.Name == name);
            AssertCenter(control, glyph, glyph.Bounds.Height / 2);
        }
        Capture(window, output, "05-choice-controls");

        static void AssertCenter(Control control, Control child, double localY)
        {
            var center = child.TranslatePoint(new Point(0, localY), control);
            Require(center is { } p && Math.Abs(p.Y - control.Bounds.Height / 2) <= 1,
                $"{control.GetType().Name} · {child.Name ?? child.GetType().Name} 垂直居中");
        }
    }

    private static async Task VerifyDesignSystem(Window window, string output)
    {
        var sample = new TextBlock { Text = "NPEduConsole 0123456789 青岚中学" };
        var primary = new Button { Content = "确认安排", Classes = { "action", "accent" } };
        var field = new TextBox { PlaceholderText = "搜索班级、大屏或教师", Classes = { "search-field" } };
        var left = new StackPanel
        {
            Spacing = 12,
            Children =
            {
                new TextBlock { Text = "教学安排", FontSize = ConsoleType.Heading, Classes = { "label" } },
                sample, field,
                new ComboBox { ItemsSource = new[] { "高一（2）班" }, SelectedIndex = 0, HorizontalAlignment = Avalonia.Layout.HorizontalAlignment.Stretch },
                new CheckBox { Content = "已核对本次变化", IsChecked = true },
                new RadioButton { Content = "仅当前班级", IsChecked = true },
                new ToggleSwitch { OnContent = "启用噪音监测", IsChecked = true },
                new StackPanel { Orientation = Avalonia.Layout.Orientation.Horizontal, Spacing = 8, Children =
                {
                    primary, new Button { Content = "返回", Classes = { "action" } },
                    new Button { Content = "保存", Classes = { "action" }, IsEnabled = false }
                }}
            }
        };
        var right = new StackPanel
        {
            Spacing = 12,
            Children =
            {
                new TextBlock { Text = "教室设备", FontSize = ConsoleType.Heading, Classes = { "label" } },
                new TextBlock { Text = "明德楼 · 2 楼", Classes = { "muted" } },
                new TabControl { Items = { new TabItem { Header = "设备列表" }, new TabItem { Header = "接入与配对" } } },
                new ListBox { Classes = { "object-list" }, ItemsSource = new[] { "201　前排大屏", "202　后排大屏", "203　前排大屏" }, SelectedIndex = 1 },
                new ProgressBar { Value = 80, Height = 6 },
                new Expander { Header = "查看上报记录", Content = "最近上报　09:10", IsExpanded = true }
            }
        };
        var board = new Grid { ColumnDefinitions = new ColumnDefinitions("*,*"), ColumnSpacing = 18, Margin = new Thickness(24, 56, 24, 16) };
        foreach (var column in new[] { left, right })
        {
            var card = new Border { Classes = { "card" }, Padding = new Thickness(20), Child = column };
            Grid.SetColumn(card, board.Children.Count);
            board.Children.Add(card);
        }
        window.Width = 920;
        window.Height = 590;
        window.Content = board;
        await Task.Delay(150);
        foreach (var variant in new[] { ThemeVariant.Light, ThemeVariant.Dark, ConsoleHighContrast.Light, ConsoleHighContrast.Dark })
        {
            window.RequestedThemeVariant = variant;
            window.UpdateLayout();
            await Task.Delay(100);
            var normal = variant == ThemeVariant.Light || variant == ThemeVariant.Dark;
            if (normal)
            {
                var expected = Color.Parse(variant == ThemeVariant.Light ? "#006D63" : "#5DE1C9");
                var face = primary.GetVisualDescendants().OfType<ContentPresenter>().First();
                Require(face.Background is ISolidColorBrush brush && brush.Color == expected,
                    $"主按钮跟随 C² 主题 {variant.Key} · {face.Background}");
            }
            Require(right.Bounds.Bottom <= board.Bounds.Height && primary.Bounds.Bottom <= left.Bounds.Height,
                "控件示例完整显示");
            Capture(window, output, "06-" + variant.Key);
        }
        var runs = sample.TextLayout.TextLines.SelectMany(line => line.TextRuns).OfType<ShapedTextRun>().ToArray();
        var families = runs.Select(run => run.GlyphRun.GlyphTypeface.FamilyName).ToArray();
        File.WriteAllLines(Path.Combine(output, "type.txt"), families);
        Require(families.Contains("Inter"), "拉丁字母与数字使用 Inter");
        if (Avalonia.Platform.AssetLoader.Exists(new Uri("avares://NPEduConsole.App/Assets/Fonts/MiSans/MiSans-Regular.otf")))
            Require(families.Contains("MiSans"), "中文使用内置 MiSans");
    }

    private static void RequireCentered(TextBox field, Control content, double lineHeight, string label)
    {
        var center = content.TranslatePoint(new Point(0, lineHeight / 2), field);
        double tolerance = 1 / TopLevel.GetTopLevel(field)!.RenderScaling;
        Require(content.IsEffectivelyVisible && center is { } point && Math.Abs(point.Y - field.Bounds.Height / 2) <= tolerance,
            $"{label}的行中心与输入框中线相差不超过一个物理像素");
    }

    private static async Task WaitState(Window window, WindowState expected)
    {
        for (int attempt = 0; window.WindowState != expected && attempt < 40; attempt++) await Task.Delay(25);
        Require(window.WindowState == expected, $"Windows 系统命令到达 {expected}");
    }

    private static nint Hit(Window window, Point local)
    {
        var screen = window.PointToScreen(local);
        return SendMessage(window.TryGetPlatformHandle()!.Handle, 0x0084, 0, (screen.X & 65535) | (screen.Y << 16));
    }

    private static async Task CheckSystemMenu(nint hwnd)
    {
        uint threadId = GetWindowThreadProcessId(hwnd, out _);
        // The native system menu runs its own loop. Observe and dismiss only this test window's menu.
        bool opened = await Task.Run(async () =>
        {
            var info = new GuiThreadInfo { Size = (uint)Marshal.SizeOf<GuiThreadInfo>() };
            PostMessage(hwnd, 0x0112, 0xF100, 0x20); // SC_KEYMENU, space
            for (int i = 0; i < 60; i++)
            {
                await Task.Delay(25);
                if (GetGUIThreadInfo(threadId, ref info) && info.MenuOwner == hwnd && (info.Flags & 12) != 0)
                {
                    PostMessage(hwnd, 0x001F, 0, 0); // WM_CANCELMODE
                    return true;
                }
            }
            PostMessage(hwnd, 0x001F, 0, 0);
            Console.WriteLine($"System menu check: flags={info.Flags}, owner={info.MenuOwner}, target={hwnd}.");
            return false;
        });
        Require(opened, "Windows Alt+空格的系统菜单命令打开当前窗口菜单");
    }

    private static void Capture(Window window, string output, string name)
    {
        var root = window.GetVisualAncestors().LastOrDefault() ?? window;
        using var bitmap = new RenderTargetBitmap(new PixelSize((int)Math.Ceiling(root.Bounds.Width), (int)Math.Ceiling(root.Bounds.Height)));
        bitmap.Render(root);
        bitmap.Save(Path.Combine(output, name + ".png"), new PngBitmapEncoderOptions());
    }

    private static void Require(bool value, string check)
    {
        if (!value) throw new InvalidDataException(check);
        Console.WriteLine("PASS " + check);
    }

    [DllImport("user32.dll", EntryPoint = "SendMessageW")]
    private static extern nint SendMessage(nint hwnd, uint message, nint wParam, nint lParam);
    [DllImport("user32.dll", EntryPoint = "PostMessageW")]
    private static extern bool PostMessage(nint hwnd, uint message, nint wParam, nint lParam);
    [StructLayout(LayoutKind.Sequential)]
    private struct WindowRect { public int Left, Top, Right, Bottom; }
    [StructLayout(LayoutKind.Sequential)]
    private struct GuiThreadInfo
    {
        public uint Size, Flags;
        public nint Active, Focus, Capture, MenuOwner, MoveSize, Caret;
        public WindowRect CaretRect;
    }
    [DllImport("user32.dll")]
    private static extern uint GetWindowThreadProcessId(nint hwnd, out uint processId);
    [DllImport("user32.dll")]
    private static extern bool GetGUIThreadInfo(uint threadId, ref GuiThreadInfo info);
    [DllImport("user32.dll")]
    private static extern bool GetWindowRect(nint hwnd, out WindowRect bounds);
}
