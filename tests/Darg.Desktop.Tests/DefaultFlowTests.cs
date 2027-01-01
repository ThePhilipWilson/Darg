using Avalonia.Headless.XUnit;
using Darg.Core;
using Darg.Desktop.ViewModels;

namespace Darg.Desktop.Tests;

public class DefaultFlowTests
{
    [AvaloniaFact]
    public async Task Work_on_a_backlog_card_runs_Full_sweep_with_no_flow_chosen()
    {
        using var app = DargApp.Make();
        var card = app.Card("FAKE_VERDICT PASS a sound change", "Backlog");
        await app.Start();
        var claude = new MemoryClaude(app);
        using var turns = claude.Hold();
        app.Project.Config.DefaultFlow = null;
        await app.Api("work-on", new { project = "proj", card = card.Id });
        await app.Until(() => app.Agents.ForCard(card.Id)?.Flow is not null, "Work on to run a flow");
        Assert.Equal(FlowStore.FullSweepName, app.Agents.ForCard(card.Id)!.Flow!.Name);
        Assert.Equal("", app.Crashes());
    }

    [AvaloniaFact]
    public async Task A_PASS_without_Evidence_is_asked_for_again_and_counts_once_it_has_it()
    {
        using var app = DargApp.Make();
        var card = app.Card("FAKE_VERDICT PASS FAKE_NOEVIDENCE a sound change", "Backlog");
        await app.Start();
        var claude = new MemoryClaude(app);
        await StartHeldThenRelease(app, claude, card.Id);
        var done = app.Board.Columns.Last().Name;
        await app.Until(() => app.Read(card.Id).Status == done, "the card to reach done once the Evidence came", 90);
        Assert.Single(claude.Prompts(), p => p.Contains(FlowStore.EvidenceAsk));
        Assert.Equal("", app.Crashes());
    }

    [AvaloniaFact]
    public async Task A_PASS_that_still_has_no_Evidence_when_asked_does_not_finish_the_flow()
    {
        using var app = DargApp.Make();
        var card = app.Card("FAKE_VERDICT PASS FAKE_NOEVIDENCE_ALWAYS a bare change", "Backlog");
        await app.Start();
        var claude = new MemoryClaude(app);
        await StartHeldThenRelease(app, claude, card.Id);
        await app.Until(() => app.Agents.Agents.Any(x => x.CardId == card.Id && x.Flow is { Ended: true }), "the flow to end", 90);
        var run = app.Agents.Agents.First(x => x.CardId == card.Id && x.Flow is not null).Flow!;
        Assert.Contains("no Evidence", run.Status);
        Assert.Single(claude.Prompts(), p => p.Contains(FlowStore.EvidenceAsk));
        Assert.NotEqual(app.Board.Columns.Last().Name, app.Read(card.Id).Status);
        Assert.Equal("", app.Crashes());
    }

    static async Task StartHeldThenRelease(DargApp app, MemoryClaude claude, string cardId)
    {
        using var engineer = claude.Hold();
        app.Project.Config.DefaultFlow = null;
        await app.Api("work-on", new { project = "proj", card = cardId });
        await app.Until(() => app.Agents.ForCard(cardId) is { State: AgentState.Working, Flow: not null }, "the engineer at work");
        using var qa = claude.Hold();
        engineer.Release();
        await app.Until(() => app.Agents.Agents.Any(x => x.CardId == cardId && x.Name.Contains("QA")), "the QA started (held)", 60);
        qa.Release();
    }
    [AvaloniaFact]
    public async Task Setup_can_pick_another_flow_or_none()
    {
        using var app = DargApp.Make();
        var plain = app.Card("a plain change", "Backlog");
        var other = app.Card("another change", "Backlog");
        await app.Start();
        app.Project.Config.DefaultFlow = FlowStore.NoFlow;
        await app.Api("work-on", new { project = "proj", card = plain.Id });
        await app.Until(() => app.Agents.ForCard(plain.Id) is not null, "the plain agent");
        Assert.Null(app.Agents.ForCard(plain.Id)!.Flow);
        var named = FlowStore.ForProject(app.Project.Config.Id, app.Main.Files, app.Home).First(f => !f.Name.Equals(FlowStore.FullSweepName, StringComparison.OrdinalIgnoreCase)).Name;
        app.Project.Config.DefaultFlow = named;
        await app.Api("work-on", new { project = "proj", card = other.Id });
        await app.Until(() => app.Agents.ForCard(other.Id)?.Flow is not null, "the named flow");
        Assert.Equal(named, app.Agents.ForCard(other.Id)!.Flow!.Name);
        Assert.Equal("", app.Crashes());
    }

    [Fact]
    public void The_default_name_is_Full_sweep_unless_set_and_none_means_the_plain_agent()
    {
        Assert.Equal(FlowStore.FullSweepName, FlowStore.DefaultName(null));
        Assert.Equal(FlowStore.FullSweepName, FlowStore.DefaultName("  "));
        Assert.Equal("Mine", FlowStore.DefaultName(" Mine "));
        Assert.Null(FlowStore.DefaultName("None"));
    }

    [AvaloniaFact]
    public async Task A_queue_with_the_plain_agent_ignores_the_default_flow()
    {
        using var app = DargApp.Make();
        var card = app.Card("a plain queued change", "Backlog");
        await app.Start();
        await app.Api("queue-new", new { project = "proj", name = "Plain", cards = new[] { card.Id }, flow = "none" });
        await app.Api("queue-run", new { project = "proj", queue = "Plain" });
        await app.Until(() => app.Agents.ForCard(card.Id) is not null, "the queue's agent");
        Assert.Null(app.Agents.ForCard(card.Id)!.Flow);
    }
}
