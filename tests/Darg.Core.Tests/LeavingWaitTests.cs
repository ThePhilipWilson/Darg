using Darg.Core;

namespace Darg.Core.Tests;

/// <summary>LEA-0004: the leaving check's wait step, over a list of agents the test changes as it goes.</summary>
public sealed class LeavingWaitTests
{
    static LeavingAgent Agent(LeavingAgentState state, string id = "a1") => new(id, "Engineer", state, "LEA-0004", "D:/code/Site");

    [Fact]
    public async Task Nothing_mid_turn_returns_at_once()
    {
        var r = await LeavingWait.Run(() => [Agent(LeavingAgentState.NeedsYou), Agent(LeavingAgentState.CarryOn, "a2")], TimeSpan.FromMinutes(5));
        Assert.True(r.TurnsEnded);
        Assert.False(r.GaveUp);
        Assert.Null(r.Sentence);
        Assert.Equal(2, r.Agents.Count);
        Assert.True(r.Waited < TimeSpan.FromSeconds(1));
    }

    [Fact]
    public async Task A_turn_ending_during_the_wait_ends_it_and_says_what_changed()
    {
        var reads = 0;
        var seen = new List<IReadOnlyList<LeavingAgent>>();
        IReadOnlyList<LeavingAgent> Agents() => ++reads < 3 ? [Agent(LeavingAgentState.Working)] : [];
        var r = await LeavingWait.Run(Agents, TimeSpan.FromSeconds(30), changed: seen.Add);
        Assert.True(r.TurnsEnded);
        Assert.Empty(r.Agents);
        Assert.Single(seen);
        Assert.Empty(seen[0]);
        Assert.True(r.Waited < TimeSpan.FromSeconds(10));
    }

    [Fact]
    public async Task The_wait_gives_up_at_its_limit_and_says_leaving_ends_the_turn()
    {
        var r = await LeavingWait.Run(() => [Agent(LeavingAgentState.Working), Agent(LeavingAgentState.NeedsYou, "a2")], TimeSpan.FromMilliseconds(600));
        Assert.True(r.GaveUp);
        Assert.False(r.TurnsEnded);
        Assert.True(r.Waited >= TimeSpan.FromMilliseconds(600));
        Assert.True(r.Waited < TimeSpan.FromSeconds(5));
        Assert.Equal("a1", Assert.Single(r.StillWorking).Id);
        Assert.Equal($"Waited {LeavingWait.Say(r.Waited)} and Engineer on LEA-0004 in Site is still mid-turn; leaving anyway ends that turn unfinished.", r.Sentence);
    }

    [Fact]
    public async Task Only_a_turn_holds_the_wait()
    {
        foreach (var state in new[] { LeavingAgentState.NeedsYou, LeavingAgentState.CarryOn, LeavingAgentState.Waiting, LeavingAgentState.Background })
            Assert.True((await LeavingWait.Run(() => [Agent(state)], TimeSpan.FromMinutes(5))).TurnsEnded, state.ToString());
    }

    [Fact]
    public async Task Stopping_the_wait_returns_without_throwing()
    {
        using var stop = new CancellationTokenSource(TimeSpan.FromMilliseconds(300));
        var r = await LeavingWait.Run(() => [Agent(LeavingAgentState.Working), Agent(LeavingAgentState.Working, "a2")], TimeSpan.FromMinutes(5), stop.Token);
        Assert.True(r.Stopped);
        Assert.False(r.GaveUp);
        Assert.Null(r.Sentence);
        Assert.Equal(2, r.StillWorking.Count);
        Assert.True(r.Waited < TimeSpan.FromSeconds(5));
    }

    [Fact]
    public void Several_still_working_are_counted()
    {
        var r = new LeavingWaitResult(false, false, [Agent(LeavingAgentState.Working), Agent(LeavingAgentState.Working, "a2")], TimeSpan.FromMinutes(10));
        Assert.Equal("Waited 10 minutes and 2 agents are still mid-turn; leaving anyway ends those turns unfinished.", r.Sentence);
    }

    [Theory]
    [InlineData(0.4, "1 second")]
    [InlineData(45, "45 seconds")]
    [InlineData(60, "1 minute")]
    [InlineData(600, "10 minutes")]
    public void Lengths_are_said_as_a_person_says_them(double seconds, string said) =>
        Assert.Equal(said, LeavingWait.Say(TimeSpan.FromSeconds(seconds)));
}
