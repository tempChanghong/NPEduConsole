using Avalonia;
using Avalonia.Controls;
using Avalonia.Styling;
using Avalonia.VisualTree;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Http;
using NPEduConsole.App;
using NPEduConsole.Core;

internal static partial class Program
{
    private static void MapGradeStaffing(WebApplication app, string school)
    {
        string[] labels = ["语文", "数学", "英语", "物理", "化学", "生物", "政治", "历史", "地理"];
        string[] teachers = ["陈亦安", "林海宁", "宋知远", "何思齐", "顾言", "周晴", "吴清", "方远", "姚宁", "沈林", "江禾"];
        var subjects = labels.Select((label, i) => new GradePlanLabel(i == 1 ? "math" : $"s{i}", label, $"S{i}")).ToArray();
        GradePlanLabel[] grades = [new("高一", "高一", "G1"), new("高二", "高二", "G2")];
        var term = new TermStructureIdentity("term-main", "main", "2026–2027 秋季学期", "ACTIVE");
        var classes = Enumerable.Range(1, 16).Select(i =>
        {
            string id = i == 1 ? "same-name-class" : i == 2 ? "older-class" : $"mock-{i}";
            return new GradePlanClass(id, $"高一（{i}）班", $"G1-{i:00}",
                subjects.Select(s => new GradePlanRule(s.Id, "ADMIN_CLASS", true)).ToArray(),
                subjects.Select((s, j) => new GradePlanAssignment(id + s.Id, s.Id, $"t{j}", "PRIMARY",
                    teachers[(i + j * 3) % teachers.Length], true))
                    .Where(a => i != 2 || a.SubjectId != "math").ToArray());
        }).ToArray();
        app.MapGet(school + "/current-term/grade-teaching-plans", () =>
            Envelope(new GradePlanCatalog("main", term.Id, term.Name, grades, subjects, [], [], [])));
        app.MapGet(school + "/academic-terms/term-main/teaching/grade-plans", (string gradeId) =>
            Envelope(new GradePlanCatalog("main", term.Id, term.Name, grades, subjects,
                gradeId == "高一" ? classes : [], [], [], new string('b', 64), term, term)));
        app.MapGet(school + "/teacher-allocation", (HttpRequest request) =>
        {
            var grade = request.Query["gradeId"].FirstOrDefault();
            OrganizationTerm[] terms = [new(term.Id, term.Name, term.Status, 2026, 1)];
            if (grade is null) return Envelope(new TeacherAllocationCatalog("main", "LOCAL_PIN", terms, term.Id, [], null, [], [], [], [], [], []));
            return Envelope(new TeacherAllocationCatalog("main", "LOCAL_PIN", terms, term.Id,
                grades.Select(g => new OrganizationGradeOption(g.Id, g.Code, g.Name, 1)).ToArray(), grade,
                teachers.Select((name, i) => new AllocationAccount($"t{i}", name, null, null, false, false)).ToArray(),
                classes.Select(c => new AllocationWorkspace(c.Id, term.Id, c.Code, c.Name, grade, "ADMIN_CLASS", null, null, [])).ToArray(),
                [], [], [], classes.Where(c => c.Id != "mock-8").Select((c,i) =>
                    new AllocationDuty($"t{(i+5)%teachers.Length}", "HEAD_TEACHER", "CLASS", c.Id, c.Name)).ToArray()));
        });
    }

    private static async Task CheckGradeStaffing(MainWindow main, string output)
    {
        var opener = Find<Button>(main, "OpenGradeStaffingButton");
        Click(opener);
        var matrix = await AcademicPageAsync<GradeStaffingView>(main);
        var rows = Find<StackPanel>(matrix, "MatrixRows");
        var filter = Find<CheckBox>(matrix, "MatrixMissing");
        var grades = Find<ComboBox>(matrix, "MatrixGrade");
        Button? FindCell(string id, GradeStaffingView.Target target) => rows.GetVisualDescendants().OfType<Button>()
            .FirstOrDefault(b => b.Tag is GradeStaffingView.Cell c && c.Room == id && c.Kind == target &&
                (target != GradeStaffingView.Target.Subject || c.Subject == "math"));
        await Until(() => grades.IsEnabled && grades.ItemCount == 2, "matrix grade choices");
        grades.SelectedIndex = 0;
        await Until(() => rows.Children.Count == 16 && grades.IsEnabled, "grade timetable");
        await Capture(main, output, "staffing-wide");
        filter.IsChecked = true;
        await Until(() => rows.Children.Count == 2 && FindCell("older-class", GradeStaffingView.Target.Subject) != null,
            "only the missing class leader and missing math teacher remain");
        Click(FindCell("older-class", GradeStaffingView.Target.Subject)!);
        var pinned = await AcademicPageAsync<TeachingView>(main);
        await Until(() => Text(pinned, "TeachingPinnedSubject") == "数学", "matrix cell opens exactly math");
        Check(!matrix.SupportsTeachingBatches && Find<Button>(pinned, "TeachingApplyButton").IsVisible &&
            !Find<Button>(pinned, "TeachingStage").IsVisible && !Find<Button>(matrix, "BatchOpen").IsVisible,
            "a server without batch capability must keep the existing per-class editor");
        Click(Find<Button>(pinned, "CloseTeachingButton"));
        await Until(() => FindCell("older-class", GradeStaffingView.Target.Subject)?.IsFocused == true &&
            rows.Children.Count == 2 && filter.IsChecked == true, "return keeps filter and cell focus");
        Application.Current!.RequestedThemeVariant = ThemeVariant.Dark;
        main.Width = 720;
        main.Height = 450;
        var next = Find<Button>(matrix, "MatrixNext");
        await Until(() => next.IsEffectivelyVisible && next.IsEnabled, "narrow table pages subjects");
        await Capture(main, output, "staffing-compact");
        Click(next);
        Check(Find<Button>(matrix, "MatrixPrevious").IsEnabled, "previous subjects available");
        Click(Find<Button>(matrix, "MatrixPrevious"));
        grades.SelectedIndex = 1;
        await Until(() => grades.IsEnabled && rows.Children.Count == 0 && Text(matrix, "MatrixNotice").Contains("暂无"), "empty grade clears prior cells");
        grades.SelectedIndex = 0;
        await Until(() => grades.IsEnabled && rows.Children.Count == 2, "filter survives a grade change");
        Click(FindCell("mock-8", GradeStaffingView.Target.Room)!);
        await Until(() => Text(matrix, "MatrixNotice").Contains("已变化"), "stale class leaves the table open");
        Click(Find<Button>(matrix, "MatrixBack"));
        await Until(() => opener.IsFocused, "return to original entry");
        Application.Current.RequestedThemeVariant = ThemeVariant.Light;
        main.Width = 1160;
        main.Height = 780;
    }
}
