using Avalonia.Headless.XUnit;
using Darg.Desktop.Adapters;
using Darg.Desktop.ViewModels;
using Xunit;

namespace Darg.Desktop.Tests;

public abstract class UiTimersContract
{
    protected abstract IUiTimers Make();

    [AvaloniaFact]
    public void A_timer_is_made_stopped_and_keeps_its_interval()
    {
        var t = Make().Create(TimeSpan.FromSeconds(7), () => { });
        Assert.False(t.IsEnabled);
        Assert.Equal(TimeSpan.FromSeconds(7), t.Interval);
    }

    [AvaloniaFact]
    public void Start_and_Stop_switch_it_and_Interval_can_change()
    {
        var t = Make().Create(TimeSpan.FromSeconds(1), () => { });
        t.Start();
        Assert.True(t.IsEnabled);
        t.Interval = TimeSpan.FromSeconds(3);
        Assert.Equal(TimeSpan.FromSeconds(3), t.Interval);
        t.Stop();
        Assert.False(t.IsEnabled);
        t.Stop();
        t.Start();
        t.Start();
        Assert.True(t.IsEnabled);
        t.Stop();
    }
}

public sealed class DispatcherUiTimersContractTests : UiTimersContract
{
    protected override IUiTimers Make() => new DispatcherUiTimers();
}

public sealed class FakeUiTimersContractTests : UiTimersContract
{
    protected override IUiTimers Make() => new FakeUiTimers();

    [AvaloniaFact]
    public void Fire_ticks_only_running_timers()
    {
        var timers = new FakeUiTimers();
        var (a, b) = (0, 0);
        var ta = timers.Create(TimeSpan.FromSeconds(1), () => a++);
        timers.Create(TimeSpan.FromSeconds(1), () => b++);
        ta.Start();
        timers.Fire();
        Assert.Equal((1, 0), (a, b));
    }

    [AvaloniaFact]
    public void Once_runs_the_action_a_single_time_and_a_disposed_one_never_runs()
    {
        var timers = new FakeUiTimers();
        var ran = 0;
        timers.Once(TimeSpan.FromSeconds(1), () => ran++);
        timers.Once(TimeSpan.FromSeconds(1), () => ran += 10).Dispose();
        timers.Fire();
        timers.Fire();
        Assert.Equal(1, ran);
    }
}