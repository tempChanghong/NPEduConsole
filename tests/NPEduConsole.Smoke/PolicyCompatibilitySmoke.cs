using System.Text.Json;
using NPEduConsole.Core;

internal static class PolicyCompatibilitySmoke
{
    private sealed record Fixture(string Origin, string SchoolId, string SchoolCode, string Pin,
        string TermId, string GradeId, string ClassId, string NeighborId, string FrontId, string RearId,
        Guid CommittedRequestId, Guid MissingRequestId);

    public static async Task RunAsync(string path)
    {
        var fixture = JsonSerializer.Deserialize<Fixture>(await File.ReadAllTextAsync(path), JsonSerializerOptions.Web)
            ?? throw new InvalidDataException("Expected a policy fixture.");
        if (!new Uri(fixture.Origin).IsLoopback)
            throw new InvalidDataException("Policy compatibility tests require a loopback fixture.");
        using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(45));
        var ct = timeout.Token;
        using var client = new ConsoleClient(fixture.Origin);
        var schools = await client.LoginAsync(fixture.SchoolCode, "admin", fixture.Pin, ct);
        Check(schools.Any(school => school.Id == fixture.SchoolId), "The fixture administrator signed into the test school.");

        var grade = new ClassroomActionTarget(fixture.TermId, "GRADE", fixture.GradeId);
        var room = new ClassroomActionTarget(fixture.TermId, "CLASS", fixture.ClassId);
        var catalog = await client.GetClassroomActionCatalogAsync(fixture.SchoolId, ct);
        Check(catalog.SupportsManagedUninstallPolicy && catalog.Term?.Id == fixture.TermId, "KV advertises the active schema 6 catalog.");
        var gradeScope = await client.GetClassroomActionScopeAsync(fixture.SchoolId, grade, ct);
        var inherited = gradeScope.Rooms.Single(row => row.Id == fixture.NeighborId).Before;
        Check(gradeScope.SavedActions?.UninstallTools?.Mode == "DENY" && inherited.Source == "GRADE" &&
            inherited.Actions?.UninstallTools?.Mode == "DENY" && inherited.ActionOrigins?.UninstallTools == "GRADE",
            "The Console parsed the grade source and the inherited schema 6 uninstall rule.");
        var classScope = await client.GetClassroomActionScopeAsync(fixture.SchoolId, room, ct);
        var effective = classScope.Rooms.Single().Before;
        Check(classScope.SavedClassActionOverrides?.UninstallTools?.Rule is { Mode: "VERIFY", Factor: "USB" } &&
            effective.Actions?.UninstallTools is { Mode: "VERIFY", Factor: "USB" } && effective.ActionOrigins?.UninstallTools == "CLASS" &&
            effective.Actions?.ExitBackground?.Mode == "DENY" && effective.ActionOrigins?.ExitBackground == "GRADE",
            "The class uninstall exception preserves the inherited runtime rule.");
        var front = classScope.Screens.Single(screen => screen.BindingId == fixture.FrontId);
        var rear = classScope.Screens.Single(screen => screen.BindingId == fixture.RearId);
        Check(front.DeviceId is not null && front.ObservationCurrent &&
            front.LastApplied is { SchemaVersion: 5 } applied && applied.PolicyId == effective.PolicyId &&
            applied.Revision >= effective.RequiredRevision && front.Observed == applied,
            "The front screen's real schema 5 receipt matches its effective schema 6 scope.");
        Check(rear.DeviceId is not null && !rear.ObservationCurrent && rear.LastApplied is null,
            "The rear screen has no observed receipt and cannot inherit the front screen's result.");
        Console.WriteLine("PASS C01: Console parsed the real schema 6 grade and class scope, inheritance, uninstall and independent screen receipts.");

        var original = new[] { "committed-policy.invalid" };
        var preview = await client.PreviewWebsitePolicyAsync(fixture.SchoolId, room, original, ct);
        Check(preview.CanApply, "The committed path has an applicable preview.");
        Task<WebsitePolicyReceipt> Publish(string[] hosts, string version, Guid requestId) =>
            client.ApplyWebsitePolicyAsync(fixture.SchoolId, room, hosts, version, requestId, ct);
        Task<WebsitePolicyReceipt> Receipt(Guid requestId) =>
            client.GetWebsitePolicyReceiptAsync(fixture.SchoolId, room, requestId, ct);

        await ExpectFailure(() => Publish(original, preview.Version, fixture.CommittedRequestId), 502, null);
        await ExpectFailure(() => Receipt(fixture.CommittedRequestId), 503, null);
        var committed = await Receipt(fixture.CommittedRequestId);
        Check(committed.RequestId == fixture.CommittedRequestId && committed.ChangedClasses == 1,
            "An unavailable lookup leaves the original operation unresolved until its actual receipt can be read.");

        var replacement = new[] { "retried-policy.invalid" };
        var retryPreview = await client.PreviewWebsitePolicyAsync(fixture.SchoolId, room, replacement, ct);
        Check(retryPreview.CanApply, "The missing path has an applicable preview.");
        await ExpectFailure(() => Publish(replacement, retryPreview.Version, fixture.MissingRequestId), 502, null);
        await ExpectFailure(() => Receipt(fixture.MissingRequestId), 404, "WEBSITE_POLICY_RECEIPT_NOT_FOUND");
        var explicitRetry = await Publish(replacement, retryPreview.Version, fixture.MissingRequestId);
        Check(explicitRetry.RequestId == fixture.MissingRequestId && explicitRetry.Revision == committed.Revision + 1 &&
            explicitRetry == await Receipt(fixture.MissingRequestId),
            "Confirmed missing receipts allow the same request to be explicitly sent and read by original ID.");
        Console.WriteLine("PASS C02: live original-ID receipts distinguish committed, confirmed missing and temporarily unavailable.");
    }

    private static async Task ExpectFailure(Func<Task<WebsitePolicyReceipt>> request, int status, string? code)
    {
        try { await request(); }
        catch (ConsoleApiException error) when (error.StatusCode == status)
        {
            Check(error.Code == code, $"Expected HTTP {status} to preserve {code ?? "<no business code>"}, got {error.Code ?? "<no business code>"}.");
            return;
        }
        throw new InvalidOperationException($"Expected HTTP {status}.");
    }

    private static void Check(bool condition, string message)
    {
        if (!condition) throw new InvalidOperationException(message);
    }
}
