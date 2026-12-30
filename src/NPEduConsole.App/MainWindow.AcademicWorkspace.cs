using Avalonia.Controls;
using Avalonia.Input;
using NPEduConsole.Core;

namespace NPEduConsole.App;

public sealed partial class MainWindow
{
    private sealed record AcademicPage(Control Content, Func<bool> CanClose, Action End)
    {
        public TaskCompletionSource<bool> Completion { get; } = new(TaskCreationOptions.RunContinuationsAsynchronously);
    }

    private readonly Stack<AcademicPage> _academicPages = new();

    private bool ShowsAcademicPage(Control view) => _academicPages.TryPeek(out var page) && page.Content == view;

    private bool HasAcademicPage<T>() where T : Control => _academicPages.Any(page => page.Content is T);

    private Task<bool> PushAcademicPage(Control view, Func<bool> canClose, Action end)
    {
        if (_academicPages.TryPeek(out var prior)) prior.Content.IsVisible = false;
        var page = new AcademicPage(view, canClose, end);
        _academicPages.Push(page);
        AcademicWorkspace.Children.Add(view);
        UpdateShellPage();
        return page.Completion.Task;
    }

    private void ReturnFromAcademicPage(Control view)
    {
        if (!_academicPages.TryPeek(out var page) || page.Content != view || !page.CanClose()) return;
        _academicPages.Pop();
        RemoveAcademicPage(page, returned: true);
        if (_academicPages.TryPeek(out var prior)) prior.Content.IsVisible = true;
        UpdateShellPage();
    }

    private async Task<bool> RunAcademicPageAsync(Control content, Func<bool> canClose, Action end, Func<Task> start)
    {
        var exit = PushAcademicPage(content, canClose, end);
        try { await start(); }
        catch
        {
            if (ShowsAcademicPage(content))
            {
                RemoveAcademicPage(_academicPages.Pop(), returned: false);
                if (_academicPages.TryPeek(out var parent)) parent.Content.IsVisible = true;
                UpdateShellPage();
            }
            throw;
        }
        return await exit;
    }

    private bool CanLeaveAcademicWorkspace()
    {
        // Check each level before removing anything. A hidden parent may still own a draft or write.
        var blocked = _academicPages.FirstOrDefault(page => !page.CanClose());
        if (blocked is null) return true;
        if (_academicPages.Peek() == blocked) return false;
        while (_academicPages.Peek() != blocked)
            RemoveAcademicPage(_academicPages.Pop(), returned: false);
        blocked.Content.IsVisible = true;
        UpdateShellPage();
        return false;
    }

    private bool LeaveAcademicWorkspace()
    {
        if (!CanLeaveAcademicWorkspace()) return false;
        if (_academicPages.Count > 0) CloseTermPreparation();
        return true;
    }

    private void CloseAcademicWorkspace()
    {
        if (_academicPages.Count == 0) return;
        while (_academicPages.TryPop(out var page)) RemoveAcademicPage(page, returned: false);
        UpdateShellPage();
    }

    private void RemoveAcademicPage(AcademicPage page, bool returned)
    {
        page.Content.IsVisible = false;
        page.End();
        AcademicWorkspace.Children.Remove(page.Content);
        page.Completion.TrySetResult(returned);
    }

    private async void AcademicScopeUnavailable(ConsoleApiException error, ConsoleClient client, School school)
    {
        if (_client != client || _school != school || ReturnToLoginIfExpired(error) || error.StatusCode != 403) return;
        StaffResponsibilitiesView.ForgetPending(client, school.Id);
        StaffPolicyView.ForgetPending(client, school.Id);
        TeacherAccountsView.ForgetPending(client, school.Id);
        TeacherAccountEditor.ForgetPending(client, school.Id);
        SchoolProfileView.ForgetPending(client, school.Id);
        SchoolManagementAccountsView.ForgetPending(client, school.Id);
        TeachingView.ForgetSchool(client, school);
        OrganizationImportView.ForgetPending(client, school.Id);
        TeacherAllocationView.ForgetPending(client, school.Id);
        TermStatusView.ForgetPending(client, school.Id);
        TermScreenPlacementView.ForgetPending(client, school.Id);
        TermClassManagementView.ForgetPending(client, school.Id);
        _unconfirmedClassCreations.Remove(school.Id);
        _unconfirmedGradeCreations.Remove(school.Id);
        _unconfirmedClassBatches.Remove(school.Id);
        _settingSelection = true;
        SchoolPicker.ItemsSource = SchoolPicker.Items.OfType<School>().Where(row => row.Id != school.Id).ToArray();
        SchoolPicker.SelectedItem = null;
        _settingSelection = false;
        var hasSchools = SchoolPicker.ItemCount > 0;
        SchoolPicker.IsEnabled = hasSchools;
        SchoolSelectionMessage.Text = hasSchools ? "已无法管理原学校。请选择仍有权限的学校。" :
            "当前没有可选的学校。请退出登录后重新核对学校权限。";
        await ChangeSchoolAsync(null);
        if (_client == client && _school is null)
        {
            if (hasSchools) SchoolPicker.Focus(NavigationMethod.Tab);
            else LogoutButton.Focus(NavigationMethod.Tab);
        }
    }
}
