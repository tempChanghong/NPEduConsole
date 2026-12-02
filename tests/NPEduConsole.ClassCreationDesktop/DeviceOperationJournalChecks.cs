using System.Diagnostics;
using NPEduConsole.App;

internal static partial class Program
{
    private static readonly DeviceOperationScope SoftwareJournalScope = new(
        "http://127.0.0.1:12345/", "fixture-owner", "school-a", "screen-a", "software-maintenance");
    private static readonly DeviceOperationScope ReplacementJournalScope = SoftwareJournalScope with {Kind = "screen-replacement"};
    private static readonly DeviceOperationEntry SoftwareJournalEntry = new(
        Guid.Parse("4c101d1d-1fe2-4f5f-832e-c8d7959122ba"), Guid.Parse("25b58546-fe4d-40af-848e-8df7051e9a91"), 12,
        ExpectedRevision: 5, Action: "WITHDRAW_INVITATION", EnrollmentId: Guid.Parse("ee521a3d-b11e-4d66-913c-c80a390225e3"));
    private static readonly DeviceOperationEntry ReplacementJournalEntry = new(
        Guid.Parse("ae33a0d7-0175-4c44-92c6-b1d0a4a60362"), SoftwareJournalEntry.DeviceId, 12,
        Action: "REJECT", PairingId: Guid.Parse("709db254-07b1-4c96-a2bc-df2d958012bb"));

    private static int CheckDeviceOperationJournal()
    {
        var profile = Directory.CreateTempSubdirectory("npedu-device-operation-journal-");
        try
        {
            using (var original = StartJournalWorker("reserve"))
            {
                using var deadline = new CancellationTokenSource(TimeSpan.FromSeconds(10));
                try
                {
                    var ready = original.StandardOutput.ReadLineAsync(deadline.Token).AsTask().GetAwaiter().GetResult();
                    Check(ready == "ready", "the first process must persist both IDs before it is stopped");
                }
                finally
                {
                    if (!original.HasExited) original.Kill();
                    Check(original.WaitForExit(10000), "the original process did not exit");
                }
            }
            using (var reopened = StartJournalWorker("recover"))
            {
                if (!reopened.WaitForExit(10000)) { reopened.Kill(); reopened.WaitForExit(); }
                Check(reopened.ExitCode == 0, "the fresh process must recover both exact records without crossing identities");
            }

            string directory = Path.Combine(profile.FullName, "device-operation-recovery");
            string file = Directory.GetFiles(directory, "*.json").Single();
            File.WriteAllText(file, "{}");
            var journal = new DeviceOperationJournal(profile.FullName);
            try
            {
                journal.Reserve(ReplacementJournalScope, ReplacementJournalEntry);
                throw new InvalidOperationException("an unreadable record must block a replacement reservation");
            }
            catch (InvalidDataException) { }
            Console.WriteLine("PASS C04/C05 journal: exact IDs survive process termination, with actor/server/school/screen/workflow isolation and guarded mutation.");
            return 0;
        }
        finally
        {
            if (profile.Parent?.FullName == Path.TrimEndingDirectorySeparator(Path.GetFullPath(Path.GetTempPath())) &&
                profile.Name.StartsWith("npedu-device-operation-journal-", StringComparison.Ordinal))
                profile.Delete(recursive: true);
        }

        Process StartJournalWorker(string phase)
        {
            string host = Environment.ProcessPath ?? throw new InvalidOperationException("Missing test process path.");
            var start = new ProcessStartInfo(host) {UseShellExecute = false, RedirectStandardOutput = true, RedirectStandardInput = true, CreateNoWindow = true};
            if (Path.GetFileNameWithoutExtension(host).Equals("dotnet", StringComparison.OrdinalIgnoreCase))
                start.ArgumentList.Add(typeof(Program).Assembly.Location);
            foreach (var arg in new[] {"--device-operation-journal-worker", profile.FullName, phase})
                start.ArgumentList.Add(arg);
            return Process.Start(start) ?? throw new InvalidOperationException("Could not start the isolated journal process.");
        }
    }

    private static int RunDeviceOperationJournalWorker(string profile, string phase)
    {
        var journal = new DeviceOperationJournal(profile);
        if (phase == "reserve")
        {
            Check(journal.Reserve(SoftwareJournalScope, SoftwareJournalEntry), "the first software request reserves its slot");
            Check(journal.Reserve(ReplacementJournalScope, ReplacementJournalEntry), "the first replacement request reserves its separate slot");
            Console.WriteLine("ready");
            Console.ReadLine();
            return 0;
        }
        if (phase != "recover") return 2;
        Check(journal.Read(SoftwareJournalScope) == SoftwareJournalEntry &&
            journal.Read(ReplacementJournalScope) == ReplacementJournalEntry, "both original operations survive reopening");
        foreach (var other in new[] {SoftwareJournalScope with {AccountId = "another-admin"}, SoftwareJournalScope with {SchoolId = "school-b"},
            SoftwareJournalScope with {ScreenId = "screen-b"}, SoftwareJournalScope with {Server = "http://127.0.0.1:12346/"}})
            Check(journal.Read(other) is null, "other authenticated scopes cannot rehydrate an operation");
        Check(!journal.Reserve(SoftwareJournalScope, SoftwareJournalEntry with {RequestId = Guid.NewGuid()}) &&
            !journal.Remove(SoftwareJournalScope, ReplacementJournalEntry.RequestId) &&
            journal.Remove(SoftwareJournalScope, SoftwareJournalEntry.RequestId) && journal.Read(SoftwareJournalScope) is null,
            "another local process cannot replace or remove a different pending request");
        return 0;
    }
}
