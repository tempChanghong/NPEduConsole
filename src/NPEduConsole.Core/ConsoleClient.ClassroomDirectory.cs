namespace NPEduConsole.Core;

public sealed class ClassroomDirectory
{
    internal ClassroomDirectory(Guid sessionId, string schoolId, string? termId, IReadOnlyList<Classroom> rooms) =>
        (SessionId, SchoolId, TermId, Rooms) = (sessionId, schoolId, termId, rooms);

    internal Guid SessionId { get; }
    internal string SchoolId { get; }
    public string? TermId { get; }
    public IReadOnlyList<Classroom> Rooms { get; }
}

public sealed partial class ConsoleClient
{
    private const string ClassroomDeviceOverviewVersion = "0.1";
    private const string ClassroomDeviceOverviewQuery = "/device-overview?limit=100";

    public async Task<IReadOnlyList<Classroom>> GetClassroomsAsync(string schoolId, CancellationToken ct)
    {
        var directory = await GetClassroomDirectoryAsync(schoolId, ct);
        return await ReadClassroomDeviceEvidenceAsync(directory, ct);
    }

    public async Task<ClassroomDirectory> GetClassroomDirectoryAsync(string schoolId, CancellationToken ct)
    {
        var session = CurrentSession;
        var token = session.Token;
        var path = "api/v2/admin/schools/" + Segment(schoolId);
        // Screen registrations check the current school grant even when no term is active.
        var screens = await RequestAsync<ScreenRow[]>(HttpMethod.Get, path + "/classroom-screens", token, ct);
        var memberships = await MembershipsAsync(token, ct);
        var membership = memberships.FirstOrDefault(m => m.School.Id == schoolId && IsAdministrator(m));
        if (membership is null) throw new ConsoleApiException(403, "当前账号已无权查看该学校。", "SCHOOL_ADMIN_REQUIRED");
        var term = membership.School.Terms.FirstOrDefault(t => t.Status == "ACTIVE");
        if (term is null)
        {
            CheckCreationSession(session, ct);
            return new(session.Id, schoolId, null, []);
        }

        var structure = await RequestAsync<Structure>(HttpMethod.Get, path + "/academic-structure?termId=" + Segment(term.Id), token, ct);
        if (structure.Term.Id != term.Id || structure.Term.Status != "ACTIVE")
            throw new ConsoleApiException(409, "学校已切换学期，请刷新班级列表。");

        var byClass = RequireNonNullRows(screens).Where(screen => screen.SchoolId == schoolId && screen.AdministrativeClassId is not null)
            .ToLookup(screen => screen.AdministrativeClassId!);
        var rooms = RequireNonNullRows(structure.AdministrativeClasses).Where(room => room.IsActive).Select(room =>
        {
            var bindings = byClass[room.Id];
            var registered = bindings.Where(screen => screen.IsActive).Select(screen => new Screen(screen.Id, screen.Name, [])
            {
                DeviceOverviewPending = true,
                DeviceOverviewUnavailable = true,
                BindingRevision = screen.NpepBindingRevision
            }).ToArray();
            return new Classroom(room.Id, room.Name, room.Grade?.Name, Array.AsReadOnly(registered))
            {
                TermId = term.Id,
                GradeId = room.Grade?.Id,
                Code = room.Code,
                HasInactiveScreens = bindings.Any(screen => !screen.IsActive),
                DeviceOverviewPending = true
            };
        }).ToArray();
        CheckCreationSession(session, ct);
        return new(session.Id, schoolId, term.Id, Array.AsReadOnly(rooms));
    }

    public async Task<IReadOnlyList<Classroom>> ReadClassroomDeviceEvidenceAsync(ClassroomDirectory directory, CancellationToken ct)
    {
        var session = CurrentSession;
        if (session.Id != directory.SessionId)
            throw new ConsoleApiException(401, "登录会话已改变，请重新登录。");
        ct.ThrowIfCancellationRequested();
        if (directory.TermId is not { } termId || directory.Rooms.Count == 0) return directory.Rooms;

        var devices = await ReadOptionalDevicesAsync(directory.SchoolId, session.Token, ct);
        CheckCreationSession(session, ct);
        var byScreen = (devices ?? []).ToLookup(device => device.ScreenBindingId);
        var rooms = directory.Rooms.Select(room => room with
        {
            Screens = Array.AsReadOnly(room.Screens.Select(screen => WithDeviceEvidence(room, screen)).ToArray()),
            DeviceOverviewPending = false,
            FirstScreen = devices is not null && room.Screens.Count == 0 && !room.HasInactiveScreens
                ? new(session.Id, directory.SchoolId, termId, room.Id) : null
        }).ToArray();
        return Array.AsReadOnly(rooms);

        Screen WithDeviceEvidence(Classroom room, Screen screen)
        {
            var rows = byScreen[screen.Id];
            bool unavailable = devices is null || rows.Any(device =>
                device.AdministrativeClassId != room.Id || device.BindingRevision != screen.BindingRevision);
            return screen with
            {
                Devices = unavailable ? [] : Array.AsReadOnly(rows.Select(device =>
                    new Device(device.DeviceId, device.DeviceName, device.Connectivity, device.LastSeenAt)).ToArray()),
                DeviceOverviewPending = false,
                DeviceOverviewUnavailable = unavailable
            };
        }
    }

    private async Task<List<DeviceRow>?> ReadOptionalDevicesAsync(string schoolId, string token, CancellationToken ct)
    {
        try { return await ReadDevicesAsync(schoolId, token, ct); }
        catch (ConsoleApiException ex) when (ex.StatusCode != 401 && ex is not { StatusCode: 403, Code: "SCHOOL_ADMIN_REQUIRED" })
        {
            // Registrations remain authoritative when a page of native device evidence is unavailable.
            return null;
        }
    }

    private async Task<List<DeviceRow>> ReadDevicesAsync(string schoolId, string token, CancellationToken ct)
    {
        var devices = new List<DeviceRow>();
        var path = "api/v2/npep/schools/" + Segment(schoolId) + ClassroomDeviceOverviewQuery;
        string? cursor = null;
        do
        {
            var url = cursor is null ? path : path + "&cursor=" + Segment(cursor);
            var page = await RequestAsync<OverviewPage>(HttpMethod.Get, url, token, ct, version: ClassroomDeviceOverviewVersion);
            devices.AddRange(RequireNonNullRows(page.Items).Where(device => device.SchoolId == schoolId && device.State == "ACTIVE" && !device.BindingChanged));
            if (page.NextCursor is not null && (!Guid.TryParseExact(page.NextCursor, "D", out _) ||
                string.CompareOrdinal(page.NextCursor, cursor) <= 0))
                throw InvalidResponse();
            cursor = page.NextCursor;
        } while (cursor is not null);
        return devices;
    }

    private static async Task<bool> ReadClassroomDeviceScopeDenialAsync(HttpResponseMessage response, string requestId, CancellationToken ct)
    {
        try
        {
            var envelope = await ReadEnvelopeAsync(response.Content, ct);
            return envelope is { ProtocolVersion: ClassroomDeviceOverviewVersion, ServerTime: not null, Error.Code: "SCHOOL_ADMIN_REQUIRED" } &&
                envelope.RequestId == requestId;
        }
        catch (System.Text.Json.JsonException) { return false; }
    }
}
