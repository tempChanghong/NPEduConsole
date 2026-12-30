using System.Globalization;
using NPEduConsole.Core;

namespace NPEduConsole.App;

public sealed class OverviewScreenItem
{
    public SchoolOverviewScreen Screen { get; }
    public string ClassId => Screen.ClassId;
    public string ScreenId => Screen.ScreenId;
    public string DisplayName { get; }
    public string ClassCaption { get; }
    public bool ShowBinding { get; }
    public string BindingCaption => $"绑定 {ScreenId}";
    public string Title { get; }
    public string RowTitle => $"{Screen.ClassName} · {DisplayName}";
    public bool Attention => Native.Attention || Banjian.Attention;
    public bool Pending => Native.Pending || Banjian.Pending;
    public bool Unknown => Native.State == "UNKNOWN" || Banjian.State == "UNKNOWN";
    public string SearchText { get; private set; } = "";
    public string? GradeName { get; }
    public string? ClassCode { get; }
    public string Identifier => string.IsNullOrWhiteSpace(ClassCode) ? BindingCaption : $"{ClassCode}  ·  {BindingCaption}";
    public string ToolsSummary => $"工具　{Native.Label}";
    public string LoginSummary => $"班笺　{Banjian.Label}";
    public string AutomationId => "SchoolDevice-" + ScreenId;
    public DeviceEvidence Native { get; }
    public DeviceEvidence Banjian { get; }

    public OverviewScreenItem(SchoolOverviewScreen screen, bool duplicateName, string? classCaption = null, Classroom? room = null)
    {
        Screen = screen;
        ClassCaption = classCaption ?? screen.ClassName;
        ClassCode = room?.Code;
        GradeName = room?.GradeName;
        Native = new(screen.Native);
        Banjian = new(screen.LoginEvidence);
        // KV appends this exact binding ID when screens in one class share a name.
        string suffix = $"（编号 {screen.ScreenId}）";
        bool includesId = screen.ScreenName.EndsWith(suffix, StringComparison.Ordinal);
        DisplayName = includesId ? screen.ScreenName[..^suffix.Length] : screen.ScreenName;
        ShowBinding = duplicateName || includesId;
        Title = $"{ClassCaption} · {DisplayName}" + (ShowBinding ? $"（{BindingCaption}）" : "");
        UpdateDeviceSearch(room);
    }

    internal void UpdateDeviceSearch(Classroom? room)
    {
        var devices = room?.Screens.FirstOrDefault(s => s.Id == ScreenId)?.Devices ?? [];
        SearchText = $"{GradeName} {Title} {ScreenId} " + string.Join(" ", devices.Select(d => $"{d.Name} {d.Id}"));
    }
}

public sealed record ClassroomScreenGroup(string ClassId, string Name, string Caption, OverviewScreenItem[] Screens);

public sealed class DeviceEvidence(SchoolScreenObservation observation)
{
    public static DeviceEvidence Unknown { get; } = new(new SchoolScreenObservation("UNKNOWN", null));
    public string State => observation.State;
    public string Label => LabelFor(State);
    public bool Confirmed => State is "REPORTED" or "LOGIN_RECORDED";
    public bool Pending => State is "AWAITING_PAIRING" or "AWAITING_REPORT";
    public bool Attention => State is "REPAIR_REQUIRED";
    public bool HasRecord => observation.LastReportedAt.HasValue;
    public string? Record => observation.LastReportedAt is { } time
        ? (State == "REPAIR_REQUIRED" ? "原设备 " : "") + time.ToLocalTime().ToString("yyyy-MM-dd HH:mm:ss", CultureInfo.InvariantCulture)
        : null;

    public static string LabelFor(string state) => state switch
    {
        "NOT_APPLICABLE" => "暂无接入记录",
        "BOUND" => "设备已绑定",
        "LOGIN_RECORDED" => "有登录记录",
        "NOT_CONFIGURED" => "未配置账号",
        "CONFIGURED" => "账号已配置",
        "AWAITING_PAIRING" => "待现场接入",
        "AWAITING_REPORT" => "待首次上报",
        "REPORTED" => "已收到有效上报",
        "REPAIR_REQUIRED" => "需重新配对",
        _ => "待核对"
    };
}
