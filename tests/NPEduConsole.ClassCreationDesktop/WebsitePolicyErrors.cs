using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Http;
using Microsoft.Extensions.Logging;
using NPEduConsole.Core;

internal static partial class Program
{
    private static async Task<int> CheckWebsitePolicyErrorsAsync()
    {
        const string school = "website-school";
        const string path = "/api/v2/npep/schools/" + school + "/website-policy";
        var target = new ClassroomActionTarget("term", "GRADE", "grade");
        var missing = Guid.NewGuid();
        var unrelated = Guid.NewGuid();
        var wrongProtocol = Guid.NewGuid();
        var plain404 = Guid.NewGuid();
        var wrongStatus = Guid.NewGuid();
        var denied = Guid.NewGuid();
        using var deadline = new CancellationTokenSource(TimeSpan.FromSeconds(15));
        var ct = deadline.Token;
        var builder = WebApplication.CreateSlimBuilder();
        builder.Logging.ClearProviders();
        builder.WebHost.UseUrls("http://127.0.0.1:0");
        await using var service = builder.Build();
        service.MapPost("/accounts/local/login", () => Results.Json(new { success = true, data = new { access_token = "fixture.account.token" } }));
        service.MapGet("/api/v2/me/schools", () => Results.Json(new
        {
            success = true,
            data = new[] { new { role = "OWNER", school = new { id = school, name = "Fixture school", terms = Array.Empty<object>() } } }
        }));
        service.MapGet(path + "/receipts/{id:guid}", (HttpContext context, Guid id) => id == plain404
            ? Results.NotFound()
            : Error(context, id == wrongStatus ? 409 : id == denied ? 403 : 404,
                "WEBSITE_POLICY_RECEIPT_NOT_FOUND", id == unrelated ? Guid.NewGuid().ToString("D") : null,
                id == wrongProtocol ? "0.15" : "0.16"));
        service.MapPost(path + "/preview", (HttpContext context) => Error(context, 400,
            context.Request.Headers["X-NPEP-Website-Policy-Timing"] == "1" ? "WEBSITE_POLICY_INVALID_TIMING" : "WEBSITE_POLICY_INVALID_HOSTS"));
        service.MapPost(path, (HttpContext context) => Error(context, 409, "WEBSITE_POLICY_STALE"));
        await service.StartAsync(ct);

        using var client = new ConsoleClient(service.Urls.Single());
        await client.LoginAsync("FIXTURE", "owner", "fixture-only", ct);
        await Expect(404, "WEBSITE_POLICY_RECEIPT_NOT_FOUND", () => client.GetWebsitePolicyReceiptAsync(school, target, missing, ct));
        foreach (var id in new[] { unrelated, wrongProtocol, plain404 })
            await Expect(404, null, () => client.GetWebsitePolicyReceiptAsync(school, target, id, ct));
        await Expect(409, null, () => client.GetWebsitePolicyReceiptAsync(school, target, wrongStatus, ct));
        await Expect(403, null, () => client.GetWebsitePolicyReceiptAsync(school, target, denied, ct));
        await Expect(400, "WEBSITE_POLICY_INVALID_HOSTS", () => client.PreviewWebsitePolicyAsync(school, target, ["invalid"], ct));
        var timed = new WebsitePolicyDraft([new("example.org", "INVALID")], "BLOCK");
        await Expect(400, "WEBSITE_POLICY_INVALID_TIMING", () => client.PreviewTimedWebsitePolicyAsync(school, target, timed, ct));
        await Expect(409, "WEBSITE_POLICY_STALE",
            () => client.ApplyWebsitePolicyAsync(school, target, ["example.org"], new string('a', 64), missing, ct));
        Console.WriteLine("PASS website policy receipt, validation, and stale response contracts");
        return 0;

        static IResult Error(HttpContext context, int status, string code, string? requestId = null, string protocolVersion = "0.16") =>
            Results.Json(new { protocolVersion, requestId = requestId ?? context.Request.Headers["X-Request-Id"].ToString(),
                serverTime = DateTimeOffset.UtcNow, error = new { code } }, statusCode: status);

        static async Task Expect(int status, string? code, Func<Task> send)
        {
            try { await send(); }
            catch (ConsoleApiException error)
            {
                Check(error.StatusCode == status && error.Code == code,
                    $"Expected HTTP {status} and code {code ?? "(none)"}, got {error.StatusCode} and {error.Code ?? "(none)"}.");
                return;
            }
            throw new InvalidOperationException($"Expected HTTP {status} and an error.");
        }
    }
}
