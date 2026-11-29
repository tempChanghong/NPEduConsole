using System.ComponentModel;
using System.Runtime.InteropServices;
using System.Text.Json;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.ApplicationLifetimes;
using Avalonia.Threading;
using Avalonia.VisualTree;
using NPEduConsole.App;
using NPEduConsole.Core;

internal static partial class Program
{
    private sealed record CredentialProgressAccess(string Origin, string SchoolId, string SchoolCode, string Pin,
        int Width, CredentialProgress Usb, CredentialProgress Password);

    private static int StartCredentialProgress(string fixture, string output)
    {
        var data = JsonSerializer.Deserialize<CredentialProgressAccess>(File.ReadAllText(fixture), JsonSerializerOptions.Web)
            ?? throw new InvalidDataException("Expected an isolated credential progress fixture.");
        Check(IsLoopback(data.Origin), "Credential progress fixture is loopback only");
        Directory.CreateDirectory(output);
        if (!OperatingSystem.IsWindows()) throw new PlatformNotSupportedException();
        // The parent/entry thread may already have implicit Win32 windows. Attach
        // a fresh STA thread before initializing Avalonia and never switch desktops.
        var handle = CreateDesktop("NPEduCredential-" + Guid.NewGuid().ToString("N"), null, IntPtr.Zero, 0, 0x01ff, IntPtr.Zero);
        if (handle == IntPtr.Zero) throw new Win32Exception(Marshal.GetLastWin32Error());
        try
        {
            int exit = 1;
            Exception? failure = null;
            var ui = new Thread(() =>
            {
                try
                {
                    if (!SetThreadDesktop(handle)) throw new Win32Exception(Marshal.GetLastWin32Error());
                    exit = AppBuilder.Configure<ConsoleApplication>().UsePlatformDetect()
                        .AfterSetup(builder => Dispatcher.UIThread.Post(() => { _ = VerifyCredentialProgressAsync(data, output); }))
                        .StartWithClassicDesktopLifetime([]);
                }
                catch (Exception error) { failure = error; }
            });
            ui.SetApartmentState(ApartmentState.STA);
            ui.Start();
            if (!ui.Join(TimeSpan.FromSeconds(90))) Environment.Exit(1);
            if (failure is not null) throw new InvalidOperationException("Isolated Windows desktop", failure);
            return exit;
        }
        finally { CloseDesktop(handle); }
    }

    [DllImport("user32.dll", EntryPoint = "CreateDesktopW", CharSet = CharSet.Unicode, SetLastError = true)]
    private static extern IntPtr CreateDesktop(string name, string? device, IntPtr deviceMode, uint flags, uint access, IntPtr attributes);

    [DllImport("user32.dll", SetLastError = true)]
    private static extern bool SetThreadDesktop(IntPtr desktop);

    [DllImport("user32.dll")]
    private static extern bool CloseDesktop(IntPtr desktop);

    private static async Task VerifyCredentialProgressAsync(CredentialProgressAccess data, string output)
    {
        var desktop = (IClassicDesktopStyleApplicationLifetime)Application.Current!.ApplicationLifetime!;
        var main = (MainWindow)desktop.MainWindow!;
        try
        {
            main.Width = data.Width;
            main.Height = data.Width < 900 ? 480 : 720;
            Find<TextBox>(main, "ServerAddress").Text = data.Origin;
            Find<TextBox>(main, "SchoolCode").Text = data.SchoolCode;
            Find<TextBox>(main, "Username").Text = "admin";
            Find<TextBox>(main, "Password").Text = data.Pin;
            Click(Find<Button>(main, "LoginButton"));
            var schools = Find<ComboBox>(main, "SchoolPicker");
            await Until(() => schools.Items.OfType<School>().Any(item => item.Id == data.SchoolId), "real admin session");
            schools.SelectedItem = schools.Items.OfType<School>().Single(item => item.Id == data.SchoolId);
            var nav = Find<Button>(main, "OpenDeviceDirectoryButton");
            await Until(() => nav.IsEffectivelyVisible && nav.IsEnabled, "device directory is available");
            Click(nav);
            var directory = Find<SchoolDeviceDirectoryView>(main, "DeviceDirectory");
            var actionEntry = Find<Button>(directory, "DeviceActionPolicyButton");
            await Until(() => actionEntry.IsEffectivelyVisible && actionEntry.IsEnabled, "policy entry is available");
            Click(actionEntry);
            var policy = await AcademicPageAsync<ClassroomActionPolicyView>(main);
            var jump = Find<Button>(policy, "ActionPolicyCredentialJump");
            if (data.Width < 900)
            {
                await Until(() => jump.IsEffectivelyVisible && jump.IsEnabled, "narrow lookup entry remains available without a selected scope");
                Click(jump);
            }
            await ReadAndCheck(Find<CredentialProgressCard>(policy, "ActionCredentialProgress"), data.Usb, "usb");

            Click(Find<Button>(policy, "ActionPolicyClose"));
            await Until(() => directory.IsEffectivelyVisible, "return to device directory");
            Click(Find<Button>(directory, "DeviceConnectionsButton"));
            var connections = await AcademicPageAsync<DeviceConnectionsView>(main);
            await ReadAndCheck(Find<CredentialProgressCard>(connections, "ConnectionCredentialProgress"), data.Password, "password");

            Console.WriteLine($"PASS Windows Console at {data.Width} queried both original request IDs on the same main window.");
            Environment.Exit(0);

            async Task ReadAndCheck(CredentialProgressCard card, CredentialProgress expected, string label)
            {
                Find<Expander>(card, "ProgressExpander").IsExpanded = true;
                var input = Find<TextBox>(card, "RequestIdInput");
                var button = Find<Button>(card, "LookupButton");
                await Until(() => input.IsEffectivelyVisible && button.IsEffectivelyEnabled, "read-only lookup reachable without choosing a new scope");
                input.Text = expected.RequestId.ToString("D");
                await Dispatcher.UIThread.InvokeAsync(() => { }, DispatcherPriority.Background);
                Click(button);
                var number = Find<SelectableTextBlock>(card, "ResultRequestIdText");
                await Until(() => number.IsEffectivelyVisible && number.Text == expected.RequestId.ToString("D"), "read original " + label);
                var panel = Find<StackPanel>(card, "ScreenRowsPanel");
                Check(panel.Children.Count == expected.Screens.Count && TopLevel.GetTopLevel(card) == main &&
                      desktop.Windows.Count(window => window.IsVisible) == 1, "two original rows on the original main window");
                int rebound = expected.Screens.Count(screen => screen.Status == "REBOUND");
                if (rebound > 0)
                {
                    string summary = Find<TextBlock>(card, "ResultSummaryText").Text ?? "";
                    Check(summary.Contains($"原范围或绑定已变化 {rebound} 屏", StringComparison.Ordinal) &&
                          !summary.Contains("暂缺确认", StringComparison.Ordinal),
                        "known scope or binding changes are not counted as awaiting a receipt");
                }
                for (int i = 0; i < expected.Screens.Count; i++)
                {
                    var row = expected.Screens[i];
                    var texts = panel.Children[i].GetVisualDescendants().OfType<TextBlock>().Select(text => text.Text ?? "").ToArray();
                    var state = row.Status switch
                    {
                        "APPLIED" => "已生效", "WAITING" => "待同步", "REBOUND" => "原范围或绑定已变化", "SUPERSEDED" => "已应用后续版本",
                        _ => throw new InvalidDataException(row.Status)
                    };
                    Check(texts.Any(text => text.Contains(row.BindingName, StringComparison.Ordinal)) &&
                          texts.Any(text => text.Contains(state, StringComparison.Ordinal)), row.BindingName + " " + state);
                }
                panel.BringIntoView();
                await Capture(main, output, $"credential-{label}-{data.Width}", includeFrame: true);
            }
        }
        catch (Exception error)
        {
            Console.Error.WriteLine(error);
            try { await Capture(main, output, $"failed-{data.Width}", includeFrame: true); }
            finally { Environment.Exit(1); }
        }
    }
}
