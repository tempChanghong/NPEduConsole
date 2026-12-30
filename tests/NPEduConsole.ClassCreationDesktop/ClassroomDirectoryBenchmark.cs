using System.Diagnostics;
using System.Net;
using System.Reflection;
using Avalonia.Controls;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Http;
using Microsoft.Extensions.Logging;
using NPEduConsole.App;
using NPEduConsole.Core;

internal static partial class Program
{
    // Measure the same public UI actions against delayed loopback HTTP, including JSON and control binding.
    private static async Task BenchmarkClassroomDirectoryAsync(CancellationToken token)
    {
        const BindingFlags hidden = BindingFlags.NonPublic | BindingFlags.Instance;
        int count = 101, requests = 0;
        var term = new { id = "term", schoolId = "school", status = "ACTIVE", name = "秋季学期" };
        var builder = WebApplication.CreateSlimBuilder();
        builder.Logging.ClearProviders();
        builder.WebHost.ConfigureKestrel(options => options.Listen(IPAddress.Loopback, 0));
        await using var service = builder.Build();
        service.Use(async (ctx, next) =>
        {
            Interlocked.Increment(ref requests);
            await Task.Delay(ctx.Request.Path.Value!.EndsWith("/device-overview") ? 70 : 10, ctx.RequestAborted);
            await next(ctx);
        });
        static IResult Payload(object data) => Results.Json(new { success = true, data });
        service.MapPost("/accounts/local/login", () => Payload(new { access_token = "fixture" }));
        service.MapGet("/api/v2/me/schools", () => Payload(new[]
        {
            new { role = "OWNER", school = new { id = "school", name = "测试学校", terms = new[] { term } } }
        }));
        const string schoolRoot = "/api/v2/admin/schools/school";
        service.MapGet(schoolRoot + "/current-term/administrative-classes", () => Payload(new { term, grades = Array.Empty<object>() }));
        service.MapGet(schoolRoot + "/classroom-screens", () => Payload(Enumerable.Range(1, count).Select(i =>
            new { id = $"s{i}", schoolId = "school", administrativeClassId = $"c{i}", name = $"前屏{i}", isActive = true, npepBindingRevision = 1 })));
        service.MapGet(schoolRoot + "/academic-structure", () => Payload(new
        {
            term, administrativeClasses = Enumerable.Range(1, count).Select(i => new { id = $"c{i}", name = $"班级{i}",
                isActive = true, grade = new { id = "G", name = "高一" }, code = $"{i}" })
        }));
        static string Id(int n) => $"10000000-0000-4000-8000-{n:D12}";
        service.MapGet("/api/v2/npep/schools/school/device-overview", (HttpContext ctx) =>
        {
            var cursor = ctx.Request.Query["cursor"].ToString();
            int offset = cursor.Length == 0 ? 0 : int.Parse(cursor[^6..]);
            int size = Math.Min(count - offset, 100);
            return Results.Json(new
            {
                protocolVersion = "0.1", requestId = ctx.Request.Headers["X-Request-Id"].ToString(),
                serverTime = DateTimeOffset.UtcNow, data = new
                {
                    items = Enumerable.Range(offset + 1, size).Select(i => new { deviceId = Id(i), schoolId = "school",
                        administrativeClassId = $"c{i}", screenBindingId = $"s{i}", bindingRevision = 1, bindingChanged = false,
                        deviceName = $"终端{i}", state = "ACTIVE", connectivity = "ONLINE", lastSeenAt = DateTimeOffset.UtcNow }),
                    nextCursor = offset + size < count ? Id(offset + size) : null
                }
            });
        });
        await service.StartAsync(token);
        using var client = new ConsoleClient(service.Urls.Single());
        var schools = await client.LoginAsync("TEST", "fixture", "fixture", token);
        var school = schools.Single();
        var window = new MainWindow { Width = 1000, Height = 720 };
        var type = typeof(MainWindow);
        var directory = type.GetField("_directoryClasses", hidden)!;
        var navigate = type.GetMethod("OpenShellTargetAsync", hidden)!;
        var classes = Find<ListBox>(window, "ClassPicker");
        type.GetMethod("ShowSignedIn", hidden)!.Invoke(window, [client, schools, "Fixture"]);
        window.Show();
        try
        {
            await (Task)type.GetMethod("ChangeSchoolAsync", hidden)!.Invoke(window, [school])!;
            await (Task)type.GetMethod("OpenClassDirectoryAsync", hidden)!.Invoke(window, null)!;
            await Until(Complete, "initial directory");
            foreach (int size in new[] { 101, 301 })
            {
                count = size;
                var usable = new List<double>();
                var full = new List<double>();
                var target = new List<double>();
                var totals = new HashSet<(int Navigation, int Target)>();
                for (int sample = -1; sample < 20; sample++)
                {
                    Interlocked.Exchange(ref requests, 0);
                    var watch = Stopwatch.StartNew();
                    await (Task)navigate.Invoke(window, [$"c{size}", null, "term", true, null])!;
                    Check(classes.IsEffectivelyEnabled && classes.IsEffectivelyVisible && classes.ItemCount == size &&
                        classes.SelectedItem is Classroom selected && selected.Id == $"c{size}", "last class actionable");
                    double first = watch.Elapsed.TotalMilliseconds;
                    while (!Complete()) await Task.Delay(1, token);
                    double settled = watch.Elapsed.TotalMilliseconds;
                    int navigationCalls = Interlocked.Exchange(ref requests, 0);
                    var picker = new AcademicTargetView(client, school, AcademicTargetKind.Teaching);
                    watch.Restart();
                    await picker.LoadAsync();
                    Check(Find<ListBox>(picker, "TargetRows").ItemCount == size, "teaching target directory");
                    double picked = watch.Elapsed.TotalMilliseconds;
                    picker.End();
                    if (sample < 0) continue;
                    usable.Add(first);
                    full.Add(settled);
                    target.Add(picked);
                    totals.Add((navigationCalls, requests));
                }
                Console.WriteLine($"{size} devices, n=20, median/P95 ms: actionable {Stats(usable)}, complete {Stats(full)}, teaching {Stats(target)}, requests (navigation, teaching) {string.Join(", ", totals)}");
            }
        }
        finally
        {
            type.GetField("_client", hidden)!.SetValue(window, null);
            window.Close();
        }

        bool Complete() => directory.GetValue(window) is IReadOnlyList<Classroom> rows && rows.Count == count &&
            rows.All(room => room.Screens.Single().Devices.Count == 1);
        static string Stats(List<double> values)
        {
            values.Sort();
            return $"{(values[9] + values[10]) / 2:F1}/{values[18]:F1}";
        }
    }
}
