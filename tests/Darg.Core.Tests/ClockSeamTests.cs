using Darg.Core;
using Microsoft.Extensions.Time.Testing;
using Xunit;

namespace Darg.Core.Tests;

/// <summary>WOR-0491: waits and deadlines that read a <see cref="TimeProvider"/> move with a fake one, so each is tested without
/// waiting in real time.</summary>
public class ClockSeamTests
{
    [Fact]
    public async Task HeldFile_retries_until_the_clock_passes_its_deadline()
    {
        var clock = new FakeTimeProvider();
        var tries = 0;
        var run = Task.Run(() => Assert.Throws<IOException>(() =>
            HeldFile.Retry<int>(() => { Interlocked.Increment(ref tries); throw new IOException("in use"); }, TimeSpan.FromSeconds(1), TimeSpan.FromMilliseconds(100), clock)));
        while (!run.IsCompleted) { clock.Advance(TimeSpan.FromMilliseconds(100)); await Task.Delay(1); }
        await run;
        Assert.InRange(tries, 2, 20); // retried on the fake clock's time, and gave up at its deadline
    }

    [Fact]
    public async Task HeldFile_returns_once_the_file_is_free()
    {
        var clock = new FakeTimeProvider();
        var tries = 0;
        var run = Task.Run(() => HeldFile.Retry(() => { if (Interlocked.Increment(ref tries) < 3) throw new IOException("in use"); return "ok"; }, TimeSpan.FromHours(1), TimeSpan.FromMilliseconds(100), clock));
        while (!run.IsCompleted) { clock.Advance(TimeSpan.FromMilliseconds(100)); await Task.Delay(1); }
        Assert.Equal("ok", await run);
        Assert.Equal(3, tries);
    }

    [Fact]
    public async Task LeavingWait_gives_up_when_the_clock_passes_the_limit()
    {
        var clock = new FakeTimeProvider();
        var agents = new[] { new LeavingAgent("a", "Engineer", LeavingAgentState.Working) };
        var run = LeavingWait.Run(() => agents, TimeSpan.FromMinutes(10), clock: clock);
        for (var i = 0; i < 100 && !run.IsCompleted; i++) { clock.Advance(TimeSpan.FromMinutes(1)); await Task.Delay(1); }
        var r = await run;
        Assert.False(r.TurnsEnded);
        Assert.False(r.Stopped);
        Assert.True(r.Waited >= TimeSpan.FromMinutes(10)); // ten fake minutes, no real wait
    }

    [Fact]
    public void StreamInbox_holds_streamed_text_until_the_clock_reaches_its_pace()
    {
        var clock = new FakeTimeProvider();
        var delivered = new List<int>();
        var inbox = new StreamInbox(a => a(), batch => delivered.Add(batch.Count), TimeSpan.FromMilliseconds(40), clock);
        inbox.Add(new AssistantDelta("m1", 0, "hel"));
        inbox.Add(new AssistantDelta("m1", 0, "lo"));
        Assert.Empty(delivered);
        clock.Advance(TimeSpan.FromMilliseconds(40));
        SpinWait.SpinUntil(() => delivered.Count > 0, TimeSpan.FromSeconds(5));
        Assert.Equal([1], delivered); // the two pieces merged into one event
    }

    [Fact]
    public void UsageMeter_stamps_a_reading_with_its_clock()
    {
        var clock = new FakeTimeProvider(new DateTimeOffset(2026, 12, 14, 9, 30, 0, TimeSpan.Zero));
        var meter = new UsageMeter(clock);
        meter.Report(new UsageLimited("rejected", null, "five_hour") { Windows = [new UsageWindow("five_hour", 1, null, "rejected")] });
        Assert.Equal(clock.GetLocalNow(), meter.SeenAt);
    }
}
