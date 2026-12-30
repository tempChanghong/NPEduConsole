using System.Net;
using System.Reflection;
using Avalonia;
using Avalonia.Automation;
using Avalonia.Controls;
using Avalonia.Headless;
using Avalonia.LogicalTree;
using Avalonia.Threading;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Http;
using Microsoft.Extensions.Logging;
using NPEduConsole.App;
using NPEduConsole.Core;

internal static partial class Program
{
    private static int CheckClassroomDirectoryLoading(bool benchmark = false)
    {
        AppBuilder.Configure<ConsoleApplication>().UseHeadless(new AvaloniaHeadlessPlatformOptions()).SetupWithoutStarting();
        using var end = new CancellationTokenSource(TimeSpan.FromSeconds(benchmark ? 90 : 25));
        int result = 1;
        Dispatcher.UIThread.Post(async () =>
        {
            try
            {
                if (benchmark) await BenchmarkClassroomDirectoryAsync(end.Token);
                else await ExerciseClassroomDirectoryAsync(end.Token);
                result = 0;
            }
            catch (Exception error) { Console.Error.WriteLine(error); }
            finally { await end.CancelAsync(); }
        });
        Dispatcher.UIThread.MainLoop(end.Token);
        return result;
    }

    private sealed class DeviceDirectoryGate
    {
        public TaskCompletionSource Started { get; } = new(TaskCreationOptions.RunContinuationsAsynchronously);
        public TaskCompletionSource Released { get; } = new(TaskCreationOptions.RunContinuationsAsynchronously);
    }

    private static async Task ExerciseClassroomDirectoryAsync(CancellationToken token)
    {
        const string first = "dir-a", second = "dir-b", native = "10000000-0000-4000-8000-000000000001";
        const BindingFlags hidden = BindingFlags.NonPublic | BindingFlags.Instance;
        int revision = 1;
        var outage = new DeviceDirectoryGate();
        var wrongBinding = new DeviceDirectoryGate();
        var current = new DeviceDirectoryGate();
        var handover = new DeviceDirectoryGate();
        var oldSchool = new DeviceDirectoryGate();
        var oldTerm = new DeviceDirectoryGate();
        var oldLogin = new DeviceDirectoryGate();
        var denied = new DeviceDirectoryGate();
        var gates = new[] { outage, wrongBinding, current, handover, oldSchool, oldTerm, oldLogin, denied };
        int firstReads = 0;
        int scenario = 0;
        var pageTwo = new DeviceDirectoryGate();
        var aborted = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var builder = WebApplication.CreateSlimBuilder();
        builder.Logging.ClearProviders();
        builder.WebHost.ConfigureKestrel(options => options.Listen(IPAddress.Loopback, 0));
        await using var service = builder.Build();
        service.MapPost("/accounts/local/login", () => Payload(new { access_token = "local.fixture.session" }));
        service.MapPost("/accounts/logout", () => Results.NoContent());
        service.MapGet("/accounts/profile", () => Payload(new { id = "directory-admin" }));
        var successor = Guid.NewGuid();
        service.MapGet($"/api/v2/npep/schools/{first}/screen-bindings/{Binding(first)}/replacements", (HttpContext ctx) => Results.Json(new
        {
            protocolVersion = "0.16", requestId = ctx.Request.Headers["X-Request-Id"].ToString(),
            serverTime = DateTimeOffset.UtcNow, data = new
            {
                items = Array.Empty<object>(), latestHandover = new
                {
                    pairingId = Guid.NewGuid(), deviceName = "新终端", appVersion = "1.1.15", expiresAt = DateTimeOffset.UtcNow.AddMinutes(5),
                    expectedDeviceId = native, currentDeviceName = "原终端", expectedBindingRevision = 4,
                    state = "ACTIVATED", progress = "REPORTED", deviceId = successor, firstReportedAt = DateTimeOffset.UtcNow
                }
            }
        }));
        service.MapGet("/api/v2/me/schools", () => Volatile.Read(ref scenario) switch
        {
            4 => Payload(Array.Empty<object>()),
            5 => Results.StatusCode(401),
            _ => Payload(new[]
            {
                new { role = "OWNER", school = SchoolRow(first, Volatile.Read(ref revision)) },
                new { role = "OWNER", school = SchoolRow(second, 1) }
            })
        });
        service.MapGet("/api/v2/admin/schools/{school}/classroom-screens", (string school) =>
            Volatile.Read(ref scenario) >= 4 ? Results.StatusCode(503) : Payload(new[]
        {
            new { id = Binding(school), schoolId = school, administrativeClassId = school + "-class", name = school + " 前屏",
                isActive = true, npepBindingRevision = 4 }
        }));
        service.MapGet("/api/v2/admin/schools/{school}/academic-structure", (string school, string termId) => Payload(new
        {
            term = new { id = termId, status = "ACTIVE" },
            administrativeClasses = new[]
            {
                new { id = school + "-class", name = school + " 行政班", isActive = true, grade = new { id = "G", name = "高一" }, code = "1" },
                new { id = school + "-empty", name = school + " 空班", isActive = true, grade = new { id = "G", name = "高一" }, code = "2" }
            }
        }));
        service.MapGet("/api/v2/npep/schools/{school}/device-overview", async (HttpContext ctx, string school) =>
        {
            int mode = Volatile.Read(ref scenario);
            if (school == second && mode != 0)
            {
                bool next = ctx.Request.Query.ContainsKey("cursor");
                if (next && mode == 1)
                {
                    pageTwo.Started.TrySetResult();
                    await pageTwo.Released.Task.WaitAsync(token);
                    return Results.StatusCode(503);
                }
                return Results.Json(new
                {
                    protocolVersion = "0.1", requestId = ctx.Request.Headers["X-Request-Id"].ToString(),
                    serverTime = DateTimeOffset.UtcNow, data = new
                    {
                        items = new[] { new { deviceId = native, schoolId = school, administrativeClassId = school + "-class",
                            screenBindingId = Binding(school), bindingRevision = 4, bindingChanged = mode == 3,
                            deviceName = "未核实终端", state = "ACTIVE", connectivity = "ONLINE", lastSeenAt = DateTimeOffset.UtcNow } },
                        nextCursor = mode == 3 ? null : native
                    }
                });
            }
            int index = school == first ? Interlocked.Increment(ref firstReads) - 1 : -1;
            if (index >= 0 && index < gates.Length)
            {
                if (gates[index] == oldSchool) ctx.RequestAborted.Register(() => aborted.TrySetResult());
                gates[index].Started.TrySetResult();
                await gates[index].Released.Task;
            }
            if (index == 0) return Results.StatusCode(503);
            if (index == Array.IndexOf(gates, denied)) return Results.Json(new
            {
                protocolVersion = "0.1", requestId = ctx.Request.Headers["X-Request-Id"].ToString(),
                serverTime = DateTimeOffset.UtcNow, error = new { code = "SCHOOL_ADMIN_REQUIRED" }
            }, statusCode: 403);
            return Results.Json(new
            {
                protocolVersion = "0.1", requestId = ctx.Request.Headers["X-Request-Id"].ToString(),
                serverTime = DateTimeOffset.UtcNow, data = new
                {
                    items = new[] { new { deviceId = native, schoolId = school, administrativeClassId = school + "-class",
                        screenBindingId = Binding(school), bindingRevision = index == 1 ? 3 : 4, bindingChanged = false,
                        deviceName = school + " 终端", state = "ACTIVE", connectivity = "ONLINE", lastSeenAt = DateTimeOffset.UtcNow } },
                    nextCursor = (string?)null
                }
            });
        });
        await service.StartAsync(token);
        using var client = new ConsoleClient(service.Urls.Single());
        var schools = await client.LoginAsync("TEST", "fixture", "fixture", token);
        var a = schools.Single(school => school.Id == first);
        var b = schools.Single(school => school.Id == second);
        var window = new MainWindow { Width = 840, Height = 550 };
        var type = typeof(MainWindow);
        type.GetMethod("ShowSignedIn", hidden)!.Invoke(window, [client, schools, "Fixture"]);
        window.Show();
        var classes = Find<ListBox>(window, "ClassPicker");
        var search = Find<ShellObjectPicker>(window, "ObjectPicker");
        var screenCards = Find<StackPanel>(window, "ScreenCards");
        try
        {
            var opening = ChangeSchool(a);
            await outage.Started.Task.WaitAsync(token);
            await WaitFor(() => classes.ItemCount == 2 && search.Results.Any(item => item.ScreenId == Binding(first)),
                "C10: device overview blocked administrative classes or registered-screen search");
            Check(opening.IsCompletedSuccessfully, "selecting the school should finish before device overview");
            await OpenClassPage();
            ChooseClass(first);
            await WaitFor(() => ScreenText().Contains("正在读取设备状态"), "registered screen should be visible while device evidence waits");
            search.Open();
            search.SearchText = "前屏";
            await WaitFor(() => search.Results is [var result] && result.ScreenId == Binding(first),
                "global search did not filter to the registered screen while loading");
            outage.Released.TrySetResult();
            await WaitFor(() => ScreenText().Contains("设备状态暂不可用"), "failed status must be displayed separately from the directory");
            Check(classes.ItemCount == 2 && search.IsOpen && search.SearchText == "前屏" && search.Results.Single().ScreenId == Binding(first),
                "device failure must preserve the selected directory and open search query");
            search.Close();
            Console.WriteLine("PASS registered screens, class selection and search work before device overview and survive a 503.");

            await ChangeSchool(a);
            await wrongBinding.Started.Task.WaitAsync(token);
            await OpenClassPage();
            ChooseClass(first);
            wrongBinding.Released.TrySetResult();
            await WaitFor(() => !ScreenText().Contains("正在读取设备状态"), "mismatched binding should finish loading");
            Check(ScreenText().Contains("设备状态暂不可用") && !ScreenText().Contains("dir-a 终端"),
                "an earlier binding revision cannot become current or imply an unbound screen");

            await ChangeSchool(a);
            await current.Started.Task.WaitAsync(token);
            await OpenClassPage();
            ChooseClass(first);
            var firstCard = screenCards.Children.Single();
            search.Open();
            search.SearchText = "前屏";
            await WaitFor(() => search.Results is [var result] && result.ScreenId == Binding(first), "reopened query was not applied");
            var directory = Find<SchoolDeviceDirectoryView>(window, "DeviceDirectory");
            directory.SetSnapshot(new SchoolOverview(a, new(first + "-1", "当前学期", "ACTIVE"), new(1, 2, 1),
                [new(first + "-class", "行政班", Binding(first), "前屏", new("UNKNOWN", null), new("UNKNOWN", null))],
                [], DateTimeOffset.UtcNow), "正在核对");
            var query = Find<TextBox>(directory, "DeviceSearch");
            var matches = Find<ListBox>(directory, "DeviceDirectoryRows");
            query.Text = "高一 终端";
            await WaitFor(() => matches.ItemCount == 0, "device name must not match before verification");
            current.Released.TrySetResult();
            await WaitFor(() => ScreenText().Contains("dir-a 终端"), "matching evidence should paint the active screen");
            await WaitFor(() => matches.Items.OfType<OverviewScreenItem>().SingleOrDefault()?.ScreenId == Binding(first),
                "an already entered device name must match when the directory settles");
            query.Clear();
            Check(ReferenceEquals(firstCard, screenCards.Children.Single()) && search.IsOpen && search.SearchText == "前屏" &&
                (classes.SelectedItem as Classroom)?.Id == first + "-class", "device completion must keep the existing screen card, selected class and search");
            search.Close();
            Console.WriteLine("PASS device enrichment preserves the selected room, existing screen control and open search; wrong binding revision was ignored.");

            await ChangeSchool(a);
            await handover.Started.Task.WaitAsync(token);
            await OpenClassPage();
            ChooseClass(first);
            Click(screenCards.GetLogicalDescendants().OfType<Button>().Single(button =>
                AutomationProperties.GetAutomationId(button) == "OpenScreenReplacement-" + Binding(first)));
            var review = Find<ScreenReplacementView>(window, "ScreenReplacementWorkspace");
            await WaitFor(() => Find<TextBlock>(review, "ReplacementLatestText").Text?.Contains(successor.ToString("D")) == true,
                "school did not confirm the successor while the device overview waited");
            handover.Released.TrySetResult();
            await WaitFor(() => ScreenText().Contains("设备状态暂不可用"), "the late predecessor was attached after an observed handover");
            Check(review.IsVisible && !ScreenText().Contains("dir-a 终端"), "the review and confirmed successor must outlive the late predecessor");
            Console.WriteLine("PASS an observed replacement fenced a late predecessor even at the same binding revision.");

            await ChangeSchool(a);
            await oldSchool.Started.Task.WaitAsync(token);
            await ChangeSchool(b);
            await OpenClassPage();
            ChooseClass(second);
            await aborted.Task.WaitAsync(TimeSpan.FromSeconds(3), token);
            oldSchool.Released.TrySetResult();
            await WaitFor(() => ScreenText().Contains("dir-b 终端"), "second school did not receive its device evidence");
            Check(!ScreenText().Contains("dir-a 终端") && search.Results.All(row => row.ClassId.StartsWith(second, StringComparison.Ordinal)),
                "late old-school response leaked into the new school");

            Volatile.Write(ref scenario, 1);
            var navigate = (Task)type.GetMethod("OpenShellTargetAsync", hidden)!.Invoke(window,
                [second + "-class", null, second + "-1", true, null])!;
            await pageTwo.Started.Task.WaitAsync(token);
            await navigate.WaitAsync(TimeSpan.FromSeconds(2), token);
            Check(classes.IsEffectivelyEnabled && classes.SelectedItem is Classroom { Id: "dir-b-class" } &&
                ScreenText().Contains("正在读取设备状态") && !ScreenText().Contains("未核实终端"),
                "search navigation must not wait for page two or expose first-page devices");
            pageTwo.Released.TrySetResult();
            var warning = Find<TextBlock>(window, "DevicePageNotice");
            await WaitFor(() => warning.IsVisible && ScreenText().Contains("第 2 页"), "page-two failure is explicit");
            Check(!ScreenText().Contains("未核实终端") && !ScreenText().Contains("暂无有效绑定") &&
                !screenCards.GetLogicalDescendants().OfType<Button>().Any(b => b.Content as string == "配置口令接入"),
                "missing evidence must not authorize pairing or equipment actions");
            var refresh = Find<Button>(window, "RefreshClassDirectoryButton");
            Volatile.Write(ref scenario, 2);
            Click(refresh);
            await WaitFor(() => warning.IsVisible && ScreenText().Contains("第 2 页"), "repeated cursor invalidates snapshot");
            Volatile.Write(ref scenario, 3);
            Click(refresh);
            await WaitFor(() => !warning.IsVisible && ScreenText().Contains("绑定"), "changed binding is not a vacant device");
            Check(ScreenText().Contains("设备状态暂不可用"), "changed binding must be explicit");
            Volatile.Write(ref scenario, 0);
            Click(refresh);
            await WaitFor(() => ScreenText().Contains("dir-b 终端") && !warning.IsVisible, "refresh restores verified devices");
            Console.WriteLine("PASS canceled stale lookup, delayed second page, partial failure, cursor loop, changed binding and retry.");

            foreach (int failure in new[] { 4, 5 })
            {
                Volatile.Write(ref scenario, failure);
                try
                {
                    await client.GetClassroomDirectoryAsync(second, token);
                    throw new InvalidOperationException("grant loss must invalidate directory");
                }
                catch (ConsoleApiException error)
                {
                    Check(failure == 4 ? error is { StatusCode: 403, Code: "SCHOOL_ADMIN_REQUIRED" } : error.StatusCode == 401,
                        "screen registration 503 cannot hide concurrent loss of membership or login");
                }
            }
            Volatile.Write(ref scenario, 0);
            Console.WriteLine("PASS grant loss and login expiry take priority over registration outage.");

            await ChangeSchool(a);
            await oldTerm.Started.Task.WaitAsync(token);
            Volatile.Write(ref revision, 2);
            // Leave the replacement request in flight while the old term replies.
            await ChangeSchool(a);
            await oldLogin.Started.Task.WaitAsync(token);
            await OpenClassPage();
            ChooseClass(first);
            oldTerm.Released.TrySetResult();
            await Task.Delay(100, token);
            Check((classes.SelectedItem as Classroom)?.TermId == first + "-2" && ScreenText().Contains("正在读取设备状态"),
                "late old-term response settled the new term's device lookup");

            var signingOut = (Task)type.GetMethod("SignOutAsync", hidden)!.Invoke(window, null)!;
            oldLogin.Released.TrySetResult();
            await signingOut;
            await Task.Delay(100, token);
            Check(classes.ItemCount == 0 && search.Results.Count == 0 && screenCards.Children.Count == 0,
                "late device evidence survived logout");

            using var nextClient = new ConsoleClient(service.Urls.Single());
            var nextSchools = await nextClient.LoginAsync("TEST", "fixture", "fixture", token);
            type.GetMethod("ShowSignedIn", hidden)!.Invoke(window, [nextClient, nextSchools, "Reopened"]);
            await ChangeSchool(nextSchools.Single(school => school.Id == first));
            await denied.Started.Task.WaitAsync(token);
            Check(classes.ItemCount == 2, "fresh school scope should show its valid catalogue while device authorization waits");
            denied.Released.TrySetResult();
            await WaitFor(() => classes.ItemCount == 0 && search.Results.Count == 0,
                "confirmed loss of school administration should retire the directory and global search");
            Console.WriteLine("PASS school, term and logout transitions discarded late responses; current school role loss cleared the scope.");
        }
        finally
        {
            pageTwo.Released.TrySetResult();
            foreach (var gate in gates) gate.Released.TrySetResult();
            type.GetField("_client", hidden)!.SetValue(window, null);
            window.Close();
        }

        Task<bool> ChangeSchool(School school) => (Task<bool>)type.GetMethod("ChangeSchoolAsync", hidden)!.Invoke(window, [school])!;
        Task OpenClassPage() => (Task)type.GetMethod("OpenClassDirectoryAsync", hidden)!.Invoke(window, null)!;
        void ChooseClass(string school) => classes.SelectedItem = classes.Items.OfType<Classroom>().Single(room => room.Id == school + "-class");
        string ScreenText() => string.Join(" ", screenCards.GetLogicalDescendants().OfType<TextBlock>().Select(control => control.Text));
        async Task WaitFor(Func<bool> ready, string failure)
        {
            for (int tries = 0; tries < 90; tries++)
            {
                if (ready()) return;
                await Task.Delay(20, token);
            }
            throw new InvalidOperationException(failure);
        }

        static object SchoolRow(string school, int term) => new { id = school, name = school, terms = new[] { new { id = school + "-" + term, status = "ACTIVE" } } };
        static string Binding(string school) => school + "-screen";
        static IResult Payload(object data) => Results.Json(new { success = true, data });
    }
}
