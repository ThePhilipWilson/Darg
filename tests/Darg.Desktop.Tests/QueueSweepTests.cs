using System.Text.Json.Nodes;
using Avalonia.Headless.XUnit;
using Darg.Core;
using Darg.Desktop.ViewModels;

namespace Darg.Desktop.Tests;

/// <summary>WOR-0253: queues safe to leave running. A queued card's lane shows its agent's state as it changes, a paused
/// queue's Resume carries on past the card it paused on (a flow's card too) and a card cut off by a restart doesn't pause it,
/// and a new queue takes each card to done through the Full sweep flow (work, agent QA, rework until QA passes).</summary>
public class QueueSweepTests
{
    static CardQueue Queue(DargApp app, string name) => app.Project.Queues!.Find(name)!;
    static QueueViewModel Lane(DargApp app, string name) => app.Project.Queues!.Queues.Single(r => r.Name == name);
    static QueueCardViewModel? LaneCard(DargApp app, string name, string id) => Lane(app, name).Cards.FirstOrDefault(c => c.Id == id);

    [AvaloniaFact]
    public async Task A_lane_card_shows_its_agents_state_as_it_changes_and_a_plain_tile_draws_its_agent()
    {
        using var app = DargApp.Make();
        using var turns = app.HoldTurns();
        var android = BoardStore.CreateBoard(app.Boards, "Android", ["To Do", "In Progress", "Done"], "A");
        var asker = app.Card("FAKE_ASK which board", "To Do");
        var other = BoardStore.Create(android, "an android card", "");
        await app.Start();
        await app.Api("show", new { project = "proj", section = "Board" });
        app.Board.Tabs.Single(t => t.Name == "Main").PickCommand.Execute(null);
        // never run: nothing but the agents changing tells the lane (no timer, no board read)
        await app.Api("queue-new", new { project = "proj", name = "Held", cards = new[] { asker.Id, other.Id }, flow = "none" });
        await app.Until(() => LaneCard(app, "Held", asker.Id) is not null, "the lane's cards");

        await app.Api("work-on", new { project = "proj", card = asker.Id });
        var agent = app.Agents.Agents.Single(a => a.CardId == asker.Id);
        await app.Until(() => agent.State == AgentState.NeedsYou, "the card's agent to ask");
        await app.Until(() => LaneCard(app, "Held", asker.Id)?.State == "waits on you", "the lane to say it waits on you");
        Assert.Same(agent, LaneCard(app, "Held", asker.Id)!.Tile?.Agent); // the board's own tile, with its agent line

        await app.Api("answer", new { id = agent.Id, answers = new Dictionary<string, string> { ["Which board?"] = "Main" } });
        await app.Until(() => agent.State == AgentState.Working, "the agent to carry on once answered");
        await app.Until(() => LaneCard(app, "Held", asker.Id)?.State == "working", "the lane to say working again", 10);

        // its board not showing, the lane draws a plain tile: it carries the agent's line too
        await app.Api("work-on", new { project = "proj", card = other.Id });
        await app.Until(() => app.Agents.ForCard(other.Id) is not null, "the android card's agent");
        app.Board.Tabs.Single(t => t.Name == "Main").PickCommand.Execute(null); // work-on showed its board: back to Main
        await app.Until(() => LaneCard(app, "Held", other.Id) is { NoTile: true, HasAgent: true, State: "working" },
            "the plain tile of a card whose board isn't showing to draw its agent", 10);
        Assert.Same(app.Agents.ForCard(other.Id), LaneCard(app, "Held", other.Id)!.Agent);
        app.Shot("lane-live");
        turns.Release();
        Assert.Equal("", app.Crashes());
    }

    /// <summary>A running queue's card cut off by Darg closing (an update, a crash) is carrying on: its agent resumes once the
    /// boards are read (WOR-0221). Read as stopped, it paused the queue, and Resume then moved on past it while it worked.</summary>
    [AvaloniaFact]
    public async Task A_card_cut_off_by_a_restart_carries_on_without_pausing_its_queue()
    {
        using var app = DargApp.Make();
        using var turns = app.HoldTurns();
        var first = app.Card("the first piece", "Backlog");
        var second = app.Card("the second piece", "Backlog");
        await app.Start();
        await app.Api("show", new { project = "proj", section = "Board" });
        await app.Api("queue-new", new { project = "proj", name = "Night", flow = "none" });
        await app.Api("queue-run", new { project = "proj", queue = "Night" });
        await app.Until(() => app.Agents.ForCard(first.Id) is { State: AgentState.Working, SessionId: not null } a && a.Items.OfType<ToolItem>().Any(),
            "the first card's agent mid-turn");

        await app.Reopen();

        await app.Until(() => app.Agents.ForCard(first.Id) is { State: AgentState.Working }, "the cut-off agent to carry on");
        await DargApp.Settle(1500);
        var q = Queue(app, "Night");
        Assert.False(q.Paused, $"the queue paused on a card that was carrying on: {q.Why}");
        Assert.Null(app.Agents.ForCard(second.Id));
        Assert.Contains($"{first.Id} is being worked on", Lane(app, "Night").Doing);
        turns.Release();
        Assert.Equal("", app.Crashes());
    }

    /// <summary>A new queue runs Full sweep: each card is worked, checked by a QA agent and sent back until it passes, then
    /// moved to done by Darg, and the next starts. A card whose QA never passes pauses the queue saying so; Resume moves on
    /// past it and the queue doesn't come back to it.</summary>
    [AvaloniaFact]
    public async Task Full_sweep_takes_each_card_to_done_and_Resume_carries_on_past_one_that_never_passes()
    {
        using var app = DargApp.Make();
        var failing = app.Card("FAKE_VERDICT FAIL never quite right", "Backlog");
        var passing = app.Card("FAKE_VERDICT PASS a fix that works", "Backlog");
        await app.Start();
        await app.Api("show", new { project = "proj", section = "Board" });
        var made = JsonNode.Parse(await app.Api("queue-new", new { project = "proj", name = "Sweep" }))!;
        Assert.Equal(FlowStore.FullSweepName, (string?)made["flow"]);
        await app.Api("queue-run", new { project = "proj", queue = "Sweep" });

        // the first: engineer, QA, sent back three times, still FAIL: the queue pauses on it and says why
        await app.Until(() => app.Agents.ForCard(failing.Id)?.Flow is not null, "the flow to start on the first card");
        // the agent is listed before fake claude has logged what it was sent: wait for it
        await app.Until(() => app.Prompts().Any(p => p.Contains("Darg moves it to done when the QA passes it")), "the engineer told Darg moves the card");
        await app.Until(() => Queue(app, "Sweep").Paused, "the queue to pause on the card QA never passes", 120);
        var q = Queue(app, "Sweep");
        Assert.Equal(failing.Id, q.PausedOn);
        Assert.Contains("FAIL", q.Why);
        var lane = Lane(app, "Sweep");
        Assert.StartsWith($"Paused: {failing.Id}'s agent stopped", lane.Doing);
        Assert.EndsWith($"Resume moves on past {failing.Id}.", lane.Doing);
        Assert.Equal("In Progress", app.Read(failing.Id).Status); // left for the person
        Assert.Null(app.Agents.ForCard(passing.Id));
        app.Shot("paused");

        // the lane's Resume: the next card runs, passes, and Darg moves it to done with a Done line
        lane.ToggleCommand.Execute(null);
        await app.Until(() => app.Agents.ForCard(passing.Id)?.Flow is not null, "Resume to start the next card through the flow");
        var done = app.Board.Columns.Last().Name;
        await app.Until(() => app.Read(passing.Id).Status == done, "the passing card to go to done", 60);
        Assert.Contains($"- **Done:** {DateTime.Now:yyyy-MM-dd}", File.ReadAllText(Path.Combine(app.BoardFolder, "items", app.Read(passing.Id).File)));
        await app.Until(() => lane.Doing.StartsWith("Finished", StringComparison.Ordinal), "the queue to finish", 30);
        Assert.False(q.Paused); // never paused again on the card it moved on past
        Assert.Equal("In Progress", app.Read(failing.Id).Status);
        app.Shot("finished");
        Assert.Equal("", app.Crashes());
    }
}
