using Avalonia.Headless.XUnit;
using Darg.Core;
using Darg.Desktop.ViewModels;

namespace Darg.Desktop.Tests;

public class QaBesideWorkTests
{
    const string HowToCheck = "\n\n## How to check\n\nOpen the board and look at the logo.\n";

    static CardViewModel Tile(DargApp app, string id) => app.Board.Lists.SelectMany(l => l.Cards).Single(c => c.Id == id);
    static List<string> MenuLabels(DargApp app, string id) => [.. Tile(app, id).MoveTargets.Select(m => m.Label)];

    static async Task<string> Refused(DargApp app, string command, object args)
    {
        var e = await Assert.ThrowsAsync<InvalidOperationException>(() => app.Api(command, args));
        return e.Message;
    }

    [AvaloniaFact]
    public async Task Run_QA_is_not_offered_and_refuses_while_a_work_agent_is_live_on_the_card()
    {
        using var app = DargApp.Make();
        var card = app.Card("being worked", "To Do", "The work." + HowToCheck);
        await app.Start();
        await app.Api("show", new { project = "proj", section = "Board" });

        using var turns = app.HoldTurns();
        await app.Api("work-on", new { project = "proj", card = card.Id });
        var work = app.Agents.Agents.Single(x => x.CardId == card.Id);
        await app.Until(() => work.State == AgentState.Working, "the work agent to be mid-turn");
        Assert.Equal(AgentPurposes.Work, work.Purpose);
        await app.Api("move-card", new { project = "proj", card = card.Id, column = "QA Ready" });
        await app.Until(() => app.Board.Lists.Single(l => l.Id == app.ColumnId("QA Ready")).Cards.Any(c => c.Id == card.Id), "the card to show in QA Ready");

        Assert.True(Tile(app, card.Id).InQa);
        Assert.False(Tile(app, card.Id).ShowRunQa);
        Assert.DoesNotContain(MenuLabels(app, card.Id), l => l.Contains("Run QA"));
        await app.Api("show", new { project = "proj", section = "Board", card = card.Id });
        var editor = app.Board.Editor!;
        Assert.True(editor.InQa);
        Assert.False(editor.CanRunQa);

        Tile(app, card.Id).RunQaCommand.Execute(null);
        await DargApp.Settle(300);
        Assert.DoesNotContain(app.Agents.Agents, x => x.CardId == card.Id && x.Purpose == AgentPurposes.Qa);
        Assert.Contains(work.Id, app.Board.Status);

        var said = await Refused(app, "run-qa", new { project = "proj", card = card.Id });
        Assert.Contains(work.Id, said);
        Assert.Contains("Run QA once it has finished", said);

        var all = await app.Api("qa-all", new { project = "proj" });
        Assert.Contains($"{card.Id} (its agent is working)", all);
        Assert.DoesNotContain("start it anyway", all);
        Assert.DoesNotContain(app.Agents.Agents, x => x.CardId == card.Id && x.Purpose == AgentPurposes.Qa);
        turns.Release();
    }

    [AvaloniaFact]
    public async Task Work_on_is_not_offered_and_refuses_while_a_QA_agent_is_running_on_the_card()
    {
        using var app = DargApp.Make();
        var card = app.Card("to check", "QA Ready", "The check." + HowToCheck);
        var other = app.Card("free to work", "To Do", "Other work." + HowToCheck);
        await app.Start();
        await app.Api("show", new { project = "proj", section = "Board" });

        using var turns = app.HoldTurns();
        var started = await app.Api("run-qa", new { project = "proj", card = card.Id });
        var qa = app.Agents.Agents.Single(x => x.CardId == card.Id);
        Assert.Contains(qa.Id, started);
        Assert.Equal(AgentPurposes.Qa, qa.Purpose);
        await app.Until(() => qa.State == AgentState.Working, "the QA agent to be mid-turn");
        await app.Until(() => Tile(app, card.Id).HasAgent, "the tile to show its QA agent");

        Assert.False(Tile(app, card.Id).CanStart);
        Assert.False(Tile(app, card.Id).ShowRunQa);
        var labels = MenuLabels(app, card.Id);
        Assert.DoesNotContain(labels, l => l.Contains("Work on") || l.Contains("Get it running") || l.Contains("Run QA") || l.StartsWith("Run flow"));
        await app.Api("show", new { project = "proj", section = "Board", card = card.Id });
        Assert.False(app.Board.Editor!.CanWorkOn);
        Assert.False(app.Board.Editor!.CanRunQa);

        await app.Board.StartWork(Tile(app, card.Id), force: true);
        await DargApp.Settle(300);
        Assert.Single(app.Agents.Agents, x => x.CardId == card.Id);
        Assert.Contains("QA agent", app.Board.Status);

        var said = await Refused(app, "work-on", new { project = "proj", card = card.Id });
        Assert.Contains("has a QA agent on it", said);
        Assert.Contains(qa.Id, said);
        app.Agents.ReloadFlows();
        if (app.Agents.Flows.FirstOrDefault() is { } flow)
            Assert.Contains(qa.Id, await Refused(app, "run-flow", new { project = "proj", card = card.Id, flow = flow.Name }));
        Assert.Contains("already has a QA agent", await Refused(app, "run-qa", new { project = "proj", card = card.Id }));

        await app.Api("work-on", new { project = "proj", cards = $"{card.Id} {other.Id}" });
        Assert.Single(app.Agents.Agents, x => x.CardId == card.Id);
        Assert.Single(app.Agents.Agents, x => x.CardId == other.Id);
        turns.Release();
    }

    [AvaloniaFact]
    public async Task A_reworked_card_back_in_QA_gets_no_QA_agent_while_its_rework_agent_waits_on_the_usage_limit()
    {
        using var app = DargApp.Make();
        var card = app.Card("fix the logo aliasing", "QA Ready", "The logo's edges are jagged." + HowToCheck);
        await app.Start();
        await app.Api("send-back", new { project = "proj", card = card.Id, notes = "still jagged FAKE_LIMIT 3600" });
        var rework = app.Agents.ForCard(card.Id)!;
        Assert.Equal(AgentPurposes.Rework, rework.Purpose);
        await app.Until(() => rework.LimitHit && rework.State == AgentState.Idle, "the rework turn to stop on the limit");
        Assert.True(rework.IsLiveOnCard);

        BoardStore.Move(DiskFileStore.Instance, app.BoardFolder, card.Id, app.ColumnId("QA Ready"));
        await app.Until(() => app.Read(card.Id).Status == "QA Ready", "the card to be in QA");
        await DargApp.Settle(1500);
        Assert.DoesNotContain(app.Agents.Agents, a => a.CardId == card.Id && a.Purpose == AgentPurposes.Qa);
        Assert.Contains(rework, app.Agents.Agents);
    }
}
