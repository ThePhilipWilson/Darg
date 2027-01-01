using System.Text.Json.Nodes;
using Avalonia.Controls;
using Avalonia.VisualTree;
using Avalonia.Headless.XUnit;
using Darg.Core;
using Darg.Desktop.ViewModels;

namespace Darg.Desktop.Tests;

public class QueueSweepTests
{
    static CardQueue Queue(DargApp app, string name) => app.Project.Queues!.Find(name)!;
    static QueueViewModel Lane(DargApp app, string name) => app.Project.Queues!.Queues.Single(r => r.Name == name);
    static QueueCardViewModel? LaneCard(DargApp app, string name, string id) => Lane(app, name).Cards.FirstOrDefault(c => c.Id == id);

    [AvaloniaFact]
    public async Task A_lane_card_shows_its_agents_state_as_it_changes_and_a_plain_tile_draws_its_agent()
    {
        using var app = DargApp.Make();
        var android = BoardStore.CreateBoard(DiskFileStore.Instance, app.Boards, "Android", ["To Do", "In Progress", "Done"], "A");
        var asker = app.Card("FAKE_ASK which board", "To Do");
        var other = BoardStore.Create(DiskFileStore.Instance, android, "an android card", "");
        await app.Start();
        var claude = new MemoryClaude(app);
        using var turns = claude.Hold();
        await app.Api("show", new { project = "proj", section = "Board" });
        app.Board.Tabs.Single(t => t.Name == "Main").PickCommand.Execute(null);
        await app.Api("queue-new", new { project = "proj", name = "Held", cards = new[] { asker.Id, other.Id }, flow = "none" });
        await app.Until(() => LaneCard(app, "Held", asker.Id) is not null, "the lane's cards");

        await app.Api("work-on", new { project = "proj", card = asker.Id });
        var agent = app.Agents.Agents.Single(a => a.CardId == asker.Id);
        await app.Until(() => agent.State == AgentState.NeedsYou, "the card's agent to ask");
        await app.Until(() => LaneCard(app, "Held", asker.Id)?.State == "waits on you", "the lane to say it waits on you");
        Assert.Same(agent, LaneCard(app, "Held", asker.Id)!.Tile?.Agent);

        await app.Api("answer", new { id = agent.Id, answers = new Dictionary<string, string> { ["Which board?"] = "Main" } });
        await app.Until(() => agent.State == AgentState.Working, "the agent to carry on once answered");
        await app.Until(() => LaneCard(app, "Held", asker.Id)?.State == "working", "the lane to say working again", 10);

        await app.Api("work-on", new { project = "proj", card = other.Id });
        await app.Until(() => app.Agents.ForCard(other.Id) is not null, "the android card's agent");
        app.Board.Tabs.Single(t => t.Name == "Main").PickCommand.Execute(null);
        await app.Until(() => LaneCard(app, "Held", other.Id) is { NoTile: true, HasAgent: true, State: "working" },
            "the plain tile of a card whose board isn't showing to draw its agent", 10);
        Assert.Same(app.Agents.ForCard(other.Id), LaneCard(app, "Held", other.Id)!.Agent);
        app.Shot("lane-live");
        turns.Release();
        Assert.Equal("", app.Crashes());
    }

    [AvaloniaFact]
    public async Task A_card_cut_off_by_a_restart_carries_on_without_pausing_its_queue()
    {
        using var app = DargApp.Make();
        var first = app.Card("the first piece", "Backlog");
        var second = app.Card("the second piece", "Backlog");
        await app.Start();
        var claude = new MemoryClaude(app);
        using var turns = claude.Hold();
        await app.Api("show", new { project = "proj", section = "Board" });
        await app.Api("queue-new", new { project = "proj", name = "Night", flow = "none" });
        await app.Api("queue-batch", new { project = "proj", queue = "Night", batch = 1 });
        await app.Api("queue-run", new { project = "proj", queue = "Night" });
        await app.Until(() => app.Agents.ForCard(first.Id) is { State: AgentState.Working, SessionId: not null } a && a.Items.OfType<ToolItem>().Any(),
            "the first card's agent mid-turn");

        await app.Reopen();

        await app.Until(() => app.Agents.ForCard(first.Id) is { State: AgentState.Working }, "the cut-off agent to carry on");
        await DargApp.Settle(1500);
        var q = Queue(app, "Night");
        Assert.Null(q.PausedOn);
        Assert.True(q.CutShort, $"the queue paused on a card that was carrying on: {q.Why}");
        Assert.Null(app.Agents.ForCard(second.Id));
        Assert.Contains($"{first.Id} carries on by itself", Lane(app, "Night").Doing);
        Assert.Equal(QueueRun.HeldText(q), Lane(app, "Night").Doing);
        turns.Release();
        Assert.Equal("", app.Crashes());
    }

    [AvaloniaFact]
    public async Task Full_sweep_takes_each_card_to_done_and_Resume_carries_on_past_one_that_never_passes()
    {
        using var app = DargApp.Make();
        var failing = app.Card("FAKE_VERDICT FAIL never quite right", "Backlog");
        var passing = app.Card("FAKE_VERDICT PASS a fix that works", "Backlog");
        await app.Start();
        var claude = new MemoryClaude(app);
        await app.Api("show", new { project = "proj", section = "Board" });
        var made = JsonNode.Parse(await app.Api("queue-new", new { project = "proj", name = "Sweep" }))!;
        Assert.Equal(FlowStore.FullSweepName, (string?)made["flow"]);
        Assert.Equal(CardQueue.DefaultBatch, (int?)made["batch"]);
        await app.Api("queue-batch", new { project = "proj", queue = "Sweep", batch = 1 });
        await app.Api("queue-run", new { project = "proj", queue = "Sweep" });

        await app.Until(() => claude.Prompts().Any(p => p.Contains("Darg moves it to done when the QA passes it")), "the engineer told Darg moves the card");
        await app.Until(() => Queue(app, "Sweep").Paused, "the queue to pause on the card QA never passes", 120);
        var q = Queue(app, "Sweep");
        Assert.Equal(failing.Id, q.PausedOn);
        Assert.Contains("FAIL", q.Why);
        var lane = Lane(app, "Sweep");
        Assert.StartsWith($"Paused: {failing.Id}'s agent stopped", lane.Doing);
        Assert.EndsWith($"Resume moves on past {failing.Id}.", lane.Doing);
        Assert.Equal("In Progress", app.Read(failing.Id).Status);
        Assert.Null(app.Agents.ForCard(passing.Id));
        app.Shot("paused");

        lane.ToggleCommand.Execute(null);
        await app.Until(() => claude.Prompts().Any(p => p.Contains("a fix that works")), "Resume to start the next card through the flow");
        var done = app.Board.Columns.Last().Name;
        await app.Until(() => app.Read(passing.Id).Status == done, "the passing card to go to done", 60);
        await app.Until(() => File.ReadAllText(Path.Combine(app.BoardFolder, "items", app.Read(passing.Id).File)).Contains($"- **Done:** {DateTime.Now:yyyy-MM-dd}"),
            "the passing card's Done date", 10);
        await app.Until(() => lane.Doing.StartsWith("Finished", StringComparison.Ordinal), "the queue to finish", 30);
        Assert.False(q.Paused);
        Assert.Equal("In Progress", app.Read(failing.Id).Status);
        app.Shot("finished");
        Assert.Equal("", app.Crashes());
    }

    [AvaloniaFact]
    public async Task Full_sweep_with_an_INCONCLUSIVE_verdict_puts_the_card_in_attention_with_a_decision_and_the_queue_does_not_pause()
    {
        using var app = DargApp.Make();
        var stuck = app.Card("FAKE_VERDICT INCONCLUSIVE needs a device", "Backlog");
        var next = app.Card("FAKE_VERDICT PASS the one after", "Backlog");
        await app.Start();
        var claude = new MemoryClaude(app);
        await app.Api("show", new { project = "proj", section = "Board" });
        await app.Api("queue-new", new { project = "proj", name = "Sweep" });
        await app.Api("queue-batch", new { project = "proj", queue = "Sweep", batch = 1 });
        await app.Api("queue-run", new { project = "proj", queue = "Sweep" });

        var attention = AttentionColumn.Find(app.Board.Columns)!;
        await app.Until(() => app.Read(stuck.Id).Status == attention, "the inconclusive card to land in For Human Attention", 120);
        var text = DiskFileStore.Instance.ReadAllText(Path.Combine(app.BoardFolder, "items", app.Read(stuck.Id).File));
        var decision = CardDecision.Read(text);
        Assert.True(decision is { Valid: true }, "the card holds a valid decision");
        Assert.Contains(decision!.Options, o => o.Action == DecisionAction.Done);
        Assert.Contains(decision.Options, o => o.Action == DecisionAction.Back);
        var flow = app.Agents.Agents.First(x => x.CardId == stuck.Id && x.Flow is not null).Flow!;
        Assert.Contains("INCONCLUSIVE", flow.Status);
        Assert.False(flow.Running);
        Assert.DoesNotContain(claude.Prompts(), p => p.Contains("Sent back by the QA"));

        await app.Until(() => claude.Prompts().Any(p => p.Contains("the one after")), "the queue to go on to the next card", 60);
        var q = Queue(app, "Sweep");
        Assert.False(q.Paused, $"the queue paused: {q.Why}");
        Assert.Null(q.PausedOn);
        Assert.Equal(attention, app.Read(stuck.Id).Status);
        Assert.Equal("", app.Crashes());
    }

    [AvaloniaFact]
    public async Task A_board_read_in_flight_as_Full_sweep_passes_still_lands_the_card_in_done_and_the_queue_carries_on()
    {
        using var app = DargApp.Make();
        var raced = app.Card("FAKE_VERDICT PASS raced", "Backlog");
        var after = app.Card("FAKE_VERDICT PASS after", "Backlog");
        await app.Start();
        var claude = new MemoryClaude(app);
        using var turns = claude.Hold();
        await app.Api("show", new { project = "proj", section = "Board" });
        await app.Api("queue-new", new { project = "proj", name = "R" });
        await app.Api("queue-batch", new { project = "proj", queue = "R", batch = 1 });
        await app.Api("queue-run", new { project = "proj", queue = "R" });
        await app.Until(() => app.Agents.ForCard(raced.Id) is { State: AgentState.Working, Flow: not null }, "the engineer at work");
        using var qaTurn = claude.Hold();
        turns.Release();
        await app.Until(() => app.Agents.Agents.Any(x => x.CardId == raced.Id && x.Name.Contains("QA") && x.State == AgentState.Working), "the QA at work (held)", 60);

        var file = Directory.GetFiles(Path.Combine(app.BoardFolder, "items"), raced.Id + "*").Single();
        FlowRun Run() => app.Agents.Agents.First(x => x.CardId == raced.Id && x.Flow is not null).Flow!;
        using (new FileStream(file, FileMode.Open, FileAccess.Read, FileShare.Read))
        using (new FileStream(Path.Combine(app.BoardFolder, "board.json"), FileMode.Open, FileAccess.Read, FileShare.Read))
        {
            qaTurn.Release();
            await app.Until(() => Run().Ended, "the flow to pass", 60);
            Assert.True(Run().Finishing, "the run is still moving its card to done");
            await DargApp.Settle(1500);
            Assert.False(Queue(app, "R").Paused, $"paused while the move waited: {Queue(app, "R").Why}");
            Assert.Contains("moving the card to done", Lane(app, "R").Doing);
            Assert.Null(app.Agents.ForCard(after.Id));
        }

        var done = app.Board.Columns.Last();
        await app.Until(() => app.Read(raced.Id).Status == done.Name, "the card to land in done once the files are let go", 30);
        await app.Until(() => BoardStore.Load(DiskFileStore.Instance, app.BoardFolder).Lists[done.Id].Any(c => c.Id == raced.Id), "board.json to list the card in done", 10);
        await app.Until(() => File.ReadAllText(file).Contains($"- **Done:** {DateTime.Now:yyyy-MM-dd}"), "the card's Done date", 10);
        await app.Until(() => claude.Prompts().Any(p => p.Contains("FAKE_VERDICT PASS after")), "the next card to start", 30);
        Assert.DoesNotContain(app.Project.Queues!.Queues, r => r.Queue.Name == "R" && r.Queue.Paused);
        Assert.Equal("", app.Crashes());
    }

    [AvaloniaFact]
    public async Task Making_another_queue_or_losing_a_flow_file_never_changes_what_a_queue_works_with()
    {
        using var app = DargApp.Make();
        app.Card("a card", "Backlog");
        var flows = FlowStore.Folder(app.Home);
        Directory.CreateDirectory(flows);
        var mine = Path.Combine(flows, "mine.md");
        File.WriteAllLines(mine, ["# Mine", "A flow.", "Max rounds: 1", "", "## Engineer", "Do it."]);
        await app.Start();
        await app.Api("show", new { project = "proj", section = "Board" });
        await app.Api("queue-new", new { project = "proj", name = "Sweep" });
        await app.Api("queue-new", new { project = "proj", name = "Named", flow = "Mine" });
        await app.Api("queue-new", new { project = "proj", name = "Plain", flow = "none" });
        await DargApp.Settle(500);

        string Flows() => string.Join(", ", new[] { "Sweep", "Named", "Plain" }.Select(n => $"{n}={Queue(app, n).Flow ?? "none"}"));
        void Kept(string when)
        {
            Assert.True(Queue(app, "Sweep").Flow == FlowStore.FullSweepName && Queue(app, "Named").Flow == "Mine" && Queue(app, "Plain").Flow is null,
                $"{when}: {Flows()}");
            var boxes = app.Window.GetVisualDescendants().OfType<ComboBox>().Where(c => c.Classes.Contains("queuewith")).ToList();
            Assert.Equal(3, boxes.Count);
            foreach (var box in boxes) Assert.Equal(((QueueViewModel)box.Tag!).With, box.SelectedItem as string);
            Assert.Equal("Flow " + FlowStore.FullSweepName, Lane(app, "Sweep").With);
        }
        Kept("made");

        File.Delete(mine);
        Lane(app, "Plain").RefreshWith();
        await DargApp.Settle(300);
        Kept("flow file deleted");
        Assert.Contains("Flow Mine", app.Project.Queues!.WithChoices);

        await app.Reopen();
        await app.Api("show", new { project = "proj", section = "Board" });
        await DargApp.Settle(1000);
        Kept("reopened");
        app.Shot("kept");
        Assert.Equal("", app.Crashes());
    }

    [AvaloniaFact]
    public async Task A_stage_waiting_on_its_background_task_holds_the_flow_until_the_task_ends()
    {
        using var app = DargApp.Make();
        var card = app.Card("FAKE_VERDICT PASS checked in the background", "Backlog");
        var job = Path.Combine(app.Folder, "suite-running");
        File.WriteAllText(job, "");
        var flows = FlowStore.Folder(app.Home);
        Directory.CreateDirectory(flows);
        File.WriteAllLines(Path.Combine(flows, "background-sweep.md"), ["# Background sweep", "A sweep whose QA runs its tests in the background.",
            "Max rounds: 1", "On pass: done", "", "## Engineer", "Do it.", "", "## QA", "Sends back to: Engineer", "Check it, running the suite with FAKE_BACKGROUND " + job]);
        await app.Start();
        await app.Api("show", new { project = "proj", section = "Board" });
        await app.Api("queue-new", new { project = "proj", name = "Bg", flow = "Background sweep" });
        await app.Api("queue-run", new { project = "proj", queue = "Bg" });

        AgentViewModel? Qa() => app.Agents.Agents.FirstOrDefault(x => x.CardId == card.Id && x.Name.Contains("QA"));
        await app.Until(() => Qa() is { State: AgentState.Idle, InBackground: true }, "the QA's turn to end with its suite running in the background", 60);
        var run = Qa()!.Flow!;
        await DargApp.Settle(1500);
        Assert.False(run.Ended, $"the flow ended on the QA's first turn: {run.Status}");
        Assert.False(Queue(app, "Bg").Paused, $"paused while the QA's suite ran: {Queue(app, "Bg").Why}");
        Assert.Contains(Qa()!.Items.OfType<NoteItem>(), n => n.Text.StartsWith("The flow waits for the QA's background task", StringComparison.Ordinal));
        Assert.Equal("In Progress", app.Read(card.Id).Status);

        File.Delete(job);
        var done = app.Board.Columns.Last().Name;
        await app.Until(() => app.Read(card.Id).Status == done, "the card to go to done once the QA passes", 60);
        Assert.True(run.Ended);
        Assert.Contains("PASS", run.Status);
        await app.Until(() => app.Project.Queues!.Queues.All(r => r.Queue.Name != "Bg"), "the finished queue to delete itself", 30);
        Assert.Equal("", app.Crashes());
    }
}
