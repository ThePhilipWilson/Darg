using System.Text.Json.Nodes;
using Avalonia.Headless.XUnit;
using Avalonia.Threading;
using Darg.Core;
using Darg.Desktop.ViewModels;

namespace Darg.Desktop.Tests;

/// <summary>WOR-0245: a project's most agents at work at once. Past it a new agent waits to start (shown in the list and on its
/// card), and the waiting ones start by themselves, first asked first, as agents at work stop; a restart keeps them waiting.</summary>
public class AgentCapTests
{
    static CardViewModel Tile(DargApp app, string id) =>
        app.Board.Rows.SelectMany(r => r.Lists).SelectMany(l => l.Cards).First(c => c.Id == id);

    

    [AvaloniaFact]
    public async Task Past_the_cap_new_agents_wait_and_start_in_order_as_others_stop()
    {
        using var app = DargApp.Make();
        var a = app.Card("first card", "To Do");
        var b = app.Card("second card", "To Do");
        var c = app.Card("third card", "To Do", "Thin.");
        await app.Start();
        await app.Api("max-agents", new { project = "proj", max = 1 });
        var claude = new MemoryClaude(app);
        var first = claude.Hold();

        await app.Api("work-on", new { project = "proj", card = a.Id });
        await app.Api("work-on", new { project = "proj", card = b.Id });
        await app.Api("improve-card", new { project = "proj", card = c.Id }); // every way in is held, not only Work on

        AgentViewModel On(string id) => app.Agents.Agents.First(x => x.CardId == id);
        await app.Until(() => On(a.Id).State == AgentState.Working, "the first agent to be at work");
        Assert.True(On(b.Id).IsPending);
        Assert.True(On(c.Id).IsPending);
        Assert.Equal("waiting to start · 1st in line", On(b.Id).StateText);
        Assert.Equal("waiting to start · 2nd in line", On(c.Id).StateText);
        Assert.Contains("most at once is 1", On(b.Id).Activity);
        Assert.Equal(1, claude.Starts); // nothing of the waiting ones' runs yet
        // its card shows it waiting, and Work on isn't offered again
        app.Board.ReloadAll();
        await app.Until(() => Tile(app, b.Id).Agent?.IsPending == true, "the second card's tile to show its waiting agent");
        Assert.Equal(CardState.Waiting, Tile(app, b.Id).State);
        Assert.False(Tile(app, b.Id).CanStart);
        var again = await Assert.ThrowsAsync<InvalidOperationException>(() => app.Api("work-on", new { project = "proj", card = b.Id }));
        Assert.Contains("already has an agent", again.Message);
        Assert.Contains("1 at work, 2 waiting", await app.Api("max-agents", new { project = "proj" }));
        await app.Api("show", new { project = "proj", section = "Board" });
        app.Shot("board-waiting");
        await app.Api("show", new { project = "proj", agent = On(b.Id).Id });
        app.Shot("agents-waiting");

        // the first stops: the one asked for next starts, the last still waits
        var second = claude.Hold();
        first.Release();
        await app.Until(() => app.Agents.Agents.FirstOrDefault(x => x.CardId == b.Id)?.State == AgentState.Working, "the second agent to start once the first stopped");
        Assert.True(On(c.Id).IsPending);
        Assert.Equal("waiting to start · 1st in line", On(c.Id).StateText);
        await app.Until(() => claude.Prompts().Any(p => p.Contains(b.Id)), "the second agent to be sent its card");
        Assert.Equal(2, claude.Starts);
        Assert.DoesNotContain(claude.Prompts(), p => p.Contains(c.Id));

        second.Release();
        await app.Until(() => claude.Prompts().Any(p => p.Contains(c.Id)), "the third agent to start once the second stopped");
        Assert.Equal(3, claude.Starts);
        second.Dispose();
        first.Dispose();
        Assert.Equal("", app.Crashes());
    }

    /// <summary>WOR-0457: Work All on ten cards under a cap of 3 starts three and leaves seven waiting, as single starts do.</summary>
    [AvaloniaFact]
    public async Task Work_all_stops_at_the_cap_and_leaves_the_rest_waiting()
    {
        using var app = DargApp.Make();
        var cards = Enumerable.Range(1, 10).Select(i => app.Card($"card number {i}", "To Do")).ToList();
        await app.Start();
        await app.Api("max-agents", new { project = "proj", max = 3 });
        var claude = new MemoryClaude(app);
        using var hold = claude.Hold();

        await app.Api("show", new { project = "proj", section = "Board" });
        await app.Api("work-all", new { project = "proj" });
        await app.BatchesLanded();

        await app.Until(() => app.Agents.Agents.Count(a => a.Working) == 3, "three agents to be at work");
        await DargApp.Settle(500);
        Assert.Equal(10, app.Agents.Agents.Count(a => a.CardId is not null));
        Assert.Equal(3, app.Agents.Agents.Count(a => a.Working));
        Assert.Equal(7, app.Agents.Pending.Count);
        Assert.True(claude.Starts <= 3, $"{claude.Starts} claude processes started under a cap of 3");
        Assert.Equal("", app.Crashes());
    }

    [AvaloniaFact]
    public async Task Taking_the_cap_off_starts_every_waiting_agent()
    {
        using var app = DargApp.Make();
        var a = app.Card("first card", "To Do");
        var b = app.Card("second card", "To Do");
        await app.Start();
        await app.Api("max-agents", new { project = "proj", max = 1 });
        var claude = new MemoryClaude(app);
        using var hold = claude.Hold();
        await app.Api("work-on", new { project = "proj", card = a.Id });
        await app.Api("work-on", new { project = "proj", card = b.Id });
        Assert.Single(app.Agents.Pending);

        await app.Api("max-agents", new { project = "proj", max = 0 });

        Assert.Empty(app.Agents.Pending);
        await app.Until(() => claude.Starts == 2, "the waiting agent to start once the cap was taken off");
        var saved = JsonNode.Parse(File.ReadAllText(Path.Combine(app.Home, "instance.json")))!["projects"]![0]!;
        Assert.Null(saved["maxAgents"]);
    }

    [AvaloniaFact]
    public async Task Start_now_starts_a_waiting_agent_past_the_cap()
    {
        using var app = DargApp.Make();
        await app.Start();
        await app.Api("max-agents", new { project = "proj", max = 1 });
        var claude = new MemoryClaude(app);
        using var hold = claude.Hold();
        app.Agents.Start("one chat", purpose: AgentPurposes.Chat);
        var waiting = app.Agents.Start("another chat", purpose: AgentPurposes.Chat); // chats are held too
        Assert.True(waiting.IsPending);
        waiting.Say("hello?", "hello?"); // not sent: it has no session yet
        Assert.True(waiting.IsPending);

        waiting.StartNowCommand.Execute(null);

        await app.Until(() => claude.Prompts().Contains("another chat"), "Start now to start it");
        Assert.Empty(app.Agents.Pending);
        await app.Until(() => claude.Starts == 2, "both chats' processes to be logged"); // either may log first
        Assert.DoesNotContain("hello?", claude.Prompts());
    }

    [AvaloniaFact]
    public async Task Changing_the_cap_in_Setup_keeps_the_agents_running()
    {
        using var app = DargApp.Make();
        var a = app.Card("first card", "To Do");
        await app.Start();
        var claude = new MemoryClaude(app);
        using var hold = claude.Hold();
        await app.Api("work-on", new { project = "proj", card = a.Id });
        var agents = app.Agents;
        var agent = Assert.Single(agents.Agents);
        await app.Until(() => agent.State == AgentState.Working, "the agent to be at work");

        app.Main.OpenSetupCommand.Execute(null);
        var setup = app.Main.Setup!;
        Assert.Equal("", setup.Selected!.MaxAgentsText);
        setup.Selected.MaxAgentsText = "2";
        setup.SaveCommand.Execute(null);

        Assert.Same(agents, app.Agents); // the project wasn't made again, which would have ended its agents
        Assert.Equal(AgentState.Working, agent.State);
        Assert.Equal(2, app.Project.Config.MaxAgents);
        var saved = JsonNode.Parse(File.ReadAllText(Path.Combine(app.Home, "instance.json")))!["projects"]![0]!;
        Assert.Equal(2, (int)saved["maxAgents"]!);
    }

    [AvaloniaFact]
    public async Task A_waiting_agent_still_waits_after_a_restart_and_starts_in_its_turn()
    {
        using var app = DargApp.Make();
        var a = app.Card("first card", "To Do");
        var b = app.Card("second card", "To Do");
        await app.Start();
        await app.Api("max-agents", new { project = "proj", max = 1 });
        var hold = app.HoldTurns();
        await app.Api("work-on", new { project = "proj", card = a.Id });
        await app.Api("work-on", new { project = "proj", card = b.Id });
        await app.Until(() => app.Agents.Agents.First(x => x.CardId == a.Id).State == AgentState.Working, "the first agent to be at work");

        await app.Reopen(); // the first, cut off mid-turn, carries on (WOR-0221); the second waits again

        await app.Until(() => app.Agents.Agents.FirstOrDefault(x => x.CardId == a.Id)?.State == AgentState.Working, "the first agent to carry on");
        var waiting = app.Agents.Agents.First(x => x.CardId == b.Id);
        Assert.True(waiting.IsPending);
        await app.Until(() => waiting.PendingPlace == 1, "it to be told its place");
        Assert.DoesNotContain(app.Prompts(), p => p.Contains(b.Id));

        hold.Release();
        await app.Until(() => app.Prompts().Any(p => p.Contains(b.Id) && p.Contains("Card file:")), "the second agent to start with its card's prompt");
        hold.Dispose();
        Assert.Equal("", app.Crashes());
    }
}

/// <summary>WOR-0278: under 5 GB free a new agent waits as if the cap were reached, the footer warns under 20 GB, and both
/// clear when space returns.</summary>
public class DiskHoldTests
{
    [AvaloniaFact]
    public async Task A_new_agent_waits_while_the_drive_is_nearly_full_and_starts_once_space_returns()
    {
        var was = (DiskSpace.Reader, DiskSpace.Every);
        long free = 10 * DiskSpace.Gb;
        DiskSpace.Reader = _ => free;
        DiskSpace.Every = TimeSpan.FromMilliseconds(200);
        try
        {
            using var app = DargApp.Make();
            var card = app.Card("disk card", "To Do");
            await app.Start();
            await app.Until(() => app.Main.FooterLine.Contains("nearly full"), "the footer to warn at 10 GB");
            Assert.Empty(app.Agents.Pending);

            free = 2 * DiskSpace.Gb;
            // a start answers from the last reading, taken on the pool every DiskSpace.Every (WOR-0318: never waited on by the UI)
            await app.Until(() => app.Main.FooterLine.Contains("new agents wait"), "the footer to say new agents wait at 2 GB");
            await app.Api("work-on", new { project = "proj", card = card.Id });
            var agent = app.Agents.Agents.First(a => a.CardId == card.Id);
            Assert.True(agent.IsPending);
            Assert.Contains("only 2 GB free", agent.Activity);
            Assert.Contains("new agents wait", app.Main.FooterLine);
            Assert.Empty(app.ClaudeCalls().Where(c => (string?)c["kind"] == "start"));

            free = 50 * DiskSpace.Gb;
            await app.Until(() => agent.State is AgentState.Starting or AgentState.Working or AgentState.Idle, "the held agent to start once space returned");
            await app.Until(() => app.Main.FooterLine == app.Main.Selected!.StatusLine, "the footer to go back to the project's status line");
            Assert.Equal("", app.Agents.DiskLine);
        }
        finally { (DiskSpace.Reader, DiskSpace.Every) = was; }
    }

    /// <summary>WOR-0339: the folders whose drives are read (ProjectData.Root, WorkingFolder: each asks the disk whether a folder
    /// exists) were worked out on the UI thread, and the first reading waited there, holding it 416 s on a drive at 100%. With a
    /// folder read that doesn't come back, an agent still starts at once, nothing reads a folder on the UI thread, and the reading
    /// is taken in once it lands.</summary>
    [AvaloniaFact]
    public async Task A_slow_folder_read_never_holds_starting_an_agent()
    {
        var was = (DiskSpace.Reader, DiskSpace.Every, AgentsViewModel.DiskPaths);
        using var gate = new ManualResetEventSlim(false);
        var onUi = 0;
        var asked = 0;
        DiskSpace.Reader = _ => 2 * DiskSpace.Gb;
        DiskSpace.Every = TimeSpan.FromHours(1); // only the open and the start look
        AgentsViewModel.DiskPaths = p =>
        {
            Interlocked.Increment(ref asked);
            if (Dispatcher.UIThread.CheckAccess()) Interlocked.Increment(ref onUi);
            gate.Wait(TimeSpan.FromSeconds(60)); // a drive that doesn't answer
            return [p.WorkingFolder()];
        };
        try
        {
            using var app = DargApp.Make();
            var card = app.Card("slow folder card", "To Do");
            await app.Start();
            await app.Until(() => asked > 0, "the open to ask for the folders");
            await app.Api("work-on", new { project = "proj", card = card.Id });
            var agent = app.Agents.Agents.First(a => a.CardId == card.Id);
            Assert.False(agent.IsPending); // no reading yet: nothing waits on it
            Assert.False(gate.IsSet);
            Assert.Equal(0, onUi);
            // one read at a time, never waited on: the UI's 150 ms wait gave up and asked again on every Fill until one landed
            Assert.Equal(1, asked);

            gate.Set(); // the drive answers: 2 GB, so the next one waits
            await app.Until(() => app.Agents.DiskLine.Contains("new agents wait"), "the late reading to be taken in");
            var card2 = app.Card("slow folder card 2", "To Do");
            await app.Api("work-on", new { project = "proj", card = card2.Id });
            Assert.True(app.Agents.Agents.First(a => a.CardId == card2.Id).IsPending);
            Assert.Equal(0, onUi);
        }
        finally { gate.Set(); (DiskSpace.Reader, DiskSpace.Every, AgentsViewModel.DiskPaths) = was; }
    }
}


/// <summary>WOR-0294: over the commit threshold a new agent waits ("waiting for memory") and starts once the charge drops or the
/// threshold is raised; 0 turns it off; a message to an agent already started is never held.</summary>
public class MemoryHoldTests
{
    [AvaloniaFact]
    public async Task A_new_agent_waits_for_memory_and_starts_once_the_threshold_is_raised()
    {
        var was = (MemoryCharge.Reader, MemoryCharge.HoldAbovePercent, DiskSpace.Every);
        double charge = 70;
        MemoryCharge.Reader = () => charge;
        MemoryCharge.HoldAbovePercent = 60; // below the machine's current commit
        DiskSpace.Every = TimeSpan.FromMilliseconds(200);
        try
        {
            using var app = DargApp.Make();
            var card = app.Card("memory card", "To Do");
            await app.Start();
            await app.Api("work-on", new { project = "proj", card = card.Id });
            var agent = app.Agents.Agents.First(a => a.CardId == card.Id);
            Assert.True(agent.IsPending);
            Assert.Contains("Waiting for memory", agent.Activity);
            Assert.Contains("70%", agent.Activity);
            Assert.Empty(app.ClaudeCalls().Where(c => (string?)c["kind"] == "start"));

            // the charge drops under the threshold: the line fills by itself
            charge = 50;
            await app.Until(() => agent.State is AgentState.Starting or AgentState.Working or AgentState.Idle, "the held agent to start once the charge dropped");

            // a second one, held again, starts when the threshold is raised in Settings
            charge = 90;
            var card2 = app.Card("memory card 2", "To Do");
            await app.Api("work-on", new { project = "proj", card = card2.Id });
            var second = app.Agents.Agents.First(a => a.CardId == card2.Id);
            Assert.True(second.IsPending);
            Assert.Null(app.Main.SetMemoryHold(95));
            await app.Until(() => !second.IsPending, "the held agent to start once the threshold was raised");

            // 0 is off: nothing is held, whatever the charge
            Assert.Null(app.Main.SetMemoryHold(0));
            var card3 = app.Card("memory card 3", "To Do");
            await app.Api("work-on", new { project = "proj", card = card3.Id });
            Assert.False(app.Agents.Agents.First(a => a.CardId == card3.Id).IsPending);
        }
        finally { (MemoryCharge.Reader, MemoryCharge.HoldAbovePercent, DiskSpace.Every) = was; }
    }
}
