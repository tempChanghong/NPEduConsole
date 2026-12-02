namespace NPEduConsole.Core;

public sealed record DeviceOperationOwner(string Server, string AccountId);

public sealed partial class ConsoleClient
{
    private sealed record AccountProfileId(string Id);

    public async Task<DeviceOperationOwner> IdentifyDeviceOperationOwnerAsync(CancellationToken ct)
    {
        var session = CurrentSession;
        var accountId = session.VerifiedAccountId;
        if (accountId is null)
        {
            var profile = await RequestAsync<AccountProfileId>(HttpMethod.Get, "accounts/profile", session.Token, ct);
            CheckCreationSession(session, ct);
            if (string.IsNullOrWhiteSpace(profile.Id) || profile.Id.Length > 191)
                throw InvalidResponse();
            accountId = session.VerifyAccount(profile.Id);
            if (accountId != profile.Id) throw InvalidResponse();
        }
        CheckCreationSession(session, ct);
        return new(_http.BaseAddress!.AbsoluteUri, accountId);
    }
}
