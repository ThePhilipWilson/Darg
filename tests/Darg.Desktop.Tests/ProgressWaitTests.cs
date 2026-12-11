using Avalonia.Headless.XUnit;

namespace Darg.Desktop.Tests;

/// <summary>WOR-0440: the integration tests' waits are for a time with nothing happening, not for a time. On a machine paging at
/// 90% committed a 1 s fake claude turn took 48 s, every step slow and none stuck, and a 30 s wait failed 25 tests that each
/// passed alone straight after. A wait given a progress reading starts over each time it changes, up to
/// <see cref="DargApp.ProgressCap"/> times its length; one whose reading stands still fails after its own length.</summary>
public sealed class ProgressWaitTests
{
    [AvaloniaFact]
    public async Task A_wait_whose_app_keeps_getting_on_outlasts_its_length()
    {
        var clock = System.Diagnostics.Stopwatch.StartNew();
        long steps = 0;
        // true after 3 s, ten times the 1 s the wait is for, with a step every 100 ms meanwhile
        await DargApp.Wait(() => { steps = clock.ElapsedMilliseconds / 100; return clock.Elapsed.TotalSeconds > 3; }, "slow but moving", seconds: 1, progress: () => steps);
        Assert.True(clock.Elapsed.TotalSeconds > 3);
    }

    [AvaloniaFact]
    public async Task A_wait_whose_app_stands_still_fails_after_its_own_length()
    {
        var clock = System.Diagnostics.Stopwatch.StartNew();
        var e = await Assert.ThrowsAsync<TimeoutException>(() => DargApp.Wait(() => false, "stuck", seconds: 1, progress: () => 7));
        Assert.True(clock.Elapsed.TotalSeconds < 5, $"took {clock.Elapsed}");
        Assert.Contains("no progress", e.Message);
    }

    [AvaloniaFact]
    public async Task A_wait_that_keeps_moving_still_ends_at_the_cap()
    {
        var clock = System.Diagnostics.Stopwatch.StartNew();
        long steps = 0;
        await Assert.ThrowsAsync<TimeoutException>(() => DargApp.Wait(() => false, "moving for ever", seconds: 1, progress: () => ++steps));
        Assert.InRange(clock.Elapsed.TotalSeconds, DargApp.ProgressCap - 1, DargApp.ProgressCap + 8);
    }

    [AvaloniaFact]
    public async Task A_wait_without_a_progress_reading_is_for_its_time()
    {
        var clock = System.Diagnostics.Stopwatch.StartNew();
        var e = await Assert.ThrowsAsync<TimeoutException>(() => DargApp.Wait(() => false, "plain", seconds: 1));
        Assert.True(clock.Elapsed.TotalSeconds < 5);
        Assert.StartsWith("Waited 1 s for: plain", e.Message);
    }
}
