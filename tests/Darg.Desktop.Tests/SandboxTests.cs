using Avalonia.Headless.XUnit;
using Darg.Core;

namespace Darg.Desktop.Tests;

/// <summary>The app under test is cut off from whatever started the run and from the person's own files (WOR-0127).</summary>
public class SandboxTests
{
    // Run from the live copy (as Darg's own agents are), the app under test thought it was the live copy:
    // ⟳ live in its header, pointing at the real worktree and host process.
    /// <summary>WOR-0474: waits are stretched by DARG_TEST_WAIT_SCALE (never shortened), and the sandbox may sit on another
    /// drive (DARG_TEST_ROOT) in a folder named for its repo folder.</summary>
    [AvaloniaFact]
    public void The_wait_scale_and_the_sandbox_root_follow_the_environment()
    {
        Sandbox.Init();
        Assert.InRange(Sandbox.WaitScale, 1, 20);
        if (Sandbox.ElsewhereRoot.Length > 0) Assert.StartsWith(Sandbox.ElsewhereRoot, Path.GetFullPath(Sandbox.Root), StringComparison.OrdinalIgnoreCase);
    }

    [AvaloniaFact]
    public async Task The_app_under_test_is_not_the_live_copy()
    {
        using var app = DargApp.Make();
        await app.Start();
        Assert.Null(app.Main.Restart.Live);
    }

    // The header showed the real "today 6h 12m" read from ~/.claude/stats/timings, so every picture differed.
    [AvaloniaFact]
    public async Task The_header_reads_no_real_timings()
    {
        using var app = DargApp.Make();
        await app.Start();
        Assert.StartsWith(Path.GetFullPath(Sandbox.Root), Path.GetFullPath(Sandbox.UserFolder), StringComparison.OrdinalIgnoreCase);
        Assert.Null(WorkTimer.FromConfig(home: app.Env.UserProfileFolder)); // what the header's UsageViewModel reads: null hides "today"
        await DargApp.Settle(500);
        Assert.Equal("", app.Main.Usage.Today);
    }

    // WOR-0249: one test's usage reading stayed in the shared meter and showed the bar in every later test's header,
    // where the title bar test's hit landed on it
    [AvaloniaFact]
    public async Task A_usage_reading_from_one_test_does_not_reach_the_next()
    {
        using (var first = DargApp.Make("A_usage_reading_from_one_test_does_not_reach_the_next_1"))
        {
            await first.Start();
            UsageMeter.Shared.Report(new UsageLimited("allowed", null, null) { Windows = [new(UsageWindow.FiveHour, 0.5, DateTimeOffset.Now.AddHours(2), "allowed")] });
            await first.Until(() => first.Main.Usage.Visible, "the bar to show in the first app");
        }
        using var next = DargApp.Make("A_usage_reading_from_one_test_does_not_reach_the_next_2");
        await next.Start();
        await DargApp.Settle(200);
        Assert.False(next.Main.Usage.Visible, "the next test's header has no reading");
    }

    // WOR-0341: the real instance's stalls.log held stalls whose stacks were LeakTests, DargApp.Settle and TwoMachines.Git
    [AvaloniaFact]
    public async Task The_apps_stalls_and_perf_logs_are_in_the_sandbox()
    {
        using var app = DargApp.Make();
        await app.Start();
        var run = Path.GetFullPath(Sandbox.RunFolder) + Path.DirectorySeparatorChar;
        Assert.NotNull(StallWatch.Shared.LogFile);
        Assert.NotNull(PerfLog.Shared.LogFile);
        Assert.StartsWith(run, Path.GetFullPath(StallWatch.Shared.LogFile!), StringComparison.OrdinalIgnoreCase);
        Assert.StartsWith(run, Path.GetFullPath(PerfLog.Shared.LogFile!), StringComparison.OrdinalIgnoreCase);
        // and a test changing DARG_HOME (each DargApp does) never moves them out of it
        Assert.Equal(Path.Combine(Sandbox.RunFolder, "_app", "stalls.log"), StallWatch.Shared.LogFile);
    }

    // ...and an app whose logs point anywhere else (the real instance's, as a half set up sandbox left them) refuses to start
    [AvaloniaFact]
    public void A_log_outside_the_sandbox_refuses_the_test()
    {
        var home = Path.Combine(Sandbox.RunFolder, "_app");
        var stalls = StallWatch.Shared.LogFile;
        var perf = PerfLog.Shared.LogFile;
        var real = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData), "Darg", "home");
        try
        {
            StallWatch.Shared.LogFile = Path.Combine(real, "stalls.log");
            Assert.Contains("stalls.log, outside", Assert.Throws<InvalidOperationException>(() => Sandbox.Check(home)).Message);
            StallWatch.Shared.LogFile = stalls;
            PerfLog.Shared.LogFile = Path.Combine(real, "perf.log");
            Assert.Contains("perf.log, outside", Assert.Throws<InvalidOperationException>(() => Sandbox.Check(home)).Message);
            PerfLog.Shared.LogFile = null;
            Assert.Contains("(nowhere set)", Assert.Throws<InvalidOperationException>(() => Sandbox.Check(home)).Message);
            // a folder that only starts with the run folder's name is outside it too
            PerfLog.Shared.LogFile = Sandbox.RunFolder.TrimEnd(Path.DirectorySeparatorChar) + "x" + Path.DirectorySeparatorChar + "perf.log";
            Assert.Throws<InvalidOperationException>(() => Sandbox.Check(home));
        }
        finally { StallWatch.Shared.LogFile = stalls; PerfLog.Shared.LogFile = perf; }
        Sandbox.Check(home);
    }

    [AvaloniaFact]
    public void Every_inherited_darg_variable_is_cleared()
    {
        var home = Environment.GetEnvironmentVariable("DARG_HOME");
        try
        {
            foreach (var name in new[] { "DARG_LIVE_TREE", "DARG_LIVE_HOST", "DARG_SECTION", "DARG_INSTANCE", "DARG_SOMETHING_NEW", "WORKBENCH_HOME" })
                Environment.SetEnvironmentVariable(name, "x");
            Sandbox.ClearInherited();
            foreach (var name in new[] { "DARG_LIVE_TREE", "DARG_LIVE_HOST", "DARG_SECTION", "DARG_INSTANCE", "DARG_SOMETHING_NEW", "WORKBENCH_HOME" })
                Assert.Null(Environment.GetEnvironmentVariable(name));
        }
        finally { Environment.SetEnvironmentVariable("DARG_HOME", home); }
    }
}
