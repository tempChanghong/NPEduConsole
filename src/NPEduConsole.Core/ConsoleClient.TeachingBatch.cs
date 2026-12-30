namespace NPEduConsole.Core;

public sealed record TeachingBatchItem(string GradeId, string ClassId, string SubjectId, string Action,
    string? AccountId, string? Position, string? AssignmentId, string? Version = null);
public sealed record TeachingBatchRow(string ClassId, string SubjectId, string State, string Version,
    string Message, TeachingAssignment[] Assignments, string ClassName, string SubjectName,
    string? TeacherName, string? Username, string? MemberRole, string? NextRole)
{
    public bool Blocked => State is "OTHER_PRIMARY" or "EXISTING_ROLE" or "INVALID";
    public bool Changed => State is "ADD" or "CHANGE" or "REMOVE";
}
public sealed record TeachingBatchReview(TeachingBatchRow[] Rows);
public sealed record TeachingBatchChange(string ClassId, string SubjectId, string State, string Version);
public sealed record TeachingBatchResult(string State, Guid? RequestId = null, string? TermId = null,
    TeachingBatchChange[]? Changes = null, TeachingBatchRow[]? Rows = null);

public sealed partial class ConsoleClient
{
    private const string BatchSuffix = "/current-term/teaching-batches";
    private static string BatchPath(string school) => $"api/v2/admin/schools/{Segment(school)}{BatchSuffix}";

    private static void CheckBatch(TeachingBatchItem[] items, TeachingBatchRow[]? rows)
    {
        if (rows is null || rows.Length != items.Length || items.Length is < 1 or > 64 ||
            items.Select(i => (i.ClassId, i.SubjectId)).Distinct().Count() != items.Length) throw InvalidResponse();
        for (int i = 0; i < items.Length; i++)
        {
            var row = rows[i];
            if (row is null || row.ClassId != items[i].ClassId || row.SubjectId != items[i].SubjectId ||
                row.Version?.Length != 64 || !row.Version.All(char.IsAsciiHexDigitLower) ||
                string.IsNullOrWhiteSpace(row.ClassName) || string.IsNullOrWhiteSpace(row.SubjectName) || row.Message is null ||
                row.Assignments is null || row.Assignments.Any(a => a is null || string.IsNullOrWhiteSpace(a.Id) ||
                    string.IsNullOrWhiteSpace(a.AccountId) || a.Position is not ("PRIMARY" or "CO_TEACHER")) ||
                row.Changed && (items[i].Action == "ASSIGN" ? "ADD" : items[i].Action) != row.State ||
                !row.Blocked && !row.Changed && row.State is not ("UNCHANGED" or "ALREADY_REMOVED")) throw InvalidResponse();
        }
    }

    public async Task<TeachingBatchReview> ReviewTeachingBatchAsync(string school, string termId, TeachingBatchItem[] items, CancellationToken ct)
    {
        var session = CurrentSession;
        var reply = await RequestAsync<TeachingBatchReview>(HttpMethod.Post, BatchPath(school) + "/preview",
            session.Token, ct, body: new {termId, items});
        CheckCreationSession(session, ct);
        CheckBatch(items, reply.Rows);
        return reply;
    }

    public async Task<TeachingBatchResult> SaveTeachingBatchAsync(string school, string termId, TeachingBatchItem[] items,
        TeachingBatchReview review, Guid requestId, CancellationToken ct)
    {
        CheckBatch(items, review.Rows);
        if (review.Rows.Any(r => r.Blocked) || !review.Rows.Any(r => r.Changed)) throw InvalidResponse();
        var session = CurrentSession;
        var body = new { termId, requestId, items = items.Select((item, i) => item with { Version = review.Rows[i].Version }).ToArray() };
        var reply = await RequestAsync<TeachingBatchResult>(HttpMethod.Post, BatchPath(school), session.Token, ct, body: body);
        CheckCreationSession(session, ct);
        if (reply.State is "STALE" or "BLOCKED") CheckBatch(items, reply.Rows);
        else ValidateBatchReceipt(reply, termId, items, review, requestId);
        return reply;
    }

    public async Task<TeachingBatchResult?> ReadTeachingBatchAsync(string school, string termId, TeachingBatchItem[] items,
        TeachingBatchReview review, Guid requestId, CancellationToken ct)
    {
        CheckBatch(items, review.Rows);
        var session = CurrentSession;
        TeachingBatchResult reply;
        try
        {
            reply = await RequestAsync<TeachingBatchResult>(HttpMethod.Get, $"{BatchPath(school)}/receipts/{requestId:D}", session.Token, ct);
        }
        catch (ConsoleApiException error) when (error.StatusCode == 404 && error.Code == "TEACHING_RECEIPT_NOT_FOUND")
        {
            CheckCreationSession(session, ct);
            return null;
        }
        CheckCreationSession(session, ct);
        ValidateBatchReceipt(reply, termId, items, review, requestId);
        return reply;
    }

    private static void ValidateBatchReceipt(TeachingBatchResult reply, string termId, TeachingBatchItem[] items,
        TeachingBatchReview review, Guid requestId)
    {
        if (reply.State != "APPLIED" || reply.TermId != termId || reply.RequestId != requestId ||
            reply.Changes is null || reply.Changes.Length != items.Length ||
            reply.Changes.Where((change, i) => change is null || change.ClassId != items[i].ClassId ||
                change.SubjectId != items[i].SubjectId || change.Version != review.Rows[i].Version ||
                change.State != review.Rows[i].State).Any()) throw InvalidResponse();
    }
}
