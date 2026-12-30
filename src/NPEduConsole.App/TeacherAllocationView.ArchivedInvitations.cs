using Avalonia;
using Avalonia.Automation;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Layout;
using Avalonia.Threading;
using NPEduConsole.Core;

namespace NPEduConsole.App;

public sealed partial class TeacherAllocationView
{
    private void ConfirmArchivedRevocation(TeacherAllocationCatalog catalog, AllocationWorkspace room,
        AllocationInvitation invite, Button origin)
    {
        if (_closed || !CanEdit || _inline is not null || !ReferenceEquals(_catalog, catalog) ||
            Term is not { Status: "ARCHIVED" } term || !_archivedCorrection) return;
        OpenInline(origin, "撤回归档邀请", $"{_school.Name} · {term.Name}（已归档）", "确认撤回这条邀请", async () =>
        {
            if (_closed || !CanEdit || !ReferenceEquals(_catalog, catalog) || Term != term ||
                !catalog.CanRevokeArchivedInvitations || invite.WorkspaceId != room.Id || invite.ClaimedAt is not null) return;
            DismissInline(restoreFocus: false);
            await RevokeArchivedAsync(catalog, room, invite);
        });
        AutomationProperties.SetAutomationId(AllocationInlineApply, "ConfirmArchivedInvitationRevocation");
        AllocationInlineFields.Children.Add(Description($"{room.Name}（{room.Code}）\n邮箱　{invite.NormalizedEmail}\n角色　{RoleLabel(invite.Role)}"));
        AllocationInlineFields.Children.Add(Description("只撤回这条待认领邀请。已有成员、其他邀请、任课和职责保持不变。"));
    }

    private async Task RevokeArchivedAsync(TeacherAllocationCatalog catalog, AllocationWorkspace room, AllocationInvitation invite)
    {
        await RunAsync(async () =>
        {
            bool confirmed = false;
            string message;
            try
            {
                await _client.RevokeArchivedInvitationAsync(catalog, room, invite, _lifetime.Token);
                confirmed = true;
                message = "服务器已确认撤回这条邀请。";
            }
            catch (ConsoleApiException error) when (error is {Code: "WORKSPACE_INVITATION_NOT_FOUND" or
                "ARCHIVED_INVITATION_CHANGED" or "ARCHIVED_INVITATION_CLAIMED"} || error.StatusCode is 0 or 408 or >= 500)
            {
                message = error.StatusCode is 0 or 408 or >= 500 ? "撤回回执未收到。" : error.Message;
            }
            if (_closed) return;
            ClearReview();
            try { await LoadAsync(catalog.TermId, catalog.GradeId); }
            catch (ConsoleApiException error) when (!IsScopeError(error) && error.StatusCode is not (401 or 403))
            {
                if (!_closed) Status(message + " 暂未读到最新邀请，请刷新后核对。");
                return;
            }
            if (_closed) return;
            var current = _catalog?.Invitations.FirstOrDefault(row => row.Id == invite.Id && row.WorkspaceId == room.Id);
            if (!confirmed) message += current is null ? " 目前已无这条邀请，无法归于本次撤回。" :
                current.ClaimedAt is not null ? " 目前已认领，现有成员请另行核对。" : " 目前仍有待认领记录，可重新核对。";
            Status(message);
            if (current is not null) FocusInvitation(current.Id);
            else Dispatcher.UIThread.Post(() =>
            {
                if (!_closed && _stage == Stage.BySpace) AllocationDirectorySpaces.Focus();
                else if (!_closed && _stage == Stage.ByTeacher) AllocationDirectoryTeachers.Focus();
            }, DispatcherPriority.Loaded);
        }, writing: true);
    }
}
