using Avalonia.Interactivity;
using NPEduConsole.Core;

namespace NPEduConsole.App;

public sealed partial class StudySessionView : SchoolWorkspacePage
{
    private readonly CancellationTokenSource _lifetime = new();
    private readonly ConsoleClient _client = null!;
    private readonly StudyEvidenceScope _scope = null!;
    private readonly string _school = "", _room = "";
    private readonly DateOnly _day;

    public StudySessionView() => InitializeComponent();

    internal StudySessionView(ConsoleClient client, StudyEvidenceScope scope, string school, string room, DateOnly day) : this()
    {
        (_client, _scope, _school, _room, _day) = (client, scope, school, room, day);
        SessionScope.Text = $"{school} · {room} · {day:yyyy/M/d}";
    }

    internal override async Task StartAsync()
    {
        SessionNotice.Text = "正在核对本班大屏…";
        Classroom room = new(_scope.ClassId, _room, null, []);
        var ct = _lifetime.Token;
        try
        {
            var seating = await _client.ReadSchoolSeatingAsync(_scope, ct);
            if (ct.IsCancellationRequested) return;
            room = room with { Screens = seating.Bindings.Select(binding => new Screen(binding.BindingId, binding.Name,
                binding.DeviceId is { } device ? [new(device, "教室终端", "UNKNOWN", null)] : [])).ToArray() };
            SessionNotice.IsVisible = false;
        }
        catch (OperationCanceledException) when (ct.IsCancellationRequested) { return; }
        catch (ConsoleApiException error)
        {
            if (ct.IsCancellationRequested) return;
            SessionNotice.Text = error.Message;
            if (error.StatusCode == 401 || error.Code == "SCHOOL_ADMIN_REQUIRED") { SessionExpired?.Invoke(error); return; }
            // Report reads have their own server-side permission check. Never reuse devices on a denied seating read.
            SessionNotice.Text = error.StatusCode == 403
                ? "没有座位表访问权限，无法列出设备。仍可按本班报告权限查询场次。"
                : $"暂时无法读取设备列表。{error.Message}";
        }
        Evidence.SetScope(_client, _scope.SchoolId, _scope.TermId, room, _day, _school);
    }

    private void BackClicked(object? sender, RoutedEventArgs args) => Close();
    internal override void End()
    {
        _lifetime.Cancel();
        Evidence.SetScope(null, null, null, null);
        _lifetime.Dispose();
    }
}
