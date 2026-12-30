using Avalonia.Controls;
using NPEduConsole.Core;

namespace NPEduConsole.App;

// MainWindow owns page lifetime, including forced teardown when the school or session changes.
public abstract class SchoolWorkspacePage : UserControl
{
    private Action? _close;
    internal Action<ConsoleApiException>? SessionExpired { get; set; }
    internal abstract Task StartAsync();
    internal abstract void End();
    internal virtual bool CanClose() => true;
    internal void Close() => _close?.Invoke();

    internal async Task<bool> ShowInShellAsync(MainWindow shell)
    {
        if (_close is not null) return false;
        _close = () => shell.ReturnFromSchoolWorkspacePage(this);
        try { return await shell.ShowSchoolWorkspacePageAsync(this); }
        finally { _close = null; }
    }
}

public sealed partial class MainWindow
{
    internal Task<bool> ShowSchoolWorkspacePageAsync(SchoolWorkspacePage view) =>
        RunAcademicPageAsync(view, view.CanClose, view.End, view.StartAsync);

    internal void ReturnFromSchoolWorkspacePage(SchoolWorkspacePage view) => ReturnFromAcademicPage(view);
}
