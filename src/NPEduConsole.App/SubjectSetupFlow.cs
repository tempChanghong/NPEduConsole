using System.Runtime.CompilerServices;
using Avalonia.Controls;
using NPEduConsole.Core;

namespace NPEduConsole.App;

internal static class SubjectSetupFlow
{
    private static readonly ConditionalWeakTable<ConsoleClient,
        Dictionary<(string School, string Term, string Classroom), UnconfirmedSubjectSetup>> UnconfirmedBySession = new();

    internal static async Task<string?> OpenAsync(MainWindow owner, ConsoleClient client, School school, string termId,
        string classId, string[] initiallySelected, Action<ConsoleApiException> expired, TeachingView? origin = null)
    {
        if (!owner.IsVisible) return null;
        var pending = UnconfirmedBySession.GetOrCreateValue(client);
        var scope = (school.Id, termId, classId);
        var setup = new SubjectSetupView(client, school, termId, classId, initiallySelected, pending.GetValueOrDefault(scope))
        {
            SessionExpired = expired,
            // Record before the page leaves the stack, even on a school switch.
            RememberPending = request =>
            {
                if (request is null) pending.Remove(scope);
                else pending[scope] = request;
            }
        };
        if (!await setup.ShowInShellAsync(owner) || !owner.IsVisible || setup.NextTeaching is not { } next) return null;

        // An empty teaching page can resume its own class without stacking a second editor.
        if (origin is not null && origin.CanResumeTeaching(next)) return next.SubjectId;
        await owner.ShowTeachingPageAsync(client, school, termId, next.ClassId, next.SubjectId);
        return null;
    }
}
