using NPEduConsole.Core;

namespace NPEduConsole.App;

public sealed partial class MainWindow
{
    private SchoolProfile? _pendingSchoolLabel;

    private async Task<bool> ShowSchoolProfileAsync(ConsoleClient client, School school)
    {
        if (_client != client || _school != school || _academicPages.Any(page => page.Content is SchoolProfileView)) return false;
        var view = new SchoolProfileView(client, school)
        {
            SessionExpired = error => AcademicScopeUnavailable(error, client, school),
            OpenTarget = row => row.Action == "TEACHER_ACCOUNT"
                ? ShowTeacherAccountsAsync(client, school, row.Id)
                : ShowTeacherAllocationPageAsync(client, school, row.TermId, null, false, null,
                    fixedScope: false, invitationId: row.Id)
        };
        view.CloseRequested = () => ReturnFromAcademicPage(view);
        await RunAcademicPageAsync(view, view.CanClose, view.End, view.StartAsync);
        if (_client != client || _school != school || view.SavedProfile is not { } saved) return false;
        if (saved.Name != school.Name) _pendingSchoolLabel = saved;
        ApplyPendingSchoolLabel();
        return true;
    }

    private void ApplyPendingSchoolLabel()
    {
        if (_academicPages.Any(page => page.Content is SchoolProfileView or
            TeacherAccountsView or SchoolManagementAccountsView or TeacherAllocationView) ||
            _pendingSchoolLabel is not { } saved || _school is not { } selected || selected.Id != saved.Id) return;
        _pendingSchoolLabel = null;
        var renamed = selected with {Name = saved.Name};
        var schools = SchoolPicker.Items.OfType<School>().Select(school => school.Id == renamed.Id ? renamed : school).ToArray();
        _settingSelection = true;
        try
        {
            _school = renamed;
            SchoolPicker.ItemsSource = schools;
            SchoolPicker.SelectedItem = renamed;
        }
        finally { _settingSelection = false; }
        UpdateShellPage();
        UpdateStudyWorkspace();
    }

    private void CloseSchoolProfile() => _pendingSchoolLabel = null;
}
