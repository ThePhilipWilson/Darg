using Avalonia.Headless.XUnit;
using Darg.Core;

namespace Darg.Desktop.Tests;

public class SandboxTests
{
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

    [AvaloniaFact]
    public async Task The_header_reads_no_real_timings()
    {
        using var app = DargApp.Make();
        await app.Start();
        Assert.StartsWith(Path.GetFullPath(Sandbox.Root), Path.GetFullPath(Sandbox.UserFolder), StringComparison.OrdinalIgnoreCase);
        Assert.Null(WorkTimer.FromConfig(home: app.Env.UserProfileFolder, files: app.Main.Files));
        await DargApp.Settle(500);
        Assert.Equal("", app.Main.Usage.Today);
    }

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
        Assert.Equal(Path.Combine(Sandbox.RunFolder, "_app", "stalls.log"), StallWatch.Shared.LogFile);
    }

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
