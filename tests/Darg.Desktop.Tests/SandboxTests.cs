using Avalonia.Headless.XUnit;
using Darg.Core;

namespace Darg.Desktop.Tests;

/// <summary>The app under test is cut off from whatever started the run and from the person's own files (WOR-0127).</summary>
public class SandboxTests
{
    // Run from the live copy (as Darg's own agents are), the app under test thought it was the live copy:
    // ⟳ live in its header, pointing at the real worktree and host process.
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
        Assert.StartsWith(Path.GetFullPath(Sandbox.Root), Path.GetFullPath(UserHome.Folder), StringComparison.OrdinalIgnoreCase);
        Assert.Null(WorkTimer.FromConfig()); // what the header's UsageViewModel reads: null hides "today"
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
