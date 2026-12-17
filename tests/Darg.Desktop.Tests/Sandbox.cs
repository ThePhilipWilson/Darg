using Darg.Core;

namespace Darg.Desktop.Tests;

/// <summary>What keeps the integration tests off Philip's real data and machine: every instance lives
/// under the repo's .shots/integration (ignored by git), claude is tools/perf/fake_claude.py, and
/// notifications are captured instead of shown. Set once, before the app starts.</summary>
public static class Sandbox
{
    /// <summary>The repo the tests were built from (the folder with Darg.sln).</summary>
    public static string Repo { get; private set; } = "";

    /// <summary>.shots/integration: a folder per test, holding its instance, its project and its pictures.</summary>
    public static string Root { get; private set; } = "";

    /// <summary>What this run's tests share (the app's own home, the fake ~/.claude, claude.cmd and gh.cmd, the template
    /// repo, the run's lock): Root itself, or Root/_shard&lt;n&gt; when tools/test.ps1 runs the suite as several processes at
    /// once (DARG_TEST_SHARD, WOR-0226), each with the tests of its own classes. The tests' own folders stay in Root.</summary>
    public static string RunFolder { get; private set; } = "";

    /// <summary>How much longer than written a test's waits run (DARG_TEST_WAIT_SCALE, 1 to 20, set by tools/test.ps1 from how
    /// many other runs are going, WOR-0474): the waits assume a machine to themselves, and a drive shared by twelve suites
    /// makes every step slow without any being stuck.</summary>
    public static double WaitScale { get; private set; } = 1;

    /// <summary>DARG_TEST_ROOT as the run started with it, else empty.</summary>
    public static string ElsewhereRoot { get; private set; } = "";

    /// <summary>Every notification the app raised since the current test began.</summary>
    public static List<Notifier.Notification> Notifications { get; } = [];

    /// <summary>How long a fake claude turn streams by default (FAKE_SECONDS): set once for the process, so a test that
    /// changes it puts this back. Unset, fake claude's turns run 60 s.</summary>
    public const string FakeSeconds = "1";

    /// <summary>The fake claude's turn length and hold as the sandbox sets them, put back after every test
    /// (<see cref="ResetFakeTurnsAttribute"/>, WOR-0396): one test's <c>finally</c> left FAKE_SECONDS unset, and every later
    /// test in its shard process got 60 s turns and timed out waiting 30 s for one to end, a different set of tests each
    /// run as the shards' balance moved.</summary>
    public static void ResetFakeTurns()
    {
        Environment.SetEnvironmentVariable("FAKE_SECONDS", FakeSeconds);
        Environment.SetEnvironmentVariable("FAKE_HOLD", null);
    }

    /// <summary>The home folder the apps under test are given instead of the person's (no real ~/.claude read, WOR-0127).</summary>
    public static string UserFolder { get; private set; } = "";
    /// <summary>Where the app looks for the installed copy: this run's own folder, never the machine's (WOR-0248).</summary>
    public static InstalledPlaces Installed { get; private set; } = InstalledPlaces.Machine;

    static bool _done;
    static bool _set;
    static Exception? _failed;

    /// <summary>Set the sandbox up, once. One that failed part way (the folder's lock waited out, a file it couldn't write)
    /// throws again on every later call rather than returning: returning left DARG_HOME, claude and the logs as the
    /// process inherited them, so the app started on the real instance and wrote its stalls there (WOR-0341).</summary>
    public static void Init()
    {
        if (_failed is not null) throw new InvalidOperationException("The test sandbox couldn't be set up: " + _failed.Message, _failed);
        if (_done) return;
        _done = true;
        try { Setup(); _set = true; }
        catch (Exception e) { _failed = e; throw; }
    }

    static void Setup()
    {
        Repo = FindRepo();
        Root = Path.Combine(Repo, ".shots", "integration");
        var elsewhere = Environment.GetEnvironmentVariable("DARG_TEST_ROOT"); // read before ClearInherited clears it
        ElsewhereRoot = string.IsNullOrWhiteSpace(elsewhere) ? "" : Path.GetFullPath(elsewhere);
        if (ElsewhereRoot.Length > 0)
            // a faster drive for the sandboxes (WOR-0474: D: is a hard disk that twelve suites saturate); a folder per repo
            // folder, so two worktrees' runs never share one and the one-run-per-folder lock still means what it says
            Root = Path.Combine(ElsewhereRoot, Convert.ToHexString(System.Security.Cryptography.SHA256.HashData(System.Text.Encoding.UTF8.GetBytes(Repo.ToLowerInvariant())))[..10], "integration");
        var scale = Environment.GetEnvironmentVariable("DARG_TEST_WAIT_SCALE");
        WaitScale = double.TryParse(scale, System.Globalization.CultureInfo.InvariantCulture, out var s) && s >= 1 ? Math.Min(s, 20) : 1;
        Directory.CreateDirectory(Root);
        var shard =Environment.GetEnvironmentVariable("DARG_TEST_SHARD"); // read before ClearInherited clears it
        RunFolder = string.IsNullOrWhiteSpace(shard) ? Root : Directory.CreateDirectory(Path.Combine(Root, "_shard" + shard.Trim())).FullName;
        TakeFolder();
        ClearInherited();
        var appHome = Directory.CreateDirectory(Path.Combine(RunFolder, "_app")).FullName;
        // the app's stalls.log and perf.log, set here rather than left to App to work out from DARG_HOME: test stalls
        // (LeakTests, DargApp.Settle, TwoMachines.Git) landed in the real instance's stalls.log and skewed analyze.ps1 (WOR-0341)
        StallWatch.Shared.LogFile = Path.Combine(appHome, "stalls.log");
        PerfLog.Shared.LogFile = Path.Combine(appHome, "perf.log");

        // the person's own ~/.claude stays out of it: no real timings in the header, settings or CLAUDE.md read
        // (the apps are handed it through their own environment, DargApp.Environment; no process-wide DARG_HOME or home
        // folder: WOR-0509). CLAUDE_CONFIG_DIR stays a process variable, since the fake claude processes read it
        UserFolder = Directory.CreateDirectory(Path.Combine(RunFolder, "_user")).FullName;
        Environment.SetEnvironmentVariable("CLAUDE_CONFIG_DIR", Directory.CreateDirectory(Path.Combine(UserFolder, ".claude")).FullName);
        // nor the machine's installed copy of Darg (its record file, Darg.lnk shortcuts, default folder: WOR-0248)
        var install = Directory.CreateDirectory(Path.Combine(RunFolder, "_install")).FullName;
        Installed = new InstalledPlaces(Path.Combine(install, "installed-copy.txt"), [install], Path.Combine(install, "Programs", "Darg"));
        Environment.SetEnvironmentVariable("ANTHROPIC_MODEL", null);
        Environment.SetEnvironmentVariable("CLAUDE_DRAW_PORT", "9"); // nothing listens: the real claude-draw daemon is left alone

        // claude is the fake: a short turn of made-up tool calls, logging what it was given (FAKE_LOG, per test)
        var fake = Path.Combine(Repo, "tools", "perf", "fake_claude.py");
        var python = Environment.GetEnvironmentVariable("DARG_TEST_PYTHON") ?? (OperatingSystem.IsWindows() ? "python" : "python3");
        string claude;
        if (OperatingSystem.IsWindows())
        {
            claude = Path.Combine(RunFolder, "claude.cmd");
            File.WriteAllText(claude, $"@\"{python}\" \"{fake}\" %*\r\n");
        }
        else
        {
            claude = Path.Combine(RunFolder, "claude");
            File.WriteAllText(claude, $"#!/bin/sh\nexec \"{python}\" \"{fake}\" \"$@\"\n");
            File.SetUnixFileMode(claude, UnixFileMode.UserRead | UnixFileMode.UserWrite | UnixFileMode.UserExecute);
        }
        Environment.SetEnvironmentVariable("CLAUDE_PATH", claude);

        // gh is a fake too (tools/perf/fake_gh.py): the GitHub page reads a made-up repo, never GitHub itself
        var fakeGh = Path.Combine(Repo, "tools", "perf", "fake_gh.py");
        string gh;
        if (OperatingSystem.IsWindows())
        {
            gh = Path.Combine(RunFolder, "gh.cmd");
            File.WriteAllText(gh, $"@\"{python}\" \"{fakeGh}\" %*\r\n");
        }
        else
        {
            gh = Path.Combine(RunFolder, "gh");
            File.WriteAllText(gh, $"#!/bin/sh\nexec \"{python}\" \"{fakeGh}\" \"$@\"\n");
            File.SetUnixFileMode(gh, UnixFileMode.UserRead | UnixFileMode.UserWrite | UnixFileMode.UserExecute);
        }
        Environment.SetEnvironmentVariable("GH_PATH", gh);
        Environment.SetEnvironmentVariable("FAKE_SECONDS", FakeSeconds);
        Environment.SetEnvironmentVariable("FAKE_RATE", "4");
        Environment.SetEnvironmentVariable("FAKE_RESULT", "200");
        Environment.SetEnvironmentVariable("FAKE_TOUCH", "0");
        // the app's sync rounds fetch from and push to a local bare repo: two minutes, not 30 s, before that reads as offline
        // on a machine loaded with other suites (WOR-0338)
        SyncRequest.DefaultNetworkWait = TimeSpan.FromMinutes(2);
        // no spare Fettle session (WOR-0235) unless a test is about it: one starting a few seconds in would add a claude
        // start to every test that counts them
        Darg.Desktop.ViewModels.MascotViewModel.SpareAfter = null;

        ChildProcesses.TieToThisProcess(); // fake agents die with the test run, as real ones die with the app
        // the drive's free space (WOR-0278) and the commit charge (WOR-0294) are DargApp.Readings, plenty and low unless a
        // test sets its own: the real disk running low or a busy machine would hold every agent (WOR-0275, WOR-0498)
        MemoryCharge.HoldAbovePercent = MemoryCharge.DefaultPercent;
    }

    /// <summary>Environment variables a test run may keep: the python for the fake claude, Core's live-test switch, the git
    /// traces of <see cref="TestProfile"/>.</summary>
    static readonly string[] Keep = ["DARG_TEST_PYTHON", "DARG_LIVE", "DARG_TEST_PROFILE"];

    /// <summary>Clear every DARG_ and WORKBENCH_ variable this process inherited (but <see cref="Keep"/>): whatever
    /// started the run (the live copy's DARG_LIVE_*, a debug DARG_SECTION or DARG_AGENT, a DARG_INSTANCE) must
    /// not reach the app under test, which would otherwise think it is the live copy and point at the real one.
    /// Every one, not a list of known names, so a variable added later is cleared too.</summary>
    public static void ClearInherited()
    {
        foreach (var name in Environment.GetEnvironmentVariables().Keys.Cast<string>())
            if ((name.StartsWith("DARG_", StringComparison.OrdinalIgnoreCase) || name.StartsWith("WORKBENCH_", StringComparison.OrdinalIgnoreCase))
                && !Keep.Contains(name, StringComparer.OrdinalIgnoreCase))
                Environment.SetEnvironmentVariable(name, null);
    }

    static FileStream? _lock;

    /// <summary>One test run per repo folder at a time: each test wipes its own folder under .shots/integration,
    /// so a second run there would delete the first one's instance mid-test. A run that finds the folder taken
    /// waits for it (saying whose it is) and gives up after ten minutes. The lock goes when the process does.</summary>
    static void TakeFolder()
    {
        var path = Path.Combine(RunFolder, ".lock");
        var end = DateTime.UtcNow.AddMinutes(10);
        var said = false;
        while (true)
        {
            try
            {
                _lock = new FileStream(path, FileMode.OpenOrCreate, FileAccess.ReadWrite, FileShare.Read);
                _lock.SetLength(0);
                var me = System.Text.Encoding.UTF8.GetBytes($"pid {Environment.ProcessId}, started {DateTime.Now:yyyy-MM-dd HH:mm:ss}");
                _lock.Write(me);
                _lock.Flush();
                return;
            }
            catch (IOException)
            {
                var who = Holder(path);
                if (DateTime.UtcNow > end)
                    throw new InvalidOperationException($"Another integration test run has had {RunFolder} for ten minutes ({who}). Not running alongside it.");
                if (!said) { Console.Error.WriteLine($"Waiting for another integration test run in this folder to finish ({who})."); said = true; }
                Thread.Sleep(1000);
            }
        }
    }

    static string Holder(string path)
    {
        try
        {
            using var f = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite);
            using var r = new StreamReader(f);
            return r.ReadToEnd();
        }
        catch (IOException) { return "unknown"; }
    }

    /// <summary>Throws unless the sandbox was set up whole and the app's instance folder, stalls.log and perf.log are inside
    /// it: a test must never reach the real instance.</summary>
    public static void Check(string instanceFolder)
    {
        if (!_set) throw new InvalidOperationException("The test sandbox wasn't set up" + (_failed is null ? "." : ": " + _failed.Message) + " Refusing to run.");
        var folder = Path.GetFullPath(instanceFolder);
        if (!folder.StartsWith(Path.GetFullPath(Root), StringComparison.OrdinalIgnoreCase))
            throw new InvalidOperationException($"The instance folder is {folder}, outside the test sandbox {Root}. Refusing to run.");
        if ((Outside(StallWatch.Shared.LogFile) ?? Outside(PerfLog.Shared.LogFile)) is { } log)
            throw new InvalidOperationException($"The app logs to {log}, outside the test sandbox's {RunFolder}. Refusing to run.");
    }

    /// <summary>The log file if it is unset or outside <see cref="RunFolder"/>, else null.</summary>
    public static string? Outside(string? log) =>
        log is not null && Path.GetFullPath(log).StartsWith(Path.GetFullPath(RunFolder) + Path.DirectorySeparatorChar, StringComparison.OrdinalIgnoreCase)
            ? null : log ?? "(nowhere set)";

    static string FindRepo()
    {
        for (var d = new DirectoryInfo(AppContext.BaseDirectory); d is not null; d = d.Parent)
            if (File.Exists(Path.Combine(d.FullName, "Darg.sln"))) return d.FullName;
        throw new InvalidOperationException("Couldn't find Darg.sln above " + AppContext.BaseDirectory);
    }
}
