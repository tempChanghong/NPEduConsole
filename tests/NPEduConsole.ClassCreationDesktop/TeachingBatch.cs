using Avalonia.Controls;
using Avalonia.VisualTree;
using NPEduConsole.App;
using NPEduConsole.Core;

internal static partial class Program
{
    private static async Task VerifyCrossGradeBatch(MainWindow main, GradeStaffingView matrix, GradePlanAccess access,
        string output, Func<string, Task> signal)
    {
        var grades = Find<ComboBox>(matrix, "MatrixGrade");
        var open = Find<Button>(matrix, "BatchOpen");
        var save = Find<Button>(matrix, "BatchSave");
        var rows = Find<StackPanel>(matrix, "BatchRows");
        var notice = Find<TextBlock>(matrix, "BatchNotice");
        Button? Cell(string room, string subject) => matrix.GetVisualDescendants().OfType<Button>().FirstOrDefault(b =>
            b.Tag is GradeStaffingView.Cell c && c.Kind == GradeStaffingView.Target.Subject && c.Room == room && c.Subject == subject);
        async Task Stage(string room, string subject, int count, bool review = false)
        {
            await Until(() => grades.IsEnabled && Cell(room, subject) is not null, "batch subject loaded");
            Click(Cell(room, subject)!);
            var view = await AcademicPageAsync<TeachingView>(main);
            var teachers = Find<ComboBox>(view, "TeachingTeacherPicker");
            await Until(() => teachers.Items.OfType<TeachingTeacher>().Any(t => t.Id == access.BatchTeacher), "batch teacher");
            teachers.SelectedItem = teachers.Items.OfType<TeachingTeacher>().Single(t => t.Id == access.BatchTeacher);
            if (count == 1) await Capture(main, output, "batch-editor");
            if (review)
            {
                Click(Find<Button>(view, "TeachingStageReview"));
                return;
            }
            Click(Find<Button>(view, "TeachingStage"));
            await Until(() => open.IsEffectivelyEnabled && open.IsEffectivelyVisible && grades.IsEnabled &&
                open.Content?.ToString()?.Contains(count.ToString()) == true, "batch count");
        }
        await Stage(access.SevenId, access.Math, 1);
        grades.SelectedItem = grades.Items.OfType<GradePlanLabel>().Single(g => g.Id == access.BatchGrade);
        await Stage(access.BatchRoom, access.SubjectId, 2);
        Click(open);
        await Until(() => save.IsEffectivelyEnabled && rows.Children.Count == 2, "cross-grade preview");
        Button RowAction(string name) => rows.GetVisualDescendants().OfType<Button>().First(b => b.Content?.ToString() == name);
        Click(RowAction("修改"));
        var editor = await AcademicPageAsync<TeachingView>(main);
        await Until(() => Find<ComboBox>(editor, "TeachingTeacherPicker").SelectedItem is TeachingTeacher t &&
            t.Id == access.BatchTeacher, "editing restores the original selection across grades");
        Click(Find<Button>(editor, "TeachingStage"));
        await Until(() => save.IsEffectivelyEnabled && rows.Children.Count == 2, "edit replaces a cell");
        Click(RowAction("移除"));
        await Until(() => save.IsEffectivelyEnabled && rows.Children.Count == 1, "remove a single item");
        await Until(() => Find<Button>(matrix, "BatchReview").IsFocused, "removal returns keyboard focus to non-destructive review");
        Click(Find<Button>(matrix, "BatchBack"));
        await Until(() => grades.IsEffectivelyEnabled && grades.IsEffectivelyVisible, "return to timetable");
        grades.SelectedItem = grades.Items.OfType<GradePlanLabel>().Single(g => g.Id == access.GradeId);
        await Stage(access.SevenId, access.Math, 2, review: true);
        await Until(() => save.IsEffectivelyEnabled && rows.Children.Count == 2, "two classes in review");
        await Capture(main, output, "batch-review");
        main.Width = 720;
        main.Height = 450;
        await Until(() => main.Bounds.Width <= 720 && save.IsEffectivelyVisible, "review at compact size");
        await Capture(main, output, "batch-compact");
        Click(save);
        await Until(() => notice.Text?.Contains("不支持跨班保存") == true && !save.IsEnabled, "new submission rejected during downgrade");
        Check(rows.GetVisualDescendants().OfType<Button>().Any(), "rejected POST restores editable draft");
        var query = Find<Button>(matrix, "BatchReview");
        Click(query);
        await Until(() => save.IsEffectivelyEnabled, "review after server recovery");
        Click(save);
        await Until(() => notice.Text?.Contains("整批未保存") == true && !save.IsEnabled, "stale batch blocked");
        await signal("batch-stale");
        await Capture(main, output, "batch-conflict");
        Click(Find<Button>(matrix, "BatchReview"));
        await Until(() => save.IsEffectivelyEnabled, "batch reviewed again");
        Click(save);
        await Until(() => save.IsEffectivelyEnabled && save.Content?.ToString() == "按原编号重试", "typed absence allows replay");
        Check(!rows.GetVisualDescendants().OfType<Button>().Any(), "pending request is immutable");
        Click(save);
        await Until(() => query.IsEffectivelyEnabled && query.Content?.ToString() == "查询回执" && !save.IsVisible,
            "unavailable lookup permits only querying the original request");
        Check(!rows.GetVisualDescendants().OfType<Button>().Any(), "unavailable lookup retains immutable pending draft");
        Click(query);
        await Until(() => notice.Text?.Contains("回执编号") == true, "same submission confirmed");
        await signal("batch-saved");
        main.Width = 1160;
        main.Height = 780;
        await Capture(main, output, "batch-receipt");
        Click(Find<Button>(matrix, "BatchBack"));
        await Until(() => grades.IsEffectivelyEnabled && grades.IsEffectivelyVisible && !open.IsVisible &&
            Cell(access.SevenId, access.Math)?.Tag is GradeStaffingView.Cell { Vacant: false }, "committed cell refreshed");
    }
}
