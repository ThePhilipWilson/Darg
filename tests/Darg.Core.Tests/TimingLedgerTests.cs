using Xunit;

namespace Darg.Core.Tests;

public class TimingLedgerTests
{
    [Fact]
    public void Areas_list_count_median_and_worst_slowest_total_first()
    {
        var l = new TimingLedger();
        foreach (var ms in new[] { 10.0, 20, 30 }) l.Record("git status", ms);
        l.Record("sync round", 900);
        l.Record("board read", 5);

        var s = l.Summary();
        Assert.Equal(["sync round", "git status", "board read"], s.Select(t => t.Area));
        var git = s.Single(t => t.Area == "git status");
        Assert.Equal(3, git.Count);
        Assert.Equal(20, git.MedianMs);
        Assert.Equal(30, git.WorstMs);
        Assert.StartsWith("Slowest by time taken in total: sync round", l.Report());
        Assert.Equal("sync round", l.ToJson(1)["slowest"]![0]!.GetValue<string>());
    }

    [Fact]
    public void Median_uses_the_recent_durations_but_count_and_worst_cover_all()
    {
        var l = new TimingLedger();
        l.Record("a", 10_000);
        for (var i = 0; i < TimingLedger.Keep; i++) l.Record("a", 1);
        var a = l.Summary().Single();
        Assert.Equal(TimingLedger.Keep + 1, a.Count);
        Assert.Equal(1, a.MedianMs);
        Assert.Equal(10_000, a.WorstMs);
    }

    [Fact]
    public void Time_scope_records_the_elapsed_time_on_the_clock()
    {
        var clock = new Microsoft.Extensions.Time.Testing.FakeTimeProvider();
        var l = new TimingLedger(clock);
        using (l.Time("x")) clock.Advance(TimeSpan.FromMilliseconds(250));
        Assert.Equal(250, l.Summary().Single().WorstMs, 1);
    }

    [Fact]
    public void Nothing_timed_says_so() => Assert.Equal("Nothing timed yet.", new TimingLedger().Report());
}
