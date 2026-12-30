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
        var registrations = RequestAsync<ScreenRow[]>(HttpMethod.Get, path + "/classroom-screens", token, ct);
        var grants = MembershipsAsync(token, ct);
        var reads = Task.WhenAll(registrations, grants);
        try { await reads; }
        catch (Exception) when (reads.Exception is not null)
        {
            // A faster transport error must not hide a concurrent revocation or expired login.
            CheckCreationSession(session, ct);
            var errors = reads.Exception.InnerExceptions.OfType<ConsoleApiException>();
            if (errors.Any(error => error.StatusCode == 401))
                throw new ConsoleApiException(401, "登录已过期，请重新登录。");
            if (errors.Any(error => error.Code == "SCHOOL_ADMIN_REQUIRED") ||
                grants.IsCompletedSuccessfully && !(await grants).Any(m => m.School.Id == schoolId && IsAdministrator(m)))
                throw new ConsoleApiException(403, "当前账号已无权查看该学校。", "SCHOOL_ADMIN_REQUIRED");
            throw;
        }
        CheckCreationSession(session, ct);
        var screens = await registrations;
        var memberships = await grants;
        var membership = memberships.FirstOrDefault(m => m.School.Id == schoolId && IsAdministrator(m));
        if (membership is null) throw new ConsoleApiException(403, "当前账号已无权查看该学校。", "SCHOOL_ADMIN_REQUIRED");
        var term = membership.School.Terms.FirstOrDefault(t => t.Status == "ACTIVE");
        if (term is null)
        {
            CheckCreationSession(session, ct);
            return new(session.Id, schoolId, null, []);
        }

        var classes = await ReadActiveClassesAsync(session, schoolId, term.Id, ct);

        var byClass = RequireNonNullRows(screens).Where(screen => screen.SchoolId == schoolId && screen.AdministrativeClassId is not null)
            .ToLookup(screen => screen.AdministrativeClassId!);
        var rooms = classes.Select(room =>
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

    // Teaching and staffing already have an authorized current term. They need no screen or device data.
    public async Task<IReadOnlyList<Classroom>> GetAcademicClassesAsync(ClassCreationContext context, CancellationToken ct)
    {
        var session = CurrentSession;
        if (session.Id != context.SessionId) throw new ConsoleApiException(409, "登录账号已切换，请重新载入班级。", "SNAPSHOT_CHANGED");
        if (context.TermId is not { } term || context.IsSpecifiedTerm) throw InvalidResponse();
        var classes = await ReadActiveClassesAsync(session, context.SchoolId, term, ct);
        return classes.Select(row => new Classroom(row.Id, row.Name, row.Grade?.Name, [])
        {
            TermId = term, GradeId = row.Grade?.Id, Code = row.Code
        }).ToArray();
    }

    private async Task<ClassRow[]> ReadActiveClassesAsync(Session session, string schoolId, string termId, CancellationToken ct)
    {
        string url = $"api/v2/admin/schools/{Segment(schoolId)}/academic-structure?termId={Segment(termId)}";
        var structure = await RequestAsync<Structure>(HttpMethod.Get, url, session.Token, ct);
        CheckCreationSession(session, ct);
        if (structure.Term is not { Status: "ACTIVE" } || structure.Term.Id != termId)
            throw new ConsoleApiException(409, "学校已切换学期，请刷新班级列表。");
        return RequireNonNullRows(structure.AdministrativeClasses).Where(room => room.IsActive).ToArray();
    }

    public async Task<IReadOnlyList<Classroom>> ReadClassroomDeviceEvidenceAsync(ClassroomDirectory directory, CancellationToken ct)
    {
        var session = CurrentSession;
        if (session.Id != directory.SessionId)
            throw new ConsoleApiException(401, "登录会话已改变，请重新登录。");
        ct.ThrowIfCancellationRequested();
        if (directory.TermId is not { } termId || directory.Rooms.Count == 0) return directory.Rooms;

        var (devices, failedPage) = await ReadOptionalDevicesAsync(directory.SchoolId, session, ct);
        CheckCreationSession(session, ct);
        var byScreen = (devices ?? []).ToLookup(device => device.ScreenBindingId);
        var rooms = directory.Rooms.Select(room => room with
        {
            Screens = Array.AsReadOnly(room.Screens.Select(screen => WithDeviceEvidence(room, screen)).ToArray()),
            DeviceOverviewPending = false,
            DeviceOverviewFailedPage = failedPage,
            FirstScreen = devices is not null && room.Screens.Count == 0 && !room.HasInactiveScreens
                ? new(session.Id, directory.SchoolId, termId, room.Id) : null
        }).ToArray();
        return Array.AsReadOnly(rooms);

        Screen WithDeviceEvidence(Classroom room, Screen screen)
        {
            var rows = byScreen[screen.Id];
            bool unavailable = devices is null || rows.Any(device =>
                device.BindingChanged || device.AdministrativeClassId != room.Id || device.BindingRevision != screen.BindingRevision);
            return screen with
            {
                Devices = unavailable ? [] : Array.AsReadOnly(rows.Select(device =>
                    new Device(device.DeviceId, device.DeviceName, device.Connectivity, device.LastSeenAt)).ToArray()),
                DeviceOverviewPending = false,
                DeviceOverviewUnavailable = unavailable
            };
        }
    }

    private async Task<(List<DeviceRow>? Devices, int? FailedPage)> ReadOptionalDevicesAsync(
        string schoolId, Session session, CancellationToken ct)
    {
        var devices = new List<DeviceRow>();
        var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        var path = "api/v2/npep/schools/" + Segment(schoolId) + ClassroomDeviceOverviewQuery;
        string? cursor = null;
        int number = 0;
        try
        {
            do
            {
                number++;
                var url = cursor is null ? path : path + "&cursor=" + Segment(cursor);
                var page = await RequestAsync<OverviewPage>(HttpMethod.Get, url, session.Token, ct, version: ClassroomDeviceOverviewVersion);
                CheckCreationSession(session, ct);
                var items = RequireNonNullRows(page.Items);
                if (items.Length > 100 || page.NextCursor is not null &&
                    (items.Length == 0 || page.NextCursor != items[^1].DeviceId || !Guid.TryParseExact(page.NextCursor, "D", out _) ||
                     string.CompareOrdinal(page.NextCursor, cursor) <= 0))
                    throw InvalidResponse();
                foreach (var device in items)
                {
                    if (device.SchoolId != schoolId || string.IsNullOrWhiteSpace(device.DeviceId) || !seen.Add(device.DeviceId))
                        throw InvalidResponse();
                    if (device.State == "ACTIVE") devices.Add(device);
                }
                cursor = page.NextCursor;
            } while (cursor is not null);
            return (devices, null);
        }
        catch (ConsoleApiException ex) when (ex.StatusCode != 401 && ex is not { StatusCode: 403, Code: "SCHOOL_ADMIN_REQUIRED" })
        {
            // Later pages can invalidate earlier matches. Never offer device writes on a partial snapshot.
            return (null, number);
        }
        catch (System.IO.IOException) when (!ct.IsCancellationRequested)
        {
            return (null, number);
        }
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
