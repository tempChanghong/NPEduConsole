using System.IO;
using System.Security;
using System.Security.Cryptography;
using System.Text.Json;

namespace NPEduConsole.App;

internal sealed record DeviceOperationScope(string Server, string AccountId, string SchoolId, string ScreenId, string Kind);

internal sealed record DeviceOperationEntry(Guid RequestId, Guid DeviceId, long BindingRevision, long? ExpectedRevision = null,
    string? Action = null, string? TargetVersion = null, Guid? EnrollmentId = null, Guid? PairingId = null) : IOperationReference;

internal interface IOperationReference { Guid RequestId { get; } }

// The journal locates a request. Only an authorized KV response can establish its outcome.
internal abstract class OperationJournal<T>(string? profilePath, string folder) where T : class, IOperationReference
{
    private const int Limit = 4096;
    private static readonly JsonSerializerOptions Json = new(JsonSerializerDefaults.Web);
    private readonly string? _directory = profilePath is null ? null : Path.Combine(profilePath, folder);
    private readonly Dictionary<DeviceOperationScope, T> _memory = new();

    internal static bool IsAccessError(Exception error) =>
        error is IOException or InvalidDataException or UnauthorizedAccessException or SecurityException;

    public T? Read(DeviceOperationScope scope)
    {
        if (_directory is null) return _memory.GetValueOrDefault(scope);
        var (path, fingerprint) = Location(scope);
        return ReadEntry(path, fingerprint, scope.Kind);
    }

    public bool Reserve(DeviceOperationScope scope, T entry)
    {
        Validate(scope.Kind, entry);
        if (_directory is null) return _memory.TryAdd(scope, entry);
        var (path, fingerprint) = Location(scope);
        Directory.CreateDirectory(_directory);
        using var gate = OpenGate(path);
        if (ReadEntry(path, fingerprint, scope.Kind) is not null) return false;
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

    public bool Remove(DeviceOperationScope scope, Guid requestId)
    {
        if (_directory is null) return _memory.GetValueOrDefault(scope)?.RequestId == requestId && _memory.Remove(scope);
        var (path, fingerprint) = Location(scope);
        if (!Directory.Exists(_directory)) return false;
        using var gate = OpenGate(path);
        if (ReadEntry(path, fingerprint, scope.Kind)?.RequestId != requestId) return false;
        File.Delete(path);
        return true;
    }

    private (string Path, string Fingerprint) Location(DeviceOperationScope scope)
    {
        var fingerprint = Convert.ToHexStringLower(SHA256.HashData(JsonSerializer.SerializeToUtf8Bytes(scope, Json)));
        return (Path.Combine(_directory!, fingerprint + ".json"), fingerprint);
    }

    private static FileStream OpenGate(string path) =>
        new(path + ".lock", FileMode.OpenOrCreate, FileAccess.ReadWrite, FileShare.None);

    private T? ReadEntry(string path, string fingerprint, string kind)
    {
        try
        {
            using var file = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.Read | FileShare.Delete);
            byte[] bytes = new byte[Limit + 1];
            int count = file.ReadAtLeast(bytes, bytes.Length, throwOnEndOfStream: false);
            if (count > Limit) throw new InvalidDataException("Invalid device operation journal size.");
            var stored = JsonSerializer.Deserialize<StoredEntry>(bytes.AsSpan(0, count), Json);
            if (stored?.Fingerprint != fingerprint || stored.Entry is not { } entry)
                throw new InvalidDataException("Invalid device operation journal scope.");
            Validate(kind, entry);
            return entry;
        }
        catch (FileNotFoundException) { return null; }
        catch (DirectoryNotFoundException) { return null; }
        catch (JsonException error) { throw new InvalidDataException("Invalid device operation journal record.", error); }
    }

    protected abstract void Validate(string kind, T entry);
    private sealed record StoredEntry(string Fingerprint, T Entry);
}

internal sealed class DeviceOperationJournal(string? profilePath)
    : OperationJournal<DeviceOperationEntry>(profilePath, "device-operation-recovery")
{
    protected override void Validate(string kind, DeviceOperationEntry entry)
    {
        var valid = kind switch
        {
            "software-maintenance" => entry.ExpectedRevision is >= 0 && entry.PairingId is null &&
                entry.Action is "ENROLL" or "APPROVE" or "CANCEL" or "WITHDRAW_INVITATION" &&
                (entry.Action == "APPROVE" ? entry.TargetVersion is { Length: > 0 and <= 32 } : entry.TargetVersion is null) &&
                (entry.Action == "WITHDRAW_INVITATION" ? entry.EnrollmentId is { } id && id != Guid.Empty : entry.EnrollmentId is null),
            "field-action" => entry.Action is "RESUME" or "REVOKE" && entry.ExpectedRevision is null &&
                entry.TargetVersion is null && entry.EnrollmentId is null && entry.PairingId is null,
            "screen-replacement" => entry.PairingId is { } pairing && pairing != Guid.Empty &&
                entry.Action is "APPROVE" or "REJECT" && entry.ExpectedRevision is null &&
                entry.TargetVersion is null && entry.EnrollmentId is null,
            _ => false
        };
        if (!valid || entry.RequestId == Guid.Empty || entry.DeviceId == Guid.Empty || entry.BindingRevision < 0)
            throw new InvalidDataException("Invalid device operation journal record.");
    }
}

internal sealed record AccountOperationEntry(Guid RequestId, string Action, string? AccountId, string? Role) : IOperationReference;

internal sealed class AccountOperationJournal(string? profilePath)
    : OperationJournal<AccountOperationEntry>(profilePath, "account-operation-recovery")
{
    protected override void Validate(string kind, AccountOperationEntry entry)
    {
        bool create = entry.Action == "CREATE";
        if (kind != "management-account" || entry.RequestId == Guid.Empty ||
            entry.Action is not ("CREATE" or "ROLE" or "RESET_PIN" or "REMOVE" or "ENABLE" or "DISABLE") ||
            (create ? entry.AccountId is not null : string.IsNullOrWhiteSpace(entry.AccountId) || entry.AccountId.Length > 191) ||
            (entry.Action is "CREATE" or "ROLE" ? entry.Role is not ("ADMIN" or "OWNER" or "VIEWER" or "MANAGER") : entry.Role is not null))
            throw new InvalidDataException("Invalid account operation reference.");
    }
}
