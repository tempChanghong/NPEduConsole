using System.Diagnostics;
using System.Net;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.ApplicationLifetimes;
using Avalonia.Threading;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Http;
using Microsoft.Extensions.Logging;
using NPEduConsole.App;
using NPEduConsole.Core;

internal static partial class Program
{
    private sealed class ManualTimeProvider(DateTimeOffset utcNow) : TimeProvider
    {
        private long _timestamp = Stopwatch.GetTimestamp();
        private DateTimeOffset _utcNow = utcNow;

        public override long TimestampFrequency => Stopwatch.Frequency;
        public override long GetTimestamp() => Interlocked.Read(ref _timestamp);
        public override DateTimeOffset GetUtcNow() => _utcNow;

        public void Advance(TimeSpan by)
        {
            Interlocked.Add(ref _timestamp, (long)(by.TotalSeconds * Stopwatch.Frequency));
            _utcNow += by;
        }
    }

    private static int CheckPolicyPendingReceipt()
    {
        int code = 1;
        AppBuilder.Configure<ConsoleApplication>().UsePlatformDetect()
            .AfterSetup(builder => Dispatcher.UIThread.Post(async () =>
            {
                try
                {
                    await VerifyPolicyPendingReceiptAsync();
                    code = 0;
                }
                catch (Exception error)
                {
                    Console.Error.WriteLine(error);
                    code = 2;
                }
                finally
                {
                    ((IClassicDesktopStyleApplicationLifetime)Application.Current!.ApplicationLifetime!).Shutdown(code);
                }
            }))
            .StartWithClassicDesktopLifetime([]);
        return code;
    }

    private static async Task VerifyPolicyPendingReceiptAsync()
    {
        var profile = Directory.CreateTempSubdirectory("npedu-policy-pending-");
        using var fixture = new PolicyReceiptFixture();
        var clock = new ManualTimeProvider(new DateTimeOffset(2026, 1, 6, 8, 0, 0, TimeSpan.Zero));
        try
        {
            fixture.AccountId = "account-a";
            using var clientA = new ConsoleClient(fixture.Origin);
            var schools = await clientA.LoginAsync("LOCAL", "admin", "pin", CancellationToken.None);
            var school = schools.Single(row => row.Id == "school-a");
            var ownerA = await clientA.IdentifyDeviceOperationOwnerAsync(CancellationToken.None);
            Check(ownerA.AccountId == "account-a", "the fixture account identity is verified by the client");
            var store = new PolicyPendingReceiptStore(profile.FullName);

            await VerifyFreshnessAndDraftSafeRefreshAsync(clientA, school, store, clock);

            await VerifyOperationRestartAsync(profile.FullName, fixture, ownerA);

            var classroomScope = new PolicyPendingScope(ownerA.Server, ownerA.AccountId, "school-a", "classroom-action");
            var lostClassroomId = Guid.NewGuid();
            fixture.ClassroomReceipt = lostClassroomId;
            Check(store.Reserve(PendingClassroom(ownerA, lostClassroomId, clock.GetUtcNow())),
                "lost classroom response records its lookup metadata before the write");
            VerifyStoreIsolation(profile, classroomScope, lostClassroomId);

            using (var relogin = new ConsoleClient(fixture.Origin))
            {
                await relogin.LoginAsync("LOCAL", "admin", "pin", CancellationToken.None);
                var restart = new ClassroomActionPolicyView.Pending();
                var reopened = new ClassroomActionPolicyView(relogin, school, restart, new PolicyPendingReceiptStore(profile.FullName), clock);
                await reopened.StartAsync();
                var reopenedStatus = Find<TextBlock>(reopened, "ActionPolicyStatus");
                await Until(() => reopenedStatus.Text?.Contains(lostClassroomId.ToString("D")) == true,
                    "classroom request restored after restart and same-account re-login");
                Check(Find<Button>(reopened, "ActionPolicyReadReceipt").IsVisible &&
                    !Find<Button>(reopened, "ActionPolicyRetry").IsVisible, "restored classroom lookup is read-only");
                reopened.End();
            }
            Check(store.Read(classroomScope)?.RequestId == lostClassroomId, "leaving the page keeps the durable classroom lookup");

            fixture.AccountId = "account-b";
            using (var clientB = new ConsoleClient(fixture.Origin))
            {
                await clientB.LoginAsync("LOCAL", "admin", "pin", CancellationToken.None);
                var ownerB = await clientB.IdentifyDeviceOperationOwnerAsync(CancellationToken.None);
                Check(ownerB.AccountId == "account-b", "the second account is identified separately");
                var otherPending = new ClassroomActionPolicyView.Pending();
                var other = new ClassroomActionPolicyView(clientB, school, otherPending, store, clock);
                await other.StartAsync();
                await Until(() => Find<ComboBox>(other, "ActionPolicyTarget").Items.Count > 0, "second account catalog");
                Check(otherPending.Write is null && !Find<Button>(other, "ActionPolicyReadReceipt").IsVisible,
                    "another account at the same school cannot see the first account's pending request");
                Check(store.Read(classroomScope)?.RequestId == lostClassroomId, "another account cannot delete the first account's entry");
                Check(!store.Remove(new PolicyPendingScope(ownerB.Server, ownerB.AccountId, "school-a", "classroom-action"), lostClassroomId),
                    "a different account cannot remove the original lookup");
                other.End();
            }

            fixture.AccountId = "account-a";
            var resolving = new ClassroomActionPolicyView.Pending();
            var receiptView = new ClassroomActionPolicyView(clientA, school, resolving, store, clock);
            await receiptView.StartAsync();
            await Until(() => Find<Button>(receiptView, "ActionPolicyReadReceipt").IsVisible, "restored classroom lookup action");
            Click(Find<Button>(receiptView, "ActionPolicyReadReceipt"));
            await Until(() => Find<TextBlock>(receiptView, "ActionPolicyStatus").Text?.Contains("本人已发布") == true,
                "the exact original classroom request resolves");
            Check(store.Read(classroomScope) is null, "a terminal classroom receipt clears the durable lookup");
            receiptView.End();

            var websiteScope = new PolicyPendingScope(ownerA.Server, ownerA.AccountId, "school-a", "website-policy");
            var lostWebsiteId = Guid.NewGuid();
            fixture.WebsiteReceipt = lostWebsiteId;
            Check(store.Reserve(PendingWebsite(ownerA, lostWebsiteId, clock.GetUtcNow())),
                "lost website response records its lookup metadata");
            fixture.DenyWebsiteCatalog = true;
            bool accessLost = false;
            var losingPending = new WebsitePolicyView.Pending
            {
                Value = new WebsitePolicyView.Write(lostWebsiteId, new ClassroomActionTarget("term-a", "GRADE", "grade-a"),
                    null, "", ScopeLabel: "高二 · 年级默认", TermLabel: "秋季学期")
            };
            var losing = new WebsitePolicyView(clientA, school, losingPending, store);
            losing.AccessLost += _ => accessLost = true;
            await losing.StartAsync();
            Check(accessLost && losingPending.Value is null, "authorization loss clears only the in-memory pending state");
            Check(store.Read(websiteScope)?.RequestId == lostWebsiteId, "authorization loss preserves the durable website lookup");

            fixture.DenyWebsiteCatalog = false;
            var resumedPending = new WebsitePolicyView.Pending();
            var resumed = new WebsitePolicyView(clientA, school, resumedPending, store);
            await resumed.StartAsync();
            var feedback = Find<TextBlock>(resumed, "Feedback");
            await Until(() => feedback.Text?.Contains(lostWebsiteId.ToString("D")) == true, "website request restored after access returns");
            Check(Find<Button>(resumed, "ReceiptButton").IsVisible && !Find<Button>(resumed, "PublishButton").IsVisible,
                "restored website lookup is read-only");
            Click(Find<Button>(resumed, "ReceiptButton"));
            await Until(() => feedback.Text?.Contains("学校配置已保存") == true, "the exact original website receipt resolves");
            Check(store.Read(websiteScope) is null, "a terminal website receipt clears the durable lookup");
            resumed.End();

            var explicitId = Guid.NewGuid();
            Check(store.Reserve(PendingWebsite(ownerA, explicitId, clock.GetUtcNow())), "explicit clear record can be restored");
            var explicitPending = new WebsitePolicyView.Pending();
            var explicitView = new WebsitePolicyView(clientA, school, explicitPending, store);
            await explicitView.StartAsync();
            await Until(() => explicitPending.Value is not null, "explicit clear record restored");
            Click(Find<Button>(explicitView, "ForgetPendingButton"));
            Check(explicitPending.Value is null && store.Read(websiteScope) is null, "an explicit clear removes only the stored lookup");
            explicitView.End();

            Check(store.Reserve(PendingClassroom(ownerA, Guid.NewGuid(), clock.GetUtcNow())) &&
                store.Reserve(PendingWebsite(ownerA, Guid.NewGuid(), clock.GetUtcNow())), "seed unreadable policy records");
            var damaged = Directory.GetFiles(Path.Combine(profile.FullName, "policy-pending-receipts"), "*.json");
            foreach (var file in damaged) File.WriteAllText(file, "{");
            var classroom = new ClassroomActionPolicyView(clientA, school, new(), store, clock);
            var website = new WebsitePolicyView(clientA, school, new(), store);
            await classroom.StartAsync();
            await website.StartAsync();
            Check(Find<TextBlock>(classroom, "ReceiptStorageWarning").IsVisible && !Find<Button>(classroom, "ActionPolicyApply").IsEnabled &&
                Find<TextBlock>(website, "ReceiptStorageWarning").IsVisible && !Find<Button>(website, "PublishButton").IsEnabled &&
                damaged.All(file => File.ReadAllText(file) == "{"), "warn on damaged records without overwriting or publishing");
            classroom.End();
            website.End();

            Console.WriteLine("PASS policy, management and field receipts: exact-ID restart/re-login recovery, account isolation, " +
                "LoseAccess preservation, terminal cleanup and 90s receipt freshness with draft-safe refresh.");
        }
        finally
        {
            if (profile.Parent?.FullName == Path.TrimEndingDirectorySeparator(Path.GetFullPath(Path.GetTempPath())) &&
                profile.Name.StartsWith("npedu-policy-pending-", StringComparison.Ordinal))
                profile.Delete(recursive: true);
        }
    }

    private static async Task VerifyOperationRestartAsync(string path, PolicyReceiptFixture fixture, DeviceOperationOwner owner)
    {
        var accounts = new AccountOperationJournal(path);
        var accountKey = new DeviceOperationScope(owner.Server, owner.AccountId, "school-a", "", "management-account");
        var reset = new AccountOperationEntry(Guid.NewGuid(), "RESET_PIN", "member", null);
        var devices = new DeviceOperationJournal(path);
        var device = Guid.NewGuid();
        var scope = new DeviceFieldScope("school-a", "term-a", "class-a", "front", device.ToString("D"));
        var deviceKey = DeviceFieldActionView.JournalKey(owner, scope);
        var revoke = new DeviceOperationEntry(Guid.NewGuid(), device, 3, Action: "REVOKE");
        Check(accounts.Reserve(accountKey, reset) && devices.Reserve(deviceKey, revoke), "reserve original requests");
        Check(!accounts.Reserve(accountKey, reset with { RequestId = Guid.NewGuid() }) &&
            accounts.Read(accountKey with { AccountId = "other" }) is null &&
            devices.Read(DeviceFieldActionView.JournalKey(owner, scope with { BindingId = "rear" })) is null &&
            !devices.Remove(deviceKey, Guid.NewGuid()), "isolate original actor and physical screen");

        foreach (bool found in new[] { false, true })
        {
            using var client = new ConsoleClient(fixture.Origin);
            var school = (await client.LoginAsync("LOCAL", "admin", "pin", CancellationToken.None)).Single();
            fixture.ReturnOperations = found;
            var management = new SchoolManagementAccountsView(client, school, null) { Journal = new(path) };
            var current = scope with { DeviceId = found ? "" : Guid.NewGuid().ToString("D") };
            var field = new DeviceFieldActionView(client, current, school.Name, "一班", "前屏", "测试机") { Journal = new(path) };
            await management.StartAsync();
            await field.StartAsync();
            Check(!Find<Button>(field, "FieldRevoke").IsVisible && !Find<Button>(field, "FieldResume").IsVisible &&
                Find<TextBlock>(field, "FieldIdentifiers").Text?.Contains(scope.DeviceId) == true, "read-only after replacement or unpairing");
            Check(fixture.AccountRead == reset.RequestId && fixture.FieldRead == revoke.RequestId, "look up exact request IDs after login");
            Check(!Find<Button>(management, "ManagementRetry").IsVisible && !Find<TextBox>(management, "ManagementRetryPin").IsVisible &&
                !Find<Button>(field, "FieldRetry").IsVisible, "no replay of restored requests");
            Check(Find<Button>(management, "ManagementForget").IsVisible == !found &&
                Find<Button>(field, "FieldForget").IsVisible == !found, $"dismissal after explicit missing receipt {found}: {Find<TextBlock>(management, "ManagementStatus").Text} / {Find<TextBlock>(field, "FieldNotice").Text}");
            Check(management.Changed == found && field.Revoked == found &&
                (accounts.Read(accountKey) is null) == found && (devices.Read(deviceKey) is null) == found, "clear only verified requests");
            management.End();
            field.End();
        }
    }

    private static void VerifyStoreIsolation(DirectoryInfo profile, PolicyPendingScope scope, Guid requestId)
    {
        var reopened = new PolicyPendingReceiptStore(profile.FullName);
        Check(reopened.Read(scope)?.RequestId == requestId, "a fresh store instance restores the exact original request ID");
        Check(reopened.Read(scope with { AccountId = "account-b" }) is null, "another account cannot read the lookup");
        Check(reopened.Read(scope with { SchoolId = "school-b" }) is null, "another school cannot read the lookup");
        Check(reopened.Read(scope with { Origin = "http://127.0.0.1:1/" }) is null, "another origin cannot read the lookup");
        Check(!reopened.Remove(scope with { AccountId = "account-b" }, requestId) && reopened.Read(scope)?.RequestId == requestId,
            "another account cannot delete the original lookup");
        string directory = Path.Combine(profile.FullName, "policy-pending-receipts");
        string stored = File.ReadAllText(Directory.GetFiles(directory, "*.json").Single());
        Check(stored.Contains(requestId.ToString("D")) && !stored.Contains("fixture-access") && !stored.Contains("synthetic-password"),
            "only the minimal non-secret lookup metadata is persisted");
    }

    private static PolicyPendingReceipt PendingClassroom(DeviceOperationOwner owner, Guid requestId, DateTimeOffset createdAt) =>
        new(owner.Server, owner.AccountId, "school-a", "classroom-action", requestId, "term-a", "GRADE", "grade-a",
            "高二 · 年级默认", "秋季学期", "SET_POLICY", null, createdAt);

    private static PolicyPendingReceipt PendingWebsite(DeviceOperationOwner owner, Guid requestId, DateTimeOffset createdAt) =>
        new(owner.Server, owner.AccountId, "school-a", "website-policy", requestId, "term-a", "GRADE", "grade-a",
            "高二 · 年级默认", "秋季学期", "PUBLISH", null, createdAt);

    private sealed class PolicyReceiptFixture : IDisposable
    {
        private static readonly string PolicyId = new('a', 64);
        private static readonly string VersionId = new('b', 64);
        internal static readonly DateTimeOffset ObservedAt = new(2026, 1, 6, 8, 0, 0, TimeSpan.Zero);
        private readonly WebApplication _app;
        private int _classroomScopeReads;

        public string Origin { get; }
        public string AccountId { get; set; } = "account-a";
        public Guid? AccountRead, FieldRead;
        public bool ReturnOperations { get; set; }
        public bool DenyWebsiteCatalog { get; set; }
        public Guid? ClassroomReceipt { get; set; }
        public Guid? WebsiteReceipt { get; set; }

        public PolicyReceiptFixture()
        {
            var builder = WebApplication.CreateSlimBuilder();
            builder.Logging.ClearProviders();
            builder.WebHost.ConfigureKestrel(options => options.Listen(IPAddress.Loopback, 0));
            _app = builder.Build();
            _app.MapPost("/accounts/local/login", () => Envelope(new { access_token = "fixture-access" }));
            _app.MapPost("/accounts/logout", () => Envelope(new { }));
            _app.MapGet("/api/v2/me/schools", () => Envelope(new[]
            {
                new { role = "ADMIN", school = new { id = "school-a", name = "验收学校",
                    terms = new[] { new { id = "term-a", status = "ACTIVE" } } } }
            }));
            _app.MapGet("/api/v2/admin/schools/school-a/management-accounts/requests/{id:guid}", (Guid id) =>
            {
                AccountRead = id;
                return ReturnOperations ? Envelope(new SchoolManagementReceipt(id, "member", "RESET_PIN", null))
                    : Results.Json(new { success = false, code = "MANAGEMENT_ACCOUNT_RECEIPT_NOT_FOUND" }, statusCode: 404);
            });
            _app.MapGet("/api/v2/npep/schools/school-a/devices/{device}/field-actions/requests/{id:guid}", (HttpContext context, string device, Guid id) =>
            {
                FieldRead = id;
                var target = new DeviceFieldTarget("school-a", "term-a", "class-a", "front", device, 3, "测试机", "REVOKED", null);
                return ReturnOperations ? Results.Json(new { success = true, protocolVersion = "0.19", serverTime = DateTimeOffset.UtcNow,
                    requestId = context.Request.Headers["X-Request-Id"].ToString(),
                    data = new DeviceFieldResult(id, "REVOKE", target, ObservedAt, null, null, "REVOKED", null, null) })
                    : Results.Json(new { success = false, protocolVersion = "0.19", serverTime = DateTimeOffset.UtcNow,
                        requestId = context.Request.Headers["X-Request-Id"].ToString(), error = new { code = "FIELD_ACTION_NOT_FOUND" } }, statusCode: 404);
            });
            _app.MapGet("/accounts/profile", () => Envelope(new { id = AccountId }));
            const string actionRoot = "/api/v2/npep/schools/school-a/classroom-action-policy";
            _app.MapGet(actionRoot, (HttpContext context) => Versioned(context, Catalog()));
            _app.MapGet(actionRoot + "/scope/{termId}/{kind}/{scopeId}", (string termId, string kind, string scopeId,
                HttpContext context) => Versioned(context, ClassroomScope(termId, kind, scopeId, NextClassroomObservation())));
            _app.MapGet(actionRoot + "/receipts/{requestId}", (string requestId, HttpContext context) =>
                Guid.TryParse(requestId, out var id) && id == ClassroomReceipt
                    ? Versioned(context, new ClassroomActionReceipt(id, "school-a", "term-a", "grade-a", "GRADE", "SET_POLICY", 1, null, 1))
                    : Results.Json(new { success = false, code = "ACTION_POLICY_RECEIPT_NOT_FOUND" }, statusCode: 404));
            const string websiteRoot = "/api/v2/npep/schools/school-a/website-policy";
            _app.MapGet(websiteRoot, (HttpContext context) => DenyWebsiteCatalog
                ? Results.StatusCode(401) : Versioned(context, Catalog()));
            _app.MapGet(websiteRoot + "/scope/{termId}/{kind}/{scopeId}", (string termId, string kind, string scopeId,
                HttpContext context) => Versioned(context, WebsiteScope(termId, kind, scopeId)));
            _app.MapGet(websiteRoot + "/receipts/{requestId}", (string requestId, HttpContext context) =>
                Guid.TryParse(requestId, out var id) && id == WebsiteReceipt
                    ? Versioned(context, new WebsitePolicyReceipt("school-a", "term-a", "GRADE", "grade-a", id, 1, 1))
                    : Results.Json(new { success = false, code = "WEBSITE_POLICY_RECEIPT_NOT_FOUND" }, statusCode: 404));
            _app.StartAsync().GetAwaiter().GetResult();
            Origin = _app.Urls.Single();
        }

        private DateTimeOffset NextClassroomObservation() => ObservedAt.AddSeconds(_classroomScopeReads++);

        private static object Catalog() => new
        {
            schoolId = "school-a",
            term = new { id = "term-a", name = "秋季学期" },
            grades = new[] { new { id = "grade-a", name = "高二", code = "G2" } },
            rooms = new[] { new { id = "class-a", name = "一班", code = "C1", termId = "term-a", gradeId = "grade-a" } },
            supportsClassroomModeSwitch = true,
            supportsClassroomActionInheritance = true,
            supportsManualStudyPolicy = true,
            supportsManualRecordingPolicy = true,
            supportsManagedUninstallPolicy = true,
            supportsManagedBackgroundPolicy = true,
            supportsStudyBanjianPolicy = true
        };

        private static ClassroomActionScope ClassroomScope(string termId, string kind, string scopeId, DateTimeOffset observedAt) => new(
            "school-a", termId, kind, scopeId, kind == "GRADE" ? "高二" : "一班", null,
            [new ClassroomActionRoom("class-a", "一班", "C1", true, LegacyPolicy(), LegacyPolicy())],
            [new ClassroomActionScreen("class-a", "front", "验收教室前屏", 0, "device-front", "前屏设备", observedAt, true,
                new ClassroomActionDeviceReceipt(1, 1, PolicyId, null,
                    new ClassroomManagedBackgroundReceipt("REGISTERED", "DENY", false)), null, null)],
            []);

        private static ClassroomEffectiveAction LegacyPolicy() => new("LEGACY", null, PolicyId, 0, 0);

        private static WebsitePolicySnapshot WebsiteScope(string termId, string kind, string scopeId) => new(
            "school-a", termId, kind, scopeId, kind == "GRADE" ? "高二" : "一班", null, null,
            [new WebsitePolicyRoom("class-a", "一班", "C1", WebsitePolicy(), WebsitePolicy())], [],
            true, VersionId);

        private static WebsitePolicyEffective WebsitePolicy() => new(1, "school-a", "term-a", "class-a", "NONE", [], PolicyId);

        private static IResult Envelope(object data) => Results.Json(new { success = true, data });

        private static IResult Versioned(HttpContext context, object data) => Results.Json(new
        {
            success = true,
            data,
            protocolVersion = "0.16",
            requestId = context.Request.Headers["X-Request-Id"].ToString(),
            serverTime = data is ClassroomActionScope scope ? scope.Screens[0].ObservedAt!.Value.AddSeconds(85) : DateTimeOffset.UtcNow
        });

        public void Dispose() => Task.Run(async () =>
        {
            using var deadline = new CancellationTokenSource(TimeSpan.FromSeconds(3));
            await _app.StopAsync(deadline.Token);
            await _app.DisposeAsync();
        }).GetAwaiter().GetResult();
    }
}
