using Darg.Core.Agents;

namespace Darg.Core.Tests;

public class StartStagesTests
{
    [Fact]
    public void A_start_with_no_wait_reads_none_and_a_wait_names_its_reason_and_time()
    {
        var time = new Microsoft.Extensions.Time.Testing.FakeTimeProvider(new DateTimeOffset(2026, 12, 28, 9, 0, 0, TimeSpan.Zero));
        var s = new StartStages(time);
        time.Advance(TimeSpan.FromMilliseconds(500));
        s.Mark(StartStages.Prepared);
        s.Mark(StartStages.Launched);
        Assert.Null(s.WaitReason);
        Assert.Contains("no wait", s.Text());
        Assert.DoesNotContain(s.All, x => x.Name == StartStages.Waiting);

        var w = new StartStages(time);
        w.Wait("most at once is 1", 2);
        time.Advance(TimeSpan.FromSeconds(3));
        w.Wait("most at once is 1", 1);
        w.Release();
        w.Mark(StartStages.Launched);
        Assert.Equal(3, w.Waited.TotalSeconds);
        Assert.Equal("most at once is 1", w.WaitReason);
        Assert.Equal(["accepted", "waiting on the cap", "released", "launched"], w.All.Select(x => x.Name));
        Assert.Contains("(place 1 in line)", w.All[1].Note);
        Assert.Contains("waited 3.00 s: most at once is 1", w.Text());
        Assert.Equal(3000, (long)w.ToJson()["waitedMs"]!);
    }

}
