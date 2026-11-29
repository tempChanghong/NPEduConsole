namespace NPEduConsole.Core;

public sealed record CredentialProgress(Guid RequestId, string SchoolId, string Kind, string TermId, string ScopeKind,
    string ScopeId, long Revision, bool HasSnapshot, IReadOnlyList<CredentialProgressScreen> Screens, string? ScopeName = null);

public sealed record CredentialProgressScreen(string ClassName, string BindingName, string Status, DateTimeOffset? ObservedAt);

public sealed partial class ConsoleClient
{
    public async Task<CredentialProgress> ReadCredentialProgressAsync(string schoolId, Guid requestId, CancellationToken ct)
    {
        ArgumentOutOfRangeException.ThrowIfEqual(requestId, Guid.Empty);
        var session = CurrentSession;
        var path = $"{ConnectionSchool(schoolId)}/classroom-credential-progress/{requestId:D}";
        var progress = await RequestAsync<CredentialProgress>(HttpMethod.Get, path, session.Token, ct, version: "0.16");
        EnsureConnectionSession(session, ct);
        if (progress.RequestId != requestId || progress.SchoolId != schoolId ||
            progress.Kind is not ("ROTATE_PASSWORD" or "REVOKE_USB") ||
            progress.ScopeKind is not ("GRADE" or "CLASS") || progress.Kind == "ROTATE_PASSWORD" && progress.ScopeKind != "CLASS" ||
            string.IsNullOrWhiteSpace(progress.TermId) || string.IsNullOrWhiteSpace(progress.ScopeId) || progress.Revision < 1 ||
            progress.Screens is null || !progress.HasSnapshot && progress.Screens.Count > 0 ||
            progress.Screens.Any(screen => screen is null || string.IsNullOrWhiteSpace(screen.ClassName) ||
                string.IsNullOrWhiteSpace(screen.BindingName) ||
                screen.Status is not ("APPLIED" or "SUPERSEDED" or "WAITING" or "ERROR" or "REBOUND" or "UNPAIRED") ||
                (screen.Status is "APPLIED" or "SUPERSEDED" or "ERROR") && screen.ObservedAt is null))
            throw InvalidResponse();
        return progress;
    }
}
