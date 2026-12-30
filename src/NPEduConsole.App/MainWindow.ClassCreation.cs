using Avalonia.Input;
using Avalonia.Threading;
using Avalonia.Interactivity;
using NPEduConsole.Core;

namespace NPEduConsole.App;

public sealed partial class MainWindow
{
    private readonly Dictionary<string, ClassCreationSubmission> _unconfirmedClassCreations = new(StringComparer.Ordinal);
    private readonly Dictionary<string, GradeCreationSubmission> _unconfirmedGradeCreations = new(StringComparer.Ordinal);
    private readonly Dictionary<string, ClassBatchSubmission> _unconfirmedClassBatches = new(StringComparer.Ordinal);
    private ClassCreationView? _classCreationView;
    private CreatedAdministrativeClass? _createdClassToOpen;
    private CreatedAdministrativeClass? _openingCreatedClass;

    private async void OpenClassCreationClicked(object? sender, RoutedEventArgs args)
    {
        var school = _school;
        var client = _client;
        await OpenClassCreationAsync();
        if (_showSchoolOverview && _client == client && _school == school)
        {
            await SchoolOverviewWorkspace.RefreshAsync();
        }
    }

    private async Task OpenClassCreationAsync(string? initialGradeTermId = null, string? requiredActiveTermId = null)
    {
        var parent = _academicPages.TryPeek(out var top) ? top.Content : null;
        if (parent is not (null or SchoolOpeningView) || _classCreationView is not null || _openingCreatedClass is not null || _classRosterView is not null ||
            _client is not { } client || _school is not { } school) return;
        SetClassMaintenanceNotice(null);
        var view = new ClassCreationView(client, school, _unconfirmedClassCreations.GetValueOrDefault(school.Id),
            _unconfirmedGradeCreations.GetValueOrDefault(school.Id), _unconfirmedClassBatches.GetValueOrDefault(school.Id),
            initialGradeTermId, requiredActiveTermId: requiredActiveTermId)
        {
            OpenRoster = roster => ShowRosterPageAsync(client, school, roster),
            SessionExpired = error => { if (_client == client) ReturnToLoginIfExpired(error); }
        };
        _classCreationView = view;
        view.PendingChanged += pending =>
        {
            if (_classCreationView != view || _client != client || _school != school) return;
            if (pending is null) _unconfirmedClassCreations.Remove(school.Id);
            else _unconfirmedClassCreations[school.Id] = pending;
        };
        view.PendingGradeChanged += pending =>
        {
            if (_classCreationView != view || _client != client || _school != school) return;
            if (pending is null) _unconfirmedGradeCreations.Remove(school.Id);
            else _unconfirmedGradeCreations[school.Id] = pending;
        };
        view.PendingBatchChanged += pending =>
        {
            if (_classCreationView != view || _client != client || _school != school) return;
            if (pending is null) _unconfirmedClassBatches.Remove(school.Id);
            else _unconfirmedClassBatches[school.Id] = pending;
        };
        bool returned;
        try { returned = await view.ShowInShellAsync(this); }
        finally { if (_classCreationView == view) _classCreationView = null; }
        if (_client != client || _school != school || _classCreationView is not null) return;
        if (!returned && view.ConfirmedBatchCount is null && !view.GradeDirectoryChanged) return;
        var created = view.ConfirmedClass;
        if (created is null)
        {
            bool gradeRefreshed = false;
            if (view.GradeDirectoryChanged || view.ConfirmedBatchCount is not null)
            {
                gradeRefreshed = await RefreshAfterGradeRenameAsync(client, school);
                if (_client != client || _school != school || _classCreationView is not null) return;
            }
            if (_unconfirmedGradeCreations.ContainsKey(school.Id)) ShowUnconfirmedGradeCreation();
            else if (_unconfirmedClassCreations.ContainsKey(school.Id)) ShowUnconfirmedClassCreation();
            else if (_unconfirmedClassBatches.ContainsKey(school.Id)) ShowUnconfirmedClassBatch();
            else if (view.ConfirmedBatchCount is { } batchCount)
                SetClassCreationNotice(gradeRefreshed
                    ? $"已创建 {batchCount} 个班。可从班级列表打开学生名单。"
                    : $"已确认创建 {batchCount} 个班。班级列表暂未刷新，可点击「刷新」重试。");
            else if (view.RenameConfirmed && view.RenamedGradeName is { } renamed)
                SetClassCreationNotice(gradeRefreshed
                    ? $"本次保存的名称「{renamed}」已确认。班级列表已刷新。"
                    : $"本次保存的名称「{renamed}」已确认。班级列表暂未刷新，可点击「刷新」重试。");
            else if (view.CloseNotice is { } notice) SetClassCreationNotice(notice);
            else if (view.GradeDirectoryChanged)
                SetClassCreationNotice(gradeRefreshed
                    ? "已按服务器当前名称刷新年级，所选班级已保留。"
                    : "年级名称可能已在服务器更新，但班级列表暂未刷新；所选班级已保留，可点击「刷新」重试。");
            else if (_createdClassToOpen is null) SetClassCreationNotice(null);
            if (returned) Dispatcher.UIThread.Post(() =>
            {
                if (_client == client && _school == school && _academicPages.Count == 0 &&
                    OpenClassCreationButton.IsEffectivelyVisible && OpenClassCreationButton.IsEffectivelyEnabled)
                    OpenClassCreationButton.Focus(NavigationMethod.Tab);
            }, DispatcherPriority.Loaded);
            return;
        }

        _createdClassToOpen = created;
        SetInactiveClassesFilter(false);
        await OpenCreatedClassRosterAsync(client, school, created);
    }

    private async Task OpenCreatedClassRosterAsync(ConsoleClient client, School school, CreatedAdministrativeClass created)
    {
        if (_openingCreatedClass == created) return;
        var sourcePage = _page;
        var sourceParent = _academicPages.TryPeek(out var top) ? top.Content : null;
        if (sourceParent is not (null or SchoolOpeningView)) return;
        _openingCreatedClass = created;
        try
        {
            SetClassCreationNotice($"已创建「{created.Name}」。正在刷新班级列表并打开学生名单…");
            bool refreshed = await LoadSchoolAsync(school, created.Id);
            if (_client != client || _school != school || _createdClassToOpen != created) return;
            if (_page != sourcePage || (_academicPages.TryPeek(out var current) ? current.Content : null) != sourceParent)
            {
                SetClassCreationNotice($"已创建「{created.Name}」。可从班级目录继续录入名单。");
                _createdClassToOpen = null;
                return;
            }
            var room = _classroom;
            if (!refreshed || room?.Id != created.Id || room.TermId != created.TermId)
            {
                SetClassCreationNotice(!refreshed
                    ? $"已创建「{created.Name}」，但班级列表未能刷新。点击「刷新」可按已确认的班级继续录入名单。"
                    : $"已创建「{created.Name}」，当前列表中未找到该班。请核对当前学期，再点击「刷新」。");
                return;
            }

            _createdClassToOpen = null;
            SetClassCreationNotice($"已创建「{created.Name}」，可录入首份学生名单。");
            bool saved;
            if (sourceParent is SchoolOpeningView)
            {
                var roster = new ClassRosterView(client, school, room) { ReturnLabel = "返回开学配置" };
                saved = await ShowRosterPageAsync(client, school, roster) && roster.HasConfirmedSave;
            }
            else saved = await ShowClassRosterAsync(client, school, room);
            if (_client == client && _school == school)
                SetClassCreationNotice(saved ? $"已创建「{created.Name}」，本次名单录入结果已确认。"
                    : $"已创建「{created.Name}」，本次未确认名单保存。可打开「学生名单」查看当前记录并继续录入。");
        }
        finally
        {
            if (_openingCreatedClass == created) _openingCreatedClass = null;
        }
    }

    private async Task<bool> RefreshAfterGradeRenameAsync(ConsoleClient client, School school)
    {
        if (_client != client || _school != school) return false;
        var selected = _classroom;
        var selectedDevice = _device;
        var previousRooms = _directoryClasses;
        bool refreshed = await LoadSchoolAsync(school, selected?.Id, selectedDevice);
        if (_client != client || _school != school) return false;
        if (refreshed || selected is null || ClassPicker.ItemsSource is not null) return refreshed;

        // A failed list refresh must not silently clear the class the manager was working in.
        _directoryClasses = previousRooms;
        var restored = FilterClassDirectory(selected.Id);
        if (restored is not null) await SelectClassroomAsync(restored, selectedDevice);
        return false;
    }

    private void ChangeClassCreationSchool(School? school)
    {
        _classCreationView = null;
        _createdClassToOpen = _openingCreatedClass = null;
        if (school is not null && _unconfirmedGradeCreations.ContainsKey(school.Id)) ShowUnconfirmedGradeCreation();
        else if (school is not null && _unconfirmedClassCreations.ContainsKey(school.Id)) ShowUnconfirmedClassCreation();
        else if (school is not null && _unconfirmedClassBatches.ContainsKey(school.Id)) ShowUnconfirmedClassBatch();
        else SetClassCreationNotice(null);
    }

    private void ResetClassCreation()
    {
        _unconfirmedClassCreations.Clear();
        _unconfirmedGradeCreations.Clear();
        _unconfirmedClassBatches.Clear();
        ChangeClassCreationSchool(null);
        OpenClassCreationButton.IsEnabled = false;
    }

    private void ShowUnconfirmedClassCreation() => SetClassCreationNotice("上一笔建班结果未确认。重新打开「新建班级」可用原请求重试确认。");
    private void ShowUnconfirmedGradeCreation() => SetClassCreationNotice("上次创建年级的结果待核对。重新打开「新建班级」，可查询原请求。");
    private void ShowUnconfirmedClassBatch() => SetClassCreationNotice("上次批量开班结果待核对。重新打开「新建班级」，可继续核对原批次。");

    private void SetClassCreationNotice(string? notice)
    {
        ClassCreationNoticeText.Text = notice;
        ClassCreationNotice.IsVisible = notice is not null;
    }
}
