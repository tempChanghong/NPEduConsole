using System.Diagnostics;
using System.Globalization;
using System.Text.Json.Serialization;

namespace NPEduConsole.Core;

public sealed partial class ConsoleClient
{
    private const long MaxSoftwareRevision = 9007199254740991;

    public Task<SoftwareUpdate> GetSoftwareUpdateAsync(string schoolId, string deviceId, CancellationToken ct) =>
        RequestSoftwareUpdateAsync(HttpMethod.Get, CurrentSession, schoolId, deviceId, ct);

    public async Task<SoftwareUpdateOriginalReceipt> GetSoftwareUpdateReceiptAsync(string schoolId, Guid deviceId,
        string bindingId, long bindingRevision, long expectedRevision, Guid requestId, CancellationToken ct)
    {
        if (deviceId == Guid.Empty || requestId == Guid.Empty || string.IsNullOrWhiteSpace(bindingId) ||
            bindingRevision is < 1 or > MaxSoftwareRevision || expectedRevision is < 0 or > MaxSoftwareRevision)
            throw new ArgumentException("软件维护原操作的编号或绑定范围无效。");

        var session = CurrentSession;
        string path = SoftwareUpdatePath(schoolId, deviceId.ToString("D")) + $"/receipts/{requestId:D}" +
            $"?bindingId={Segment(bindingId)}&bindingRevision={bindingRevision.ToString(CultureInfo.InvariantCulture)}" +
            $"&expectedRevision={expectedRevision.ToString(CultureInfo.InvariantCulture)}";
        var receipt = ReadData<SoftwareUpdateOriginalReceipt>(await SendAsync(HttpMethod.Get, path, session.Token, ct, "0.18"));
        CheckCreationSession(session, ct);
        if (receipt.SchoolId != schoolId || receipt.DeviceId != deviceId || receipt.BindingId != bindingId ||
            receipt.BindingRevision != bindingRevision || receipt.RequestId != requestId || receipt.ExpectedRevision != expectedRevision)
            throw InvalidResponse();
        bool valid = receipt.State switch
        {
            "MISSING" => receipt.Revision is null && receipt.Action is null && receipt.TargetVersion is null && receipt.EnrollmentId is null,
            "ACCEPTED" => receipt.Revision is { } revision && revision == expectedRevision + 1 && revision <= MaxSoftwareRevision &&
                (receipt.Action switch
                {
                    "ENROLL" or "CANCEL" => receipt.TargetVersion is null && receipt.EnrollmentId is null,
                    "APPROVE" => SoftwareRelease.Parse(receipt.TargetVersion) is not null && receipt.EnrollmentId is null,
                    "WITHDRAW_INVITATION" => receipt.TargetVersion is null && receipt.EnrollmentId is { } id && id != Guid.Empty,
                    _ => false
                }),
            _ => false
        };
        if (!valid) throw InvalidResponse();
        return receipt;
    }

    public async Task<SoftwareUpdate> SetSoftwareUpdateAsync(SoftwareUpdate snapshot, SoftwareUpdateAction action,
        string? targetVersion, Guid requestId, CancellationToken ct)
    {
        var session = CurrentSession;
        if (snapshot.Scope is not { } scope || scope.SessionId != session.Id)
            throw new ConsoleApiException(409, "请在当前账号下重新读取这台设备的软件维护状态。", "SNAPSHOT_CHANGED");

        string operation = action switch
        {
            SoftwareUpdateAction.Enroll when snapshot.CanInvite && targetVersion is null => "ENROLL",
            SoftwareUpdateAction.Approve when snapshot.EligibleReleases.Any(release => release.Version == targetVersion) => "APPROVE",
            SoftwareUpdateAction.Cancel when snapshot.CanCancel && targetVersion is null => "CANCEL",
            SoftwareUpdateAction.WithdrawInvitation when snapshot.CanWithdraw && targetVersion is null => "WITHDRAW_INVITATION",
            _ => throw new ConsoleApiException(409, "当前设备状态不允许此操作，请刷新并核对。", "INVALID_UPDATE_ACTION")
        };
        if (requestId == Guid.Empty)
            throw new ConsoleApiException(400, "维护操作缺少请求标识。", "INVALID_UPDATE_ACTION");

        var body = new SoftwareUpdateWrite(requestId, snapshot.Revision, operation, targetVersion,
            action == SoftwareUpdateAction.WithdrawInvitation ? snapshot.EnrollmentId : null, snapshot.BindingId, snapshot.BindingRevision);
        try
        {
            var saved = await RequestSoftwareUpdateAsync(HttpMethod.Post, session, scope.SchoolId, scope.DeviceId, ct, body);
            if (saved.Revision <= snapshot.Revision || !MatchesSoftwareUpdate(saved, body) ||
                snapshot.BindingRevision is not null && (saved.BindingId != snapshot.BindingId || saved.BindingRevision != snapshot.BindingRevision))
                throw InvalidResponse();
            return saved;
        }
        catch (ConsoleApiException ex) when (ex.StatusCode is 0 or 408 or >= 500)
        {
            throw new ConsoleApiException(ex.StatusCode, "学校是否接受本次操作尚未确认。请先刷新软件维护状态。",
                "UPDATE_UNCONFIRMED");
        }
    }

    private static bool MatchesSoftwareUpdate(SoftwareUpdate saved, SoftwareUpdateWrite request) => request.Action switch
    {
        "ENROLL" => saved.Enrollment is "INVITED" or "MANAGED" && saved.EnrollmentId is not null,
        "APPROVE" => saved.Plan?.TargetVersion == request.TargetVersion,
        "CANCEL" => saved.Plan?.State == "CANCELLED",
        "WITHDRAW_INVITATION" => saved.CanInvite,
        _ => false
    };

    private async Task<SoftwareUpdate> RequestSoftwareUpdateAsync(HttpMethod method, Session session, string schoolId,
        string deviceId, CancellationToken ct, SoftwareUpdateWrite? body = null)
    {
        var startedAt = DateTimeOffset.UtcNow;
        long started = Stopwatch.GetTimestamp();
        var schoolPath = $"api/v2/npep/schools/{Segment(schoolId)}";
        var path = SoftwareUpdatePath(schoolId, deviceId);
        Envelope envelope;
        try
        {
            envelope = await SendAsync(method, path, session.Token, ct, "0.18", body, body?.RequestId);
        }
        catch (ConsoleApiException ex) when (ex.StatusCode == 401)
        {
            await RequestAsync<OverviewPage>(HttpMethod.Get, schoolPath + "/device-overview?limit=1", session.Token, ct, version: "0.1");
            throw new ConsoleApiException(409, "这台设备的绑定已改变或已过期，请刷新班级列表。");
        }

        var status = ReadData<SoftwareUpdate>(envelope);
        CheckCreationSession(session, ct);
        if (status.Product != "NPEduTools" || status.Revision is < 0 or > MaxSoftwareRevision ||
            (status.BindingId is null) != (status.BindingRevision is null) ||
            status.BindingId is not null && string.IsNullOrWhiteSpace(status.BindingId) ||
            status.BindingRevision is <= 0 or > MaxSoftwareRevision ||
            (status.ObservedVersion is not null && SoftwareRelease.Parse(status.ObservedVersion) is null) ||
            status.Catalog is null || status.Catalog.Any(release => release is null || SoftwareRelease.Parse(release.Version) is null) ||
            status.Plan is { } plan && SoftwareRelease.Parse(plan.TargetVersion) is null)
            throw InvalidResponse();
        return status with
        {
            Scope = new SoftwareUpdateScope(session.Id, schoolId, deviceId),
            PilotRead = method == HttpMethod.Get ? new SoftwarePilotRead(startedAt, started) : null
        };
    }

    private static string SoftwareUpdatePath(string schoolId, string deviceId) =>
        $"api/v2/npep/schools/{Segment(schoolId)}/devices/{Segment(deviceId)}/software-update";

    private sealed record SoftwareUpdateWrite(Guid RequestId, long ExpectedRevision, string Action,
        [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] string? TargetVersion,
        [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] Guid? EnrollmentId,
        [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] string? BindingId,
        [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] long? BindingRevision);
}
