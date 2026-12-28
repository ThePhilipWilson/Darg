#pragma warning disable RS0030, SEAM001 // contract test of the harness every integration test is built on: the real folders, environment variables and fake programs the app under test runs against
using Darg.Core;

namespace Darg.Desktop.Tests;

public static class Sandbox
{
    public static string Repo { get; private set; } = "";

    public static string Root { get; private set; } = "";

    public static string RunFolder { get; private set; } = "";

    public static double WaitScale { get; private set; } = 1;

    public static string ElsewhereRoot { get; private set; } = "";

    public static List<Notifier.Notification> Notifications { get; } = [];

    public const string FakeSeconds = "1";

    public static void ResetFakeTurns()
    {
        Environment.SetEnvironmentVariable("FAKE_SECONDS", FakeSeconds);
        Environment.SetEnvironmentVariable("FAKE_HOLD", null);
    }

    public static string UserFolder { get; private set; } = "";
    public static InstalledPlaces Installed { get; private set; } = InstalledPlaces.Machine(Darg.Core.Platform.Adapters.DiskFileStore.Instance, new Darg.Core.Platform.Adapters.SystemEnvironment());

    static bool _done;
    static bool _set;
    static Exception? _failed;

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
        var elsewhere = Environment.GetEnvironmentVariable("DARG_TEST_ROOT");
        ElsewhereRoot = string.IsNullOrWhiteSpace(elsewhere) ? "" : Path.GetFullPath(elsewhere);
        if (ElsewhereRoot.Length > 0)
            Root = Path.Combine(ElsewhereRoot, Convert.ToHexString(System.Security.Cryptography.SHA256.HashData(System.Text.Encoding.UTF8.GetBytes(Repo.ToLowerInvariant())))[..10], "integration");
        var scale = Environment.GetEnvironmentVariable("DARG_TEST_WAIT_SCALE");
        WaitScale = double.TryParse(scale, System.Globalization.CultureInfo.InvariantCulture, out var s) && s >= 1 ? Math.Min(s, 20) : 1;
        Directory.CreateDirectory(Root);
        var shard =Environment.GetEnvironmentVariable("DARG_TEST_SHARD");
        RunFolder = string.IsNullOrWhiteSpace(shard) ? Root : Directory.CreateDirectory(Path.Combine(Root, "_shard" + shard.Trim())).FullName;
        TakeFolder();
        ClearInherited();
        var appHome = Directory.CreateDirectory(Path.Combine(RunFolder, "_app")).FullName;
        StallWatch.Shared.Files = Darg.Core.Platform.Adapters.DiskFileStore.Instance;
        PerfLog.Shared.Files = Darg.Core.Platform.Adapters.DiskFileStore.Instance;
        StallWatch.Shared.LogFile = Path.Combine(appHome, "stalls.log");
        PerfLog.Shared.LogFile = Path.Combine(appHome, "perf.log");

        UserFolder = Directory.CreateDirectory(Path.Combine(RunFolder, "_user")).FullName;
        Environment.SetEnvironmentVariable("CLAUDE_CONFIG_DIR", Directory.CreateDirectory(Path.Combine(UserFolder, ".claude")).FullName);
        var install = Directory.CreateDirectory(Path.Combine(RunFolder, "_install")).FullName;
        Installed = new InstalledPlaces(Path.Combine(install, "installed-copy.txt"), [install], Path.Combine(install, "Programs", "Darg"), Darg.Core.Platform.Adapters.DiskFileStore.Instance, new Darg.Core.Platform.Adapters.SystemEnvironment());
        Environment.SetEnvironmentVariable("ANTHROPIC_MODEL", null);
        Environment.SetEnvironmentVariable("CLAUDE_DRAW_PORT", "9");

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
        SyncRequest.DefaultNetworkWait = TimeSpan.FromMinutes(2);
        Darg.Desktop.ViewModels.MascotViewModel.SpareAfter = null;

        ChildProcesses.TieToThisProcess();
        MemoryCharge.HoldAbovePercent = MemoryCharge.DefaultPercent;
    }

    static readonly string[] Keep = ["DARG_TEST_PYTHON", "DARG_LIVE", "DARG_TEST_PROFILE"];

    public static void ClearInherited()
    {
        foreach (var name in Environment.GetEnvironmentVariables().Keys.Cast<string>())
            if ((name.StartsWith("DARG_", StringComparison.OrdinalIgnoreCase) || name.StartsWith("WORKBENCH_", StringComparison.OrdinalIgnoreCase))
                && !Keep.Contains(name, StringComparer.OrdinalIgnoreCase))
                Environment.SetEnvironmentVariable(name, null);
    }

    static FileStream? _lock;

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

    public static void Check(string instanceFolder)
    {
        if (!_set) throw new InvalidOperationException("The test sandbox wasn't set up" + (_failed is null ? "." : ": " + _failed.Message) + " Refusing to run.");
        var folder = Path.GetFullPath(instanceFolder);
        if (!folder.StartsWith(Path.GetFullPath(Root), StringComparison.OrdinalIgnoreCase))
            throw new InvalidOperationException($"The instance folder is {folder}, outside the test sandbox {Root}. Refusing to run.");
        if ((Outside(StallWatch.Shared.LogFile) ?? Outside(PerfLog.Shared.LogFile)) is { } log)
            throw new InvalidOperationException($"The app logs to {log}, outside the test sandbox's {RunFolder}. Refusing to run.");
    }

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
