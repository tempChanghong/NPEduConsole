using System.IO;
using System.Security;
using System.Security.Cryptography;
using System.Text.Json;

namespace NPEduConsole.App;

// Only a minimal lookup record is persisted. The original request payload, credentials and policy rules
// are never written here; an authorized KV read remains the only way to establish the outcome.
internal sealed record PolicyPendingScope(string Origin, string AccountId, string SchoolId, string PolicyKind);

internal sealed record PolicyPendingReceipt(
    string Origin, string AccountId, string SchoolId, string PolicyKind, Guid RequestId,
    string TermId, string ScopeKind, string ScopeId, string? ScopeLabel, string? TermLabel,
    string ActionKind, string? KeyId, DateTimeOffset CreatedAt)
{
    internal PolicyPendingScope Scope => new(Origin, AccountId, SchoolId, PolicyKind);
}

internal sealed class PolicyPendingReceiptStore(string? profilePath)
{
    private const int Limit = 4096;
    private static readonly JsonSerializerOptions Json = new(JsonSerializerDefaults.Web);
    private readonly string? _directory = profilePath is null ? null : Path.Combine(profilePath, "policy-pending-receipts");
    private readonly Dictionary<PolicyPendingScope, PolicyPendingReceipt> _memory = new();

    internal static bool IsAccessError(Exception error) =>
        error is IOException or InvalidDataException or UnauthorizedAccessException or SecurityException;

    public PolicyPendingReceipt? Read(PolicyPendingScope scope)
    {
        ValidateScope(scope);
        if (_directory is null) return _memory.GetValueOrDefault(scope);
        var (path, fingerprint) = Location(scope);
        return ReadEntry(path, fingerprint, scope);
    }

    public bool Reserve(PolicyPendingReceipt entry)
    {
        Validate(entry);
        var scope = entry.Scope;
        if (_directory is null)
        {
            if (_memory.TryGetValue(scope, out var existing)) return existing.RequestId == entry.RequestId;
            _memory.Add(scope, entry);
            return true;
        }
        var (path, fingerprint) = Location(scope);
        Directory.CreateDirectory(_directory!);
        using var gate = OpenGate(path);
        if (ReadEntry(path, fingerprint, scope) is { } current) return current.RequestId == entry.RequestId;
        var temporary = path + "." + Guid.NewGuid().ToString("N") + ".tmp";
        try
        {
            using (var file = new FileStream(temporary, FileMode.CreateNew, FileAccess.Write, FileShare.None))
            {
                JsonSerializer.Serialize(file, new StoredEntry(fingerprint, entry), Json);
                file.Flush(flushToDisk: true);
            }
            File.Move(temporary, path);
            return true;
        }
        finally { File.Delete(temporary); }
    }

    public bool Remove(PolicyPendingScope scope, Guid requestId)
    {
        ValidateScope(scope);
        if (requestId == Guid.Empty) return false;
        if (_directory is null)
            return _memory.TryGetValue(scope, out var memory) && memory.RequestId == requestId && _memory.Remove(scope);
        var (path, fingerprint) = Location(scope);
        if (!Directory.Exists(_directory)) return false;
        using var gate = OpenGate(path);
        if (ReadEntry(path, fingerprint, scope)?.RequestId != requestId) return false;
        File.Delete(path);
        return true;
    }

    private (string Path, string Fingerprint) Location(PolicyPendingScope scope)
    {
        var fingerprint = Convert.ToHexStringLower(SHA256.HashData(JsonSerializer.SerializeToUtf8Bytes(scope, Json)));
        return (Path.Combine(_directory!, fingerprint + ".json"), fingerprint);
    }

    private static FileStream OpenGate(string path) =>
        new(path + ".lock", FileMode.OpenOrCreate, FileAccess.ReadWrite, FileShare.None);

    private static PolicyPendingReceipt? ReadEntry(string path, string fingerprint, PolicyPendingScope scope)
    {
        try
        {
            using var file = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.Read | FileShare.Delete);
            byte[] bytes = new byte[Limit + 1];
            int count = file.ReadAtLeast(bytes, bytes.Length, throwOnEndOfStream: false);
            if (count > Limit) throw new InvalidDataException("Invalid policy pending receipt size.");
            var stored = JsonSerializer.Deserialize<StoredEntry>(bytes.AsSpan(0, count), Json);
            if (stored?.Fingerprint != fingerprint || stored.Entry is not { } entry || entry.Scope != scope)
                throw new InvalidDataException("Invalid policy pending receipt scope.");
            Validate(entry);
            return entry;
        }
        catch (FileNotFoundException) { return null; }
        catch (DirectoryNotFoundException) { return null; }
        catch (JsonException error) { throw new InvalidDataException("Invalid policy pending receipt record.", error); }
    }

    private static void ValidateScope(PolicyPendingScope scope)
    {
        if (!ValidText(scope.Origin, 512) || !ValidOrigin(scope.Origin) || !ValidText(scope.AccountId, 191) ||
            !ValidText(scope.SchoolId, 191) ||
            (scope.PolicyKind != "classroom-action" && scope.PolicyKind != "website-policy"))
            throw new InvalidDataException("Invalid policy pending receipt scope.");
    }

    private static void Validate(PolicyPendingReceipt entry)
    {
        ValidateScope(entry.Scope);
        bool keyValid = entry.KeyId is null || Guid.TryParseExact(entry.KeyId, "D", out _);
        bool actionValid = entry.PolicyKind == "classroom-action"
            ? (entry.ActionKind is "SET_POLICY" or "REGISTER_USB" or "REVOKE_USB") &&
                (entry.ActionKind == "SET_POLICY" ? entry.KeyId is null : entry.KeyId is not null)
            : entry.ActionKind == "PUBLISH" && entry.KeyId is null;
        if (entry.RequestId == Guid.Empty || !ValidText(entry.TermId, 191) ||
            (entry.ScopeKind != "GRADE" && entry.ScopeKind != "CLASS") || !ValidText(entry.ScopeId, 191) ||
            entry.ScopeLabel is { Length: > 256 } || entry.TermLabel is { Length: > 256 } ||
            !ValidText(entry.ActionKind, 32) || !keyValid || !actionValid || entry.CreatedAt == default)
            throw new InvalidDataException("Invalid policy pending receipt record.");
    }

    private static bool ValidText(string? value, int maximum) => !string.IsNullOrWhiteSpace(value) && value.Length <= maximum;

    private static bool ValidOrigin(string origin) =>
        Uri.TryCreate(origin, UriKind.Absolute, out var uri) && (uri.Scheme == "http" || uri.Scheme == "https") &&
        uri.UserInfo.Length == 0 && uri.Query.Length == 0 && uri.Fragment.Length == 0 &&
        origin.EndsWith('/') && string.Equals(origin, uri.AbsoluteUri, StringComparison.Ordinal);

    private sealed record StoredEntry(string Fingerprint, PolicyPendingReceipt Entry);
}
