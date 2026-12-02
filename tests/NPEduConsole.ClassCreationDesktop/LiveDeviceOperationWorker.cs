using System.Reflection;
using System.Text.Json;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Headless;
using Avalonia.LogicalTree;
using Avalonia.Threading;
using NPEduConsole.App;
using NPEduConsole.Core;

internal static partial class Program
{
    private sealed record LiveDeviceOperationAccess(string Origin, string SchoolId, string SchoolCode, string Password,
        string Username, string DeviceId, string Binding, Guid PairingId, string Profile, LiveOperationIds Original);
    private sealed record LiveOperationIds(Guid? Software, Guid? Replacement);

    private static int RunLiveDeviceOperationWorker(string path, string phase)
    {
        var access = JsonSerializer.Deserialize<LiveDeviceOperationAccess>(File.ReadAllText(path), JsonSerializerOptions.Web)
            ?? throw new InvalidDataException("Expected an isolated device-operation fixture.");
        Check(IsLoopback(access.Origin) && phase is "prepare" or "other" or "recover", "Only an isolated worker configuration is allowed.");
        AppBuilder.Configure<ConsoleApplication>().UseHeadless(new AvaloniaHeadlessPlatformOptions()).SetupWithoutStarting();
        using var stop = new CancellationTokenSource(TimeSpan.FromSeconds(32));
        int result = 1;
        Dispatcher.UIThread.Post(async () =>
        {
            try { await VerifyLiveDeviceOperationsAsync(access, phase, stop.Token); result = 0; }
            catch (Exception error) { Console.Error.WriteLine(error); }
            finally { await stop.CancelAsync(); }
        });
        Dispatcher.UIThread.MainLoop(stop.Token);
        return result;
    }

    private static async Task VerifyLiveDeviceOperationsAsync(LiveDeviceOperationAccess access, string phase, CancellationToken token)
    {
        using var client = new ConsoleClient(access.Origin);
        var school = (await client.LoginAsync(access.SchoolCode, access.Username, access.Password, token)).Single(s => s.Id == access.SchoolId);
        var owner = await client.IdentifyDeviceOperationOwnerAsync(token);
        var journal = new DeviceOperationJournal(access.Profile);
        var softwareScope = new DeviceOperationScope(owner.Server, owner.AccountId, access.SchoolId, access.Binding, "software-maintenance");
        var replacementScope = softwareScope with {Kind = "screen-replacement"};

        const BindingFlags hidden = BindingFlags.Instance | BindingFlags.NonPublic;
        var window = new MainWindow(null, access.Profile) {Width = 840, Height = 560};
        var type = typeof(MainWindow);
        type.GetField("_client", hidden)!.SetValue(window, client);
        type.GetField("_school", hidden)!.SetValue(window, school);
        var selection = type.GetNestedType("DeviceSelection", BindingFlags.NonPublic)!;
        type.GetField("_device", hidden)!.SetValue(window, Activator.CreateInstance(selection, access.Binding, "隔离教室大屏",
            new Device(access.DeviceId, "隔离终端", "ONLINE", null)));
        Find<Control>(window, "SoftwareMaintenanceCard").IsVisible = true;
        window.Show();
        var replacement = Find<ScreenReplacementView>(window, "ScreenReplacementWorkspace");
        var softwareNumber = Find<TextBlock>(window, "SoftwareOriginalNumber");
        var checkSoftware = Find<Button>(window, "CheckSoftwareOriginalButton");
        var softwareRetry = Find<Button>(window, "RetrySoftwareButton");
        var replacementNumber = Find<TextBlock>(replacement, "ReplacementOriginalNumber");
        var replacementRetry = Find<Button>(replacement, "RetryReplacementButton");
        try
        {
            await (Task)type.GetMethod("ReadSoftwareAsync", hidden)!.Invoke(window, [false])!;
            if (phase == "prepare")
            {
                var invite = Find<Button>(window, "InviteSoftwareButton");
                Check(invite.IsVisible && invite.IsEnabled, "the initial real KV maintenance snapshot allows an invitation");
                Click(invite);
                await WaitAsync(() => checkSoftware.IsVisible && checkSoftware.IsEnabled &&
                    journal.Read(softwareScope) is { } entry && Shows(softwareNumber, entry.RequestId),
                    "the lost maintenance acknowledgement did not leave a visible durable original");
                Check(!softwareRetry.IsVisible, "a lost response alone must not allow a retry");
            }
            else if (phase == "other")
            {
                var originalSection = Find<Control>(window, "SoftwareOriginalSection");
                Check(journal.Read(softwareScope) is null && !originalSection.IsVisible && !checkSoftware.IsVisible,
                    "another verified administrator inherited the private maintenance request");
            }
            else
            {
                Check(access.Original.Software is { } original && journal.Read(softwareScope)?.RequestId == original &&
                    Shows(softwareNumber, original) && checkSoftware.IsEnabled && !softwareRetry.IsVisible,
                    "fresh Console must show only the original maintenance locator even on the successor device");
                Click(checkSoftware);
                await WaitAsync(() => journal.Read(softwareScope) is null && Shows(softwareNumber, access.Original.Software!.Value),
                    "the successor's screen could not verify the prior maintenance receipt by exact ID");
                Check(!softwareRetry.IsVisible, "a resolved prior maintenance operation cannot be replayed");
            }

            await replacement.OpenAsync(client, access.SchoolId, access.Binding, "隔离换机审核", journal);
            if (phase == "prepare")
            {
                string approval = $"ScreenReplacementApprove-{access.PairingId:D}";
                var button = replacement.GetLogicalDescendants().OfType<Button>().SingleOrDefault(row =>
                    Avalonia.Automation.AutomationProperties.GetAutomationId(row) == approval);
                Check(button is { IsEnabled: true }, "the real request can be explicitly reviewed: " +
                    Find<TextBlock>(replacement, "ReplacementStatus").Text);
                Click(button!);
                var confirm = Find<Button>(replacement, "ConfirmReplacementButton");
                Check(confirm.IsVisible && confirm.IsEnabled, "approval requires confirming the original replacement target");
                Click(confirm);
                await WaitAsync(() => Find<Button>(replacement, "RefreshReplacementButton").IsEnabled &&
                    journal.Read(replacementScope) is { } entry && Shows(replacementNumber, entry.RequestId),
                    "the lost approval acknowledgement did not leave its original locator");
                Check(!replacementRetry.IsVisible, "an unavailable review receipt cannot allow a retry");
                Console.WriteLine("DEVICE_OPERATIONS_READY");
                await Task.Delay(Timeout.Infinite, token);
            }
            else if (phase == "other")
            {
                Check(journal.Read(replacementScope) is null && !replacementNumber.IsVisible,
                    "another verified administrator inherited the private replacement approval");
                Console.WriteLine("PASS separate administrator saw neither pending request.");
            }
            else
            {
                Check(access.Original.Replacement is { } review && journal.Read(replacementScope) is null &&
                    Shows(replacementNumber, review) && !replacementRetry.IsVisible,
                    "reopened review must show its original approval independently of the new occupant");
                Check(Find<TextBlock>(replacement, "ReplacementLatestText").Text?.Contains(access.DeviceId, StringComparison.Ordinal) == true,
                    "the actual successor remains visible separately from the earlier decision");
                Console.WriteLine("PASS replacement decision and maintenance acceptance recovered in a fresh Console process.");
            }
        }
        finally
        {
            replacement.Reset();
            type.GetMethod("CloseSoftwareMaintenance", hidden)!.Invoke(window, null);
            type.GetField("_client", hidden)!.SetValue(window, null);
            window.Close();
        }

        static bool Shows(TextBlock label, Guid id) =>
            label.IsVisible && label.Text?.Contains(id.ToString("D"), StringComparison.OrdinalIgnoreCase) == true;

        async Task WaitAsync(Func<bool> ready, string message)
        {
            for (int tries = 0; tries < 240; tries++)
            {
                if (ready()) return;
                await Task.Delay(25, token);
            }
            throw new InvalidOperationException(message);
        }
    }
}
