using System.Collections.Concurrent;
using System.Reflection;
using System.Text.Json;
using Avalonia.Controls;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Http;
using Microsoft.Extensions.Logging;
using NPEduConsole.App;
using NPEduConsole.Core;

internal static partial class Program
{
    private enum OriginalSoftwareReply { Unavailable, Refused, Generic404, WrongAction, Missing, Accepted, DelayedAccepted }

    private static async Task ExerciseSoftwareWriteRetryAsync(CancellationToken token)
    {
        const string school = "retry-school", front = "front", rear = "rear";
        const string first = "f0000000-0000-4000-8000-000000000001", second = "b0000000-0000-4000-8000-000000000002",
            rebound = "f0000000-0000-4000-8000-000000000003";
        const string route = "/api/v2/npep/schools/" + school + "/devices/{device}/software-update";
        var writes = new ConcurrentQueue<(string Device, Guid Id, string Body)>();
        var checks = new ConcurrentQueue<(string Device, string Binding, string BindingRevision, string Revision, Guid Id)>();
        var releaseFirstWrite = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var releaseOldReceipt = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var invitation = Guid.NewGuid();
        int snapshotA = 1, writesB = 0, legacyStatus = 0, receiptReply = (int)OriginalSoftwareReply.Unavailable;
        var builder = WebApplication.CreateSlimBuilder();
        builder.Logging.ClearProviders();
        builder.WebHost.UseUrls("http://127.0.0.1:0");
        await using var service = builder.Build();

        service.MapPost("/accounts/local/login", async (HttpContext context) =>
        {
            using var data = await JsonDocument.ParseAsync(context.Request.Body, cancellationToken: context.RequestAborted);
            return Standard(new { access_token = "fixture.session." + data.RootElement.GetProperty("username").GetString() });
        });
        service.MapGet("/api/v2/me/schools", () => Standard(new[]
        {
            new { role = "OWNER", school = new { id = school, name = "Fixture school", terms = Array.Empty<object>() } }
        }));
        service.MapGet("/accounts/profile", (HttpContext context) => Standard(new
        {
            id = context.Request.Headers.Authorization.ToString().EndsWith("owner-b", StringComparison.Ordinal) ? "fixture-b" : "fixture-a"
        }));
        service.MapGet(route, (HttpContext context, string device) => Native(context, Volatile.Read(ref legacyStatus) == 1
            ? Status(device) with { BindingId = null, BindingRevision = null }
            : Status(device)));
        service.MapPost(route, async (HttpContext context, string device) =>
        {
            using var body = await JsonDocument.ParseAsync(context.Request.Body, cancellationToken: context.RequestAborted);
            var id = Guid.Parse(context.Request.Headers["X-Request-Id"].ToString());
            writes.Enqueue((device, id, body.RootElement.GetRawText()));
            if (device == first) await releaseFirstWrite.Task.WaitAsync(context.RequestAborted);
            if (device != second || Interlocked.Increment(ref writesB) == 1) return Results.StatusCode(503);
            return Native(context, Status(second) with { Revision = 2, Enrollment = "INVITED", EnrollmentId = invitation, Managed = false });
        });
        service.MapGet(route + "/receipts/{id:guid}", async (HttpContext context, string device, Guid id) =>
        {
            string binding = context.Request.Query["bindingId"].ToString();
            string bindingRevision = context.Request.Query["bindingRevision"].ToString();
            string revision = context.Request.Query["expectedRevision"].ToString();
            checks.Enqueue((device, binding, bindingRevision, revision, id));
            var reply = (OriginalSoftwareReply)Volatile.Read(ref receiptReply);
            if (reply == OriginalSoftwareReply.DelayedAccepted) await releaseOldReceipt.Task;
            if (reply == OriginalSoftwareReply.Unavailable) return Results.StatusCode(503);
            if (reply == OriginalSoftwareReply.Refused) return Results.StatusCode(403);
            if (reply == OriginalSoftwareReply.Generic404) return Results.NotFound();
            var missing = reply == OriginalSoftwareReply.Missing;
            return Native(context, new SoftwareUpdateOriginalReceipt(missing ? "MISSING" : "ACCEPTED", school, binding, Guid.Parse(device),
                long.Parse(bindingRevision), id, long.Parse(revision), missing ? null : 2,
                missing ? null : reply == OriginalSoftwareReply.WrongAction ? "CANCEL" : "ENROLL"));
        });
        await service.StartAsync(token);

        string profile = Path.Combine(Path.GetTempPath(), "NPEduConsole.C04." + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(profile);
        using var client = await SignIn("owner-a");
        using var reopenedClient = await SignIn("owner-a");
        using var otherOwner = await SignIn("owner-b");
        var firstWindow = Setup(client);
        var reopenedWindow = Setup(reopenedClient);
        var otherWindow = Setup(otherOwner);
        try
        {
            await Select(firstWindow, first, front);
            Check(Invite(firstWindow).IsEnabled, "screen A starts eligible for a new invitation");
            Click(Invite(firstWindow));
            await WaitUntil(() => writes.Count == 1, "initial A write");
            var original = writes.Single();
            await Select(firstWindow, second, rear);
            Check(Invite(firstWindow).IsEnabled && !Original(firstWindow).IsVisible, "A in-flight request leaked to screen B");
            releaseFirstWrite.TrySetResult();
            await Select(firstWindow, first, front);
            await WaitUntil(() => Original(firstWindow).IsVisible && Verify(firstWindow).IsEnabled, "A ready to verify");
            Check(Number(firstWindow).Contains(original.Id.ToString("D")) && !Invite(firstWindow).IsEnabled &&
                !Retry(firstWindow).IsVisible && writes.Count == 1, "late A response did not keep the original pending");

            Volatile.Write(ref snapshotA, 2);
            await Refresh(firstWindow);
            Check(VisibleStatus(firstWindow)?.Revision == 2 && Number(firstWindow).Contains(original.Id.ToString("D")) &&
                !Invite(firstWindow).IsEnabled && !Retry(firstWindow).IsVisible && writes.Count == 1,
                "a newer unrelated maintenance revision must not retire or retry the original");
            await Select(reopenedWindow, first, front);
            Check(Original(reopenedWindow).IsVisible && Number(reopenedWindow).Contains(original.Id.ToString("D")) &&
                !Invite(reopenedWindow).IsEnabled, "fresh client and window did not restore the original from the same profile");
            await Select(otherWindow, first, front);
            Check(!Original(otherWindow).IsVisible && Invite(otherWindow).IsEnabled, "a second account inherited the first account's original");

            Volatile.Write(ref legacyStatus, 1);
            await Select(otherWindow, second, rear);
            Check(VisibleStatus(otherWindow) is not null && Invite(otherWindow).IsVisible && !Invite(otherWindow).IsEnabled,
                "status without binding proof must stay readable while new writes are blocked");
            Click(Invite(otherWindow));
            Check(writes.Count == 1, "legacy status without binding proof let an invitation reach the server");
            Volatile.Write(ref legacyStatus, 0);

            string unusableProfile = Path.Combine(profile, "not-a-directory");
            File.WriteAllText(unusableProfile, "fixture");
            var blockedWindow = Setup(reopenedClient, unusableProfile);
            try
            {
                await Select(blockedWindow, second, rear);
                Click(Invite(blockedWindow));
                Check(writes.Count == 1 && Find<TextBlock>(blockedWindow, "SoftwareMaintenanceFeedback").Text?.Contains("本次未发送") == true,
                    "a journal reservation failure must block the POST");
            }
            finally { Close(blockedWindow); }

            string damagedProfile = Path.Combine(profile, "damaged");
            var owner = await reopenedClient.IdentifyDeviceOperationOwnerAsync(token);
            var damagedScope = new DeviceOperationScope(owner.Server, owner.AccountId, school, rear, "software-maintenance");
            var damagedJournal = new DeviceOperationJournal(damagedProfile);
            Check(damagedJournal.Reserve(damagedScope, new DeviceOperationEntry(Guid.NewGuid(), Guid.Parse(second), 7, 1, "ENROLL")),
                "could not create the damaged-record fixture");
            var entryFile = Directory.GetFiles(damagedProfile, "*.json", SearchOption.AllDirectories).Single();
            File.WriteAllText(entryFile, "{");
            var damagedWindow = Setup(reopenedClient, damagedProfile);
            try
            {
                await Select(damagedWindow, second, rear);
                Check(VisibleStatus(damagedWindow) is not null && !Invite(damagedWindow).IsEnabled && !Verify(damagedWindow).IsVisible &&
                    Find<TextBlock>(damagedWindow, "SoftwareMaintenanceFeedback").Text?.Contains("写入暂不可用") == true && writes.Count == 1,
                    "a damaged recovery record must keep status readable and prevent a second write");
            }
            finally { Close(damagedWindow); }

            foreach (var reply in new[] { OriginalSoftwareReply.Unavailable, OriginalSoftwareReply.Refused,
                OriginalSoftwareReply.Generic404, OriginalSoftwareReply.WrongAction })
            {
                Volatile.Write(ref receiptReply, (int)reply);
                await VerifyAsync(reopenedWindow);
                Check(Number(reopenedWindow).Contains(original.Id.ToString("D")) && !Invite(reopenedWindow).IsEnabled &&
                    !Retry(reopenedWindow).IsVisible && writes.Count == 1, "unknown, refused or mismatched proof unlocked a write");
            }
            Volatile.Write(ref receiptReply, (int)OriginalSoftwareReply.DelayedAccepted);
            var oldRead = VerifyAsync(reopenedWindow);
            await WaitUntil(() => checks.Count == 5, "A receipt GET reached fixture");
            await Select(reopenedWindow, second, rear);
            releaseOldReceipt.TrySetResult();
            await oldRead;
            Check(!Original(reopenedWindow).IsVisible && Invite(reopenedWindow).IsEnabled, "late A proof overwrote the selected B state");
            await Select(reopenedWindow, rebound, front);
            Check(Original(reopenedWindow).IsVisible && Heading(reopenedWindow).Contains("原设备绑定") &&
                Number(reopenedWindow).Contains(original.Id.ToString("D")) &&
                VisibleStatus(reopenedWindow) is { Revision: 1, BindingRevision: 6 } && !Invite(reopenedWindow).IsEnabled,
                "new binding did not display the old operation as historical alongside independent current status");
            Volatile.Write(ref receiptReply, (int)OriginalSoftwareReply.Missing);
            await VerifyAsync(reopenedWindow);
            Check(checks.Last() == (first, front, "5", "1", original.Id) && !Retry(reopenedWindow).IsVisible &&
                !Invite(reopenedWindow).IsEnabled, "missing proof for the old binding authorized a retry on the replacement device");
            Volatile.Write(ref receiptReply, (int)OriginalSoftwareReply.Accepted);
            await VerifyAsync(reopenedWindow);
            Check(checks.Last() == (first, front, "5", "1", original.Id) && Heading(reopenedWindow).Contains("原设备绑定") &&
                Detail(reopenedWindow).Contains("学校已接受原申请") && VisibleStatus(reopenedWindow) is { Revision: 1, BindingRevision: 6 } &&
                writes.Count == 1, "historical acceptance replaced the rebound current snapshot or replayed a mutation");
            Console.WriteLine("PASS fresh profile recovery, account A/B fence, late response isolation and old binding acceptance beside current status");

            await Select(reopenedWindow, second, rear);
            Click(Invite(reopenedWindow));
            await WaitUntil(() => writes.Count == 2 && Verify(reopenedWindow).IsEnabled, "B pending after lost write");
            var originalB = writes.Last();
            await Refresh(reopenedWindow);
            Check(!Retry(reopenedWindow).IsVisible && writes.Count == 2, "mere current status refresh authorized a retry");
            Volatile.Write(ref receiptReply, (int)OriginalSoftwareReply.Missing);
            await VerifyAsync(reopenedWindow);
            Check(Retry(reopenedWindow).IsVisible && Retry(reopenedWindow).IsEnabled, "authoritative matching MISSING did not permit explicit replay");
            Volatile.Write(ref receiptReply, (int)OriginalSoftwareReply.Unavailable);
            await VerifyAsync(reopenedWindow);
            Check(!Retry(reopenedWindow).IsVisible && !Invite(reopenedWindow).IsEnabled, "later inconclusive read left prior replay usable");
            Volatile.Write(ref receiptReply, (int)OriginalSoftwareReply.Missing);
            await VerifyAsync(reopenedWindow);
            Click(Retry(reopenedWindow));
            await WaitUntil(() => writes.Count == 3 && !Retry(reopenedWindow).IsVisible && VisibleStatus(reopenedWindow)?.Revision == 3,
                "explicit replay returns to current revision");
            using var envelope = JsonDocument.Parse(originalB.Body);
            Check(writes.Last() == originalB && envelope.RootElement.GetProperty("bindingId").GetString() == rear &&
                envelope.RootElement.GetProperty("bindingRevision").GetInt64() == 7 &&
                Detail(reopenedWindow).Contains("学校已接受原申请"), "same-ID replay changed the fenced request body or lost independent acceptance");
            Console.WriteLine("PASS only authoritative MISSING with fresh exact binding permits manual same-body replay");
        }
        finally
        {
            releaseFirstWrite.TrySetCanceled();
            releaseOldReceipt.TrySetResult();
            Close(firstWindow); Close(reopenedWindow); Close(otherWindow);
            Directory.Delete(profile, recursive: true);
        }

        SoftwareUpdate Status(string device)
        {
            int revision = device == first ? Volatile.Read(ref snapshotA) : device == second && Volatile.Read(ref writesB) >= 2 ? 3 : 1;
            return new("NPEduTools", revision == 3, revision == 3 ? "MANAGED" : "UNMANAGED", revision == 3 ? invitation : null,
                revision, [], null, null, null)
            {
                BindingId = device == second ? rear : front,
                BindingRevision = device == first ? 5 : device == second ? 7 : 6
            };
        }
        async Task<ConsoleClient> SignIn(string user)
        {
            var result = new ConsoleClient(service.Urls.Single());
            await result.LoginAsync("FIXTURE", user, "fixture-only", token);
            return result;
        }
        MainWindow Setup(ConsoleClient connected, string? journalPath = null)
        {
            var window = new MainWindow(null, journalPath ?? profile);
            Field("_client").SetValue(window, connected);
            Field("_school").SetValue(window, new School(school, "Fixture school"));
            return window;
        }
        async Task Select(MainWindow window, string device, string binding)
        {
            Close(window);
            var selection = typeof(MainWindow).GetNestedType("DeviceSelection", BindingFlags.NonPublic)!;
            Field("_device").SetValue(window, Activator.CreateInstance(selection, binding, binding, new Device(device, device, "ONLINE", null)));
            Find<Control>(window, "SoftwareMaintenanceCard").IsVisible = true;
            await (Task)Method("ReadSoftwareAsync").Invoke(window, [false])!;
        }
        static void Close(MainWindow window) => Method("CloseSoftwareMaintenance").Invoke(window, null);
        static Task Refresh(MainWindow window) => (Task)Method("ReadSoftwareAsync").Invoke(window, [true])!;
        static Task VerifyAsync(MainWindow window) => (Task)Method("CheckSoftwareOriginalAsync").Invoke(window, null)!;
        static SoftwareUpdate? VisibleStatus(MainWindow window) => (SoftwareUpdate?)Field("_software").GetValue(window);
        static Button Invite(MainWindow window) => Find<Button>(window, "InviteSoftwareButton");
        static Button Retry(MainWindow window) => Find<Button>(window, "RetrySoftwareButton");
        static Button Verify(MainWindow window) => Find<Button>(window, "CheckSoftwareOriginalButton");
        static Control Original(MainWindow window) => Find<Control>(window, "SoftwareOriginalSection");
        static string Number(MainWindow window) => Find<TextBlock>(window, "SoftwareOriginalNumber").Text ?? "";
        static string Heading(MainWindow window) => Find<TextBlock>(window, "SoftwareOriginalHeading").Text ?? "";
        static string Detail(MainWindow window) => Find<TextBlock>(window, "SoftwareOriginalDetail").Text ?? "";
        static FieldInfo Field(string name) => typeof(MainWindow).GetField(name, BindingFlags.NonPublic | BindingFlags.Instance)!;
        static MethodInfo Method(string name) => typeof(MainWindow).GetMethod(name, BindingFlags.NonPublic | BindingFlags.Instance)!;
        static IResult Standard(object data) => Results.Json(new { success = true, data });
        static IResult Native(HttpContext context, object data) => Results.Json(new
        {
            protocolVersion = "0.18", requestId = context.Request.Headers["X-Request-Id"].ToString(), serverTime = DateTimeOffset.UtcNow, data
        });
        async Task WaitUntil(Func<bool> condition, string message)
        {
            using var limit = CancellationTokenSource.CreateLinkedTokenSource(token);
            limit.CancelAfter(TimeSpan.FromSeconds(4));
            try { while (!condition()) await Task.Delay(15, limit.Token); }
            catch (OperationCanceledException) { throw new TimeoutException(message); }
        }
    }
}
