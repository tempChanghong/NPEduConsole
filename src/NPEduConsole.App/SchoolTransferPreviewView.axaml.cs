using System;
using System.Collections.Generic;
using System.Linq;
using Avalonia.Automation;
using Avalonia.Controls;
using Avalonia.Layout;
using Avalonia.Media;
using NPEduConsole.Core;

namespace NPEduConsole.App;

/// <summary>整校迁入的只读预览：哪份包、会带什么、哪些东西留在源服、哪些屏要重新接。</summary>
public sealed partial class SchoolTransferPreviewView : UserControl
{
    private static readonly (string Key, string Label)[] CountLabels =
    [
        ("schools", "学校"),
        ("accounts", "账号"),
        ("administrators", "管理员"),
        ("terms", "学期"),
        ("grades", "年级"),
        ("subjects", "学科"),
        ("workspaces", "班级与走班"),
        ("teachers", "任课"),
        ("students", "学生"),
        ("screens", "大屏"),
        ("attendanceDays", "考勤日"),
        ("publications", "发布"),
        ("revisions", "发布修订"),
        ("auditLogs", "操作记录"),
        ("managementAuthority", "管理账号版本"),
        ("studySettings", "自习策略"),
        ("legacyNoiseSchedules", "旧噪音安排"),
        ("noiseDisplaySettings", "噪音显示设置"),
        ("portableClassCredentials", "班级管理口令"),
        ("seatVersions", "座位图版本"),
        ("seatImages", "座位图图片"),
    ];

    private string? _sourceSchool;
    private string? _stageTitle;

    public SchoolTransferPreviewView()
    {
        InitializeComponent();
        AutomationProperties.SetName(this, "迁入预览");
    }

    public void Present(SchoolTransferPreview? snapshot)
    {
        TransferCountDetails.IsExpanded = false;
        if (snapshot is null)
        {
            _sourceSchool = _stageTitle = null;
            TransferHead.Text = TransferCounts.Text = TransferRetained.Text = TransferPackage.Text = TransferStatus.Text = null;
            TransferWarningSection.IsVisible = false;
            TransferScreens.Children.Clear();
            TransferRoutes.Children.Clear();
            TransferWarnings.Children.Clear();
            return;
        }

        var manifest = snapshot.Manifest;
        // Core 只在「还能写入」时给出非空 PreviewToken；带快照却没有 token，说明这是迁入完成后的只读回执。
        var receipt = snapshot.PreviewToken is not { Length: > 0 };
        var stage = receipt ? "迁入回执" : "迁入预览";
        _sourceSchool = $"{Safe(manifest.School.Name)}（{Safe(manifest.School.Code)}）";
        TransferHead.Text = _stageTitle = $"{stage} · {_sourceSchool}";
        TransferPackage.Text = $"格式 v{manifest.FormatVersion} · 导出于 {Local(manifest.ExportedAt)} · 迁移编号 {Short(manifest.MigrationId.ToString())}";
        TransferCountDetails.Header = receipt ? "已写入的数据明细" : "拟迁入的数据明细";

        var counts = snapshot.Counts ?? new Dictionary<string, int>();
        var parts = CountLabels
            .Where(pair => counts.TryGetValue(pair.Key, out var value) && value > 0)
            .Select(pair => $"{pair.Label} {counts[pair.Key]}")
            .ToList();
        var unknown = counts.Count - CountLabels.Count(pair => counts.ContainsKey(pair.Key));
        if (unknown > 0) parts.Add($"其它 {unknown} 项");
        TransferCounts.Text = parts.Count == 0
            ? (receipt ? "回执没有列出写入条数。" : "包内没有可枚举的数据。")
            : string.Join(" · ", parts);

        var retained = snapshot.Retained;
        TransferRetained.Text = retained is null
            ? "自习照片和退出记录留在源服务器，迁移包未记录数量。"
            : $"留在源服务器：自习照片 {retained.Photos} 张 · 退出记录 {retained.ExitEvents} 条";

        FillScreens(snapshot.ScreenActions);
        FillRoutes(snapshot.OwnerRoutes);
        FillWarnings(snapshot.Warnings);

        int active = snapshot.ScreenActions?.Count(row => row.IsActive) ?? 0;
        int reset = snapshot.ScreenActions?.Count(row => row.ClassSecretNeedsReset) ?? 0;
        TransferStatus.Text = snapshot.ScreenActions is null ? "迁移包未提供大屏接入清单。" :
            (active == 0 ? "没有在用大屏。" : $"需重新接入 {active} 台在用大屏。") +
            (reset == 0 ? "" : $"需重设班级口令 {reset} 台。");
    }

    internal void SetProgress(bool pending, bool writing)
    {
        TransferStage.Classes.Set("pending", pending);
        TransferProgress.IsVisible = pending;
        TransferHead.Text = pending ? _sourceSchool : _stageTitle;
        TransferProgress.Text = pending ? (writing ? "正在迁入" : "迁入结果待核对 · 请勿重复提交") : null;
        AutomationProperties.SetName(this, TransferProgress.Text ?? TransferHead.Text ?? "迁入预览");
    }

    private void FillScreens(TransferScreen[]? screens)
    {
        TransferScreens.Children.Clear();
        if (screens is null || screens.Length == 0)
        {
            TransferScreens.Children.Add(Note(screens is null ? "请在迁入后核对大屏接入情况。" : "包内没有大屏。"));
            return;
        }

        foreach (var screen in screens)
        {
            var chips = new List<string> { screen.IsActive ? "在用" : "当前不可接入" };
            if (screen.WebLogin) chips.Add("网页账号保留");
            else if (screen.IsActive) chips.Add("网页账号尚未配置");
            if (screen.NativeNeedsPairing) chips.Add("需到教室重新配对");
            if (screen.ClassSecretNeedsReset) chips.Add("班级口令需重设");

            var row = new Border { Classes = { "transfer-row" } };
            var stack = new StackPanel { Spacing = 2 };
            stack.Children.Add(new TextBlock
            {
                Text = $"{Safe(screen.Name)} · {Safe(screen.ClassName)}",
                FontSize = ConsoleType.Secondary,
                TextWrapping = TextWrapping.Wrap,
            });
            stack.Children.Add(Note($"绑定编号 {screen.Id}"));
            stack.Children.Add(Note(string.Join(" · ", chips)));
            row.Child = stack;
            AutomationProperties.SetName(row, $"{screen.Name}，{screen.ClassName}，{string.Join("，", chips)}");
            TransferScreens.Children.Add(row);
        }
    }

    private void FillRoutes(TransferOwnerRoute[]? routes)
    {
        TransferRoutes.Children.Clear();
        if (routes is null || routes.Length == 0)
        {
            TransferRoutes.Children.Add(Note("未列出登录方式。请用原所有者账号登录。"));
            return;
        }

        foreach (var route in routes)
        {
            var text = $"{Safe(route.Name)} · {MethodLabel(route.Method)} · {(route.Available ? "可用" : "需要额外准备")}";
            var row = new Border { Classes = { "transfer-row" } };
            row.Child = new TextBlock { Text = text, FontSize = ConsoleType.Secondary, TextWrapping = TextWrapping.Wrap };
            AutomationProperties.SetName(row, text);
            TransferRoutes.Children.Add(row);
        }
    }

    private void FillWarnings(string[]? warnings)
    {
        TransferWarnings.Children.Clear();
        var rows = (warnings ?? []).Where(text => !string.IsNullOrWhiteSpace(text)).ToList();
        TransferWarningSection.IsVisible = rows.Count > 0;
        foreach (var text in rows)
        {
            TransferWarnings.Children.Add(new TextBlock
            {
                Text = text.Trim(),
                Classes = { "transfer-warning" },
            });
        }
    }

    private static TextBlock Note(string text) => new()
    {
        Text = text,
        Classes = { "transfer-note" },
    };

    private static string MethodLabel(string method) => method switch
    {
        "PIN" or "LOCAL_PIN" => "本地 PIN",
        "PASSWORD" or "SHARED_PASSWORD" => "通用口令",
        "OAUTH" => "OAuth",
        _ => string.IsNullOrWhiteSpace(method) ? "未知方式" : method,
    };

    private static string Safe(string? text) => string.IsNullOrWhiteSpace(text) ? "（未命名）" : text.Trim();

    private static string Local(DateTimeOffset value) => value.ToLocalTime().ToString("yyyy-MM-dd HH:mm");

    private static string Short(string id) => id.Length <= 8 ? id : id[..8];
}
