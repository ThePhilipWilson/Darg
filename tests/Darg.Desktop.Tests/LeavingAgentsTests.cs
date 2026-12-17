using Avalonia.Headless.XUnit;
using Darg.Core;
using Darg.Desktop.ViewModels;

namespace Darg.Desktop.Tests;

public class LeavingAgentsTests
{
    static List<LeavingFinding> Check(DargApp app) =>
        LeavingCheck.Check(new LeavingState("proj", [], app.Agents.LeavingAgents(), OtherMachine: "the Mac"));

    [AvaloniaFact]
    public async Task A_card_agent_mid_turn_is_a_finding_the_wait_gives_up_at_its_limit_and_clears_when_the_turn_ends()
    {
        using var app = DargApp.Make();
        var card = app.Card("Tidy the readme", "To Do");
        await app.Start();
        using var turns = app.HoldTurns();
        await app.Api("work-on", new { project = "proj", card = card.Id });
        var a = app.Agents.Agents.Single(x => x.CardId == card.Id);
        await app.Until(() => a.State == AgentState.Working, "the card agent to be mid-turn");

        var f = Assert.Single(Check(app));
        Assert.Equal(LeavingKind.LiveAgent, f.Kind);
        Assert.Equal(a.Cwd, f.Repo);
        Assert.Equal($"{a.Name} on {card.Id} in {Path.GetFileName(a.Cwd.TrimEnd('/', '\\'))} is mid-turn; leaving anyway ends that turn unfinished.", f.Sentence);
        Assert.False(f.FixableByPush);

        var gaveUp = await app.Agents.WaitForTurns(TimeSpan.FromSeconds(1.5));
        Assert.True(gaveUp.GaveUp);
        Assert.Equal(a.Id, Assert.Single(gaveUp.StillWorking).Id);
        Assert.True(gaveUp.Waited >= TimeSpan.FromSeconds(1.5));
        Assert.Contains("is still mid-turn; leaving anyway ends that turn unfinished.", gaveUp.Sentence);
        Assert.Equal(AgentState.Working, a.State);
        Assert.Single(Check(app));

        var changes = new List<IReadOnlyList<LeavingAgent>>();
        var wait = app.Agents.WaitForTurns(TimeSpan.FromSeconds(60), changed: changes.Add);
        await Task.Delay(500);
        Assert.False(wait.IsCompleted);
        turns.Release();
        await app.Until(() => wait.IsCompleted, "the wait to end with the turn");
        var ended = await wait;
        Assert.True(ended.TurnsEnded);
        Assert.Empty(ended.StillWorking);
        Assert.True(ended.Waited < TimeSpan.FromSeconds(30));
        Assert.NotEmpty(changes);
        Assert.Empty(Check(app));
    }

    [AvaloniaFact]
    public async Task Waiting_on_the_person_is_listed_but_does_not_hold_the_wait()
    {
        using var app = DargApp.Make();
        await app.Start();
        var a = app.Agents.Start("ask me FAKE_ASK", app.Repo, name: "asker");
        await app.Until(() => a.State == AgentState.NeedsYou, "the agent to ask");

        var f = Assert.Single(Check(app));
        Assert.Equal($"asker in {Path.GetFileName(app.Repo.TrimEnd('/', '\\'))} is waiting on your answer, which only this machine can take while its session runs.", f.Sentence);
        var r = await app.Agents.WaitForTurns(TimeSpan.FromSeconds(30));
        Assert.True(r.TurnsEnded);
        Assert.True(r.Waited < TimeSpan.FromSeconds(5));
        Assert.Equal(LeavingAgentState.NeedsYou, Assert.Single(r.Agents).State);
    }
}
