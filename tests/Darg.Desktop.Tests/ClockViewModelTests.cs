using Avalonia.Headless.XUnit;
using Darg.Desktop.ViewModels;
using Microsoft.Extensions.Time.Testing;
using Xunit;

namespace Darg.Desktop.Tests;

/// <summary>WOR-0491: the view models that told the time and ran timers take a clock and fake timers, so a minute passes by
/// advancing them.</summary>
public class ClockViewModelTests
{
    [AvaloniaFact]
    public void WorktreeTending_first_sweep_waits_for_its_timer_then_runs_every()
    {
        var clock = new FakeTimeProvider(new DateTimeOffset(2026, 12, 14, 9, 5, 0, TimeSpan.Zero));
        var timers = new FakeUiTimers();
        var tending = new WorktreeTending(() => [], () => new HashSet<string>(), clock, timers);
        tending.Start();
        var timer = Assert.Single(timers.Made);
        Assert.True(timer.IsEnabled);
        Assert.Equal(WorktreeTending.FirstSweep, timer.Interval);
        timers.Fire();
        Assert.Equal(WorktreeTending.Every, timer.Interval); // after the first sweep it settles to the regular interval
        tending.Stop();
        Assert.False(timer.IsEnabled);
    }

    [AvaloniaFact]
    public void SyncLine_makes_a_20_second_timer_that_runs_only_while_synced()
    {
        var timers = new FakeUiTimers();
        using var line = new SyncLineViewModel(new FakeTimeProvider(), timers);
        var timer = Assert.Single(timers.Made);
        Assert.Equal(TimeSpan.FromSeconds(20), timer.Interval);
        Assert.False(timer.IsEnabled); // no project: nothing to tick
    }

    [AvaloniaFact]
    public void SyncLine_reads_its_clock_from_the_provider()
    {
        var clock = new FakeTimeProvider(new DateTimeOffset(2026, 12, 14, 9, 5, 0, TimeSpan.Zero));
        using var line = new SyncLineViewModel(clock, new FakeUiTimers());
        Assert.Equal(clock.GetLocalNow(), line.Now());
        clock.Advance(TimeSpan.FromMinutes(2));
        Assert.Equal(clock.GetLocalNow(), line.Now());
    }
}
