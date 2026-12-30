using System.Runtime.CompilerServices;
using Avalonia.Interactivity;
using NPEduConsole.Core;

namespace NPEduConsole.App;

internal sealed record BatchEntry(TeachingBatchItem Item, string Room, string Subject, string? Teacher, string? Original)
{
    internal string Short => Item.Action == "REMOVE" ? "移除" : Teacher ?? "待核对";
    internal string Summary => Item.Action == "REMOVE" ? $"移除 {Original}" :
        $"{Teacher} · {(Item.Position == "PRIMARY" ? "主讲" : "协同")}";
    internal TeachingDraft Draft(string term) => new(term, Item.SubjectId, Item.Action, [Item.ClassId], Item.AccountId,
        Item.Position, Item.AssignmentId);
}

internal sealed class TeachingBasket
{
    private static readonly ConditionalWeakTable<ConsoleClient, Dictionary<string, TeachingBasket>> Sessions = new();
    internal static TeachingBasket For(ConsoleClient client, string school)
    {
        var schools = Sessions.GetOrCreateValue(client);
        return schools.TryGetValue(school, out var value) ? value : schools[school] = new();
    }

    internal static void Forget(ConsoleClient client, string? school = null)
    {
        if (school is null) Sessions.Remove(client);
        else if (Sessions.TryGetValue(client, out var schools)) schools.Remove(school);
    }

    internal string? Term, TermName;
    internal bool ReviewOnReturn;
    internal readonly List<BatchEntry> Entries = [];
    internal sealed record Submission(Guid Id, TeachingBatchItem[] Items, TeachingBatchReview Review);
    internal Submission? Pending;

    internal BatchEntry? Find(string? term, string room, string? subject) => term != Term ? null :
        Entries.FirstOrDefault(e => e.Item.ClassId == room && e.Item.SubjectId == subject);

    internal string? Stage(string term, string? termName, string origin, BatchEntry[] entries)
    {
        if (Pending is not null) return "上次保存的结果尚未确认。请先返回任课表核对。";
        if (Entries.Count > 0 && Term != term) return "草稿属于其他学期。请先返回任课表处理原草稿。";
        if (entries.Length == 0 || !entries.Any(entry => entry.Item.ClassId == origin)) return "请选择当前班级后再加入草稿。";
        var peers = entries.Where(e => e.Item.ClassId != origin && Find(term, e.Item.ClassId, e.Item.SubjectId) is not null).ToArray();
        if (peers.Length > 0) return $"{peers[0].Room}已有这门课的草稿，请取消勾选后单独修改。";
        var original = Find(term, origin, entries[0].Item.SubjectId);
        if (Entries.Count + entries.Length - (original is null ? 0 : 1) > 64)
            return "每批最多 64 项，请减少班级或先保存当前草稿。";
        Term = term;
        TermName = termName;
        if (original is null) Entries.AddRange(entries);
        else
        {
            Entries[Entries.IndexOf(original)] = entries.Single(e => e.Item.ClassId == origin);
            Entries.AddRange(entries.Where(e => e.Item.ClassId != origin));
        }
        return null;
    }
}

public sealed partial class TeachingView
{
    private string? _batchGrade;
    internal void UseBatch(string grade)
    {
        _batchGrade = grade;
        TeachingHeading.Text = "任课分配";
        TeachingPreviewEmpty.Text = "加入草稿后，可继续选择其他年级和班级，最后一起核对保存。";
    }

    private bool RestoreBatch()
    {
        if (_batchGrade is null || Subject is null) return false;
        var entry = TeachingBasket.For(_client, _schoolId).Find(_termId, _classId, Subject.Id);
        if (entry is null)
        {
            TeachingFeedback.Text = "选择教师和任课身份，加入草稿后统一保存。";
            return false;
        }
        TeachingStage.Content = "更新草稿";
        TeachingFeedback.Text = RestoreDraft(entry.Draft(_termId)) && (entry.Item.AccountId is null || Teacher is not null)
            ? "正在修改跨班草稿。更新后需重新核对。" : "原任课或教师已变化，请重新选择。";
        _draftChanged = false;
        return true;
    }

    private void Stage(object? sender, RoutedEventArgs args)
    {
        if (sender is not Avalonia.Controls.Button { IsEffectivelyVisible: true, IsEffectivelyEnabled: true } || !TeachingStage.IsEffectivelyEnabled || _batchGrade is null || Subject is not { } subject ||
            Draft() is not { } draft || _unconfirmed is not null || _closed) return;
        var entries = draft.ClassIds.Select(id => new BatchEntry(
            new(_batchGrade, id, subject.Id, draft.Action, draft.AccountId, draft.Position, draft.AssignmentId),
            subject.Classes.Single(c => c.Id == id).Name, subject.Name, Teacher?.ToString(), _original?.ToString())).ToArray();
        var error = TeachingBasket.For(_client, _schoolId).Stage(_termId, _termName, _classId, entries);
        if (error is not null) { TeachingFeedback.Text = error; return; }
        TeachingBasket.For(_client, _schoolId).ReviewOnReturn = sender == TeachingStageReview;
        _draftChanged = false;
        CloseRequested?.Invoke();
    }
}
