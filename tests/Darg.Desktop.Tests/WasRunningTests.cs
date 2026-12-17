using Avalonia.Headless.XUnit;
using Darg.Core;
using Darg.Desktop.ViewModels;

namespace Darg.Desktop.Tests;

/// <summary>WOR-0259: after Darg crashed on 2026-12-01 the Agents list was empty in every project. Card agents cut off by it
/// were resumed (WOR-0221), and Claude Code's first line on that resume, a task notification for a background task left over
/// from before, taken without a turn, ended their turns as they began: as finished tasks they were forgotten, session killed
/// and record deleted (WOR-0183). Now that line ends nothing, and which agents run is kept on disk as they start and stop,
/// so after a crash the Agents view lists what was running, each with Restart, whether or not its own record survived.</summary>
public class WasRunningTests
{
    static async Task Slow(Func<Task> body)
    {
        Environment.SetEnvironmentVariable("FAKE_SECONDS", "60");
        try { await body(); }
        finally { Environment.SetEnvironmentVariable("FAKE_SECONDS", "1"); }
    }

    static int Resumes(DargApp app, string session) =>
        app.ClaudeCalls().Count(c => (string?)c["kind"] == "start" && c["args"]!.AsArray().Select(a => (string?)a).ToList() is var args
            && args.IndexOf("--resume") is var i and >= 0 && i + 1 < args.Count && args[i + 1] == session);

    static async Task<string> MidTurn(DargApp app, AgentViewModel agent)
    {
        await app.Until(() => agent.SessionId is not null && agent.State == AgentState.Working && agent.Items.OfType<ToolItem>().Any(),
            "the agent to be mid-turn, past a tool call");
        return agent.SessionId!;
    }

    /// <summary>Start a chat agent through the API (as Fettle does); its id, from the reply.</summary>
    static async Task<string> StartChat(DargApp app, string prompt, string name) =>
        System.Text.RegularExpressions.Regex.Match(await app.Api("start-agent", new { project = "proj", prompt, name }), @"\(id (\w+)\)").Groups[1].Value;

    [AvaloniaFact]
    public Task A_resumed_card_agent_carries_on_past_the_task_notification_its_resume_reports_first() => Slow(async () =>
    {
        Environment.SetEnvironmentVariable("FAKE_RESUME_NOTICE", "1");
        try
        {
            using var app = DargApp.Make();
            var card = app.Card("fix the logo aliasing", "To Do");
            await app.Start();
            await app.Api("work-on", new { project = "proj", card = card.Id });
            var agent = app.Agents.ForCard(card.Id)!;
            var session = await MidTurn(app, agent);

            await app.Reopen();

            await app.Until(() => Resumes(app, session) == 1, "the cut-off agent's session to be resumed");
            await app.Until(() => app.ClaudeCalls().Any(c => (string?)c["kind"] == "resume-notice"), "the resume's task notification");
            var back = app.Agents.Find(agent.Id);
            Assert.NotNull(back);
            await app.Until(() => back.Items.OfType<ToolItem>().Count() > agent.Items.OfType<ToolItem>().Count(), "the resumed turn's work");
            await DargApp.Settle(1000);
            Assert.Same(back, app.Agents.Find(agent.Id)); // not forgotten as a finished task
            Assert.Equal(AgentState.Working, back.State); // the notification ended no turn
            Assert.DoesNotContain(back.Items, i => i is NoteItem n && n.Text.StartsWith("Turn done", StringComparison.Ordinal));
            Assert.True(File.Exists(AgentStore.PathOf(AgentStore.Folder("proj", app.Home, app.UserHomeFolder), agent.Id)));
            Assert.Equal("", app.Crashes());
        }
        finally { Environment.SetEnvironmentVariable("FAKE_RESUME_NOTICE", null); }
    });

    [AvaloniaFact]
    public Task Agents_running_when_Darg_stopped_are_listed_and_restart_even_with_their_records_gone() => Slow(async () =>
    {
        using var app = DargApp.Make();
        var card = app.Card("fix the logo aliasing", "To Do");
        await app.Start();
        await app.Api("work-on", new { project = "proj", card = card.Id });
        var worker = app.Agents.ForCard(card.Id)!;
        var chat = app.Agents.Find(await StartChat(app, "tidy the readme", "Tidy the readme"))!;
        var (workSession, chatSession) = (await MidTurn(app, worker), await MidTurn(app, chat));
        var running = RunningAgents.For(app.Home);
        running.Flush();
        Assert.Equal(new[] { worker.Id, chat.Id }.Order(), running.Now().Select(e => e.Id).Order());
        var kept = running.Now().Single(e => e.Id == worker.Id);
        Assert.Equal(card.Id, kept.Card);
        Assert.Equal(workSession, kept.Session);
        Assert.Contains(card.Id, kept.Prompt);

        // a crash, and the card agent's record gone with it (as on 2026-12-01); its card moved on too, so nothing resumes it
        var store = AgentStore.Folder("proj", app.Home, app.UserHomeFolder);
        await app.Reopen(() =>
        {
            Directory.Delete(AgentStore.AgentFolder(store, worker.Id), recursive: true);
            BoardStore.Move(DiskFileStore.Instance, app.BoardFolder, card.Id, app.ColumnId("QA Ready"));
        });
        await DargApp.Settle(1500);

        var agents = app.Agents;
        Assert.Null(agents.Find(worker.Id));
        Assert.True(agents.HasWasRunning);
        Assert.Equal(2, agents.WasRunning.Count);
        var lost = agents.WasRunning.Single(r => r.Entry.Id == worker.Id);
        var stopped = agents.WasRunning.Single(r => r.Entry.Id == chat.Id);
        Assert.True(lost.CanRestart);
        Assert.StartsWith("no longer listed", lost.Now);
        Assert.Equal("listed, stopped", stopped.Now);
        Assert.Contains(card.Id, lost.Detail);
        Assert.Equal("2 agents were running when Darg last stopped", agents.WasRunningTitle);
        await app.Api("show", new { project = "proj", section = "Agents" });
        await DargApp.Settle(300);
        app.Shot("was-running");

        // Restart on the lost one lists it again from the record of running agents and resumes its own session
        agents.RestartWasRunningCommand.Execute(lost);
        var again = agents.Find(worker.Id);
        Assert.NotNull(again);
        Assert.Equal(card.Id, again.CardId);
        Assert.Equal(workSession, again.SessionId);
        Assert.Contains(again.Items, i => i is NoteItem n && n.Text == AgentsViewModel.RestoredNote);
        await app.Until(() => Resumes(app, workSession) == 1, "the lost agent's own session to be resumed");
        await app.Until(() => app.Prompts().Contains(AgentViewModel.CutOffMessage), "the carry-on message to be sent");

        // and on the one still listed, it resumes as a message would
        agents.RestartWasRunningCommand.Execute(stopped);
        await app.Until(() => Resumes(app, chatSession) == 1, "the chat's session to be resumed");
        Assert.False(agents.HasWasRunning); // both seen to: the list is gone, on disk too
        RunningAgents.For(app.Home).Flush();
        Assert.Empty(RunningAgents.Read(Path.Combine(app.Home, RunningAgents.WasFileName)));
        Assert.Equal("", app.Crashes());
    });

    /// <summary>QA, 2026-12-01: once a listed card agent Darg resumed by itself had finished (and was forgotten as a finished
    /// task, WOR-0183), its row went back to "no longer listed… ↻ Restart" and Restart all took it in, so a finished card
    /// would be told to carry on. A row whose agent carried on says it finished and offers no Restart, after a reopen too.</summary>
    [AvaloniaFact]
    public async Task A_listed_agent_that_carried_on_and_finished_offers_no_restart()
    {
        using var app = DargApp.Make();
        var card = app.Card("fix the logo aliasing", "To Do");
        await app.Start();
        string workerId, chatA, chatB;
        using (var turns = app.HoldTurns())
        {
            await app.Api("work-on", new { project = "proj", card = card.Id });
            var worker = app.Agents.ForCard(card.Id)!;
            workerId = worker.Id;
            chatA = await StartChat(app, "tidy the readme", "Tidy the readme");
            chatB = await StartChat(app, "list the todos", "List the todos");
            await MidTurn(app, worker);
            await MidTurn(app, app.Agents.Find(chatA)!);
            await MidTurn(app, app.Agents.Find(chatB)!);

            // a crash: the card agent is resumed by Darg itself (its card is still In Progress), the chats wait to be restarted
            await app.Reopen();
            var carrying = app.Agents.WasRunning.Single(r => r.Entry.Id == workerId);
            await app.Until(() => carrying.Now == "carrying on now", "the cut-off card agent to carry on");
            Assert.False(carrying.CanRestart);
            Assert.True(app.Agents.CanRestartAll); // the two chats

            turns.Release(); // the resumed turn ends, and the finished task is forgotten (WOR-0183)
            await app.Until(() => app.Agents.Find(workerId) is null, "the finished card agent to be forgotten");
        }
        var row = app.Agents.WasRunning.Single(r => r.Entry.Id == workerId);
        Assert.False(row.CanRestart);
        Assert.Contains("finished", row.Now);
        Assert.DoesNotContain("no longer listed", row.Now);
        await app.Api("show", new { project = "proj", section = "Agents" });
        await DargApp.Settle(300);
        app.Shot("carried-on-finished");

        // Restart all restarts the two chats and leaves the finished card agent be
        var resumesBefore = app.Prompts().Count(p => p == AgentViewModel.CutOffMessage);
        app.Agents.RestartAllWasRunningCommand.Execute(null);
        Assert.Null(app.Agents.Find(workerId));
        Assert.Equal(workerId, Assert.Single(app.Agents.WasRunning).Entry.Id);
        await app.Until(() => app.Prompts().Count(p => p == AgentViewModel.CutOffMessage) == resumesBefore + 2, "the two chats to be sent carry on");
        await DargApp.Settle(1500);
        Assert.Null(app.Agents.Find(workerId));

        // kept on disk: after another start it still says it finished
        await app.Until(() => app.Agents.Find(chatA) is { RunningHere: false } && app.Agents.Find(chatB) is { RunningHere: false }, "the chats' turns to end");
        await app.Reopen();
        await DargApp.Settle(500);
        var again = Assert.Single(app.Agents.WasRunning);
        Assert.Equal(workerId, again.Entry.Id);
        Assert.False(again.CanRestart);
        Assert.Contains("finished", again.Now);
        Assert.Equal("", app.Crashes());
    }

    [AvaloniaFact]
    public async Task An_agent_whose_turn_ended_is_taken_off_the_record_and_Dismiss_clears_the_list()
    {
        using var app = DargApp.Make();
        await app.Start();
        var done = await StartChat(app, "tidy the readme", "Tidy the readme");
        await app.Until(() => app.Agents.Find(done) is { State: AgentState.Idle, SessionId: not null }, "a short turn to end");
        var running = RunningAgents.For(app.Home);
        running.Flush();
        Assert.Empty(running.Now()); // a turn that ended leaves nothing running

        // one still at work when Darg stops: only that one is listed next time
        string busy;
        Environment.SetEnvironmentVariable("FAKE_SECONDS", "60");
        try
        {
            busy = await StartChat(app, "list the todos", "List the todos");
            await MidTurn(app, app.Agents.Find(busy)!);
            await app.Reopen();
        }
        finally { Environment.SetEnvironmentVariable("FAKE_SECONDS", "1"); }
        await DargApp.Settle(500);
        var row = Assert.Single(app.Agents.WasRunning);
        Assert.Equal(busy, row.Entry.Id);
        Assert.Equal("List the todos", row.Title);
        Assert.Equal("1 agent was running when Darg last stopped", app.Agents.WasRunningTitle);

        app.Agents.DismissWasRunningCommand.Execute(null);
        Assert.False(app.Agents.HasWasRunning);
        Assert.NotNull(app.Agents.Find(busy)); // dismissing leaves the agent as it was
        await app.Reopen();
        await DargApp.Settle(300);
        Assert.Empty(app.Agents.WasRunning); // dismissed stays dismissed
        Assert.Equal("", app.Crashes());
    }

    /// <summary>WOR-0458: Restart all resumes sessions, each a claude process, so under a cap of 2 it starts two and leaves
    /// the rest waiting in the line (as Continue all saved does), showing them as waiting to start.</summary>
    [AvaloniaFact]
    public Task Restart_all_stops_at_the_cap_and_leaves_the_rest_waiting() => Slow(async () =>
    {
        using var app = DargApp.Make();
        await app.Start();
        var chats = new List<AgentViewModel>();
        foreach (var n in new[] { "one", "two", "three", "four" })
        {
            var chat = app.Agents.Find(await StartChat(app, $"tidy part {n}", $"Tidy part {n}"))!;
            await MidTurn(app, chat);
            chats.Add(chat);
        }
        RunningAgents.For(app.Home).Flush();
        await app.Reopen();
        await DargApp.Settle(1500);
        var agents = app.Agents;
        Assert.Equal(4, agents.WasRunning.Count(r => r.CanRestart));
        await app.Api("max-agents", new { project = "proj", max = 2 });
        var before = app.ClaudeCalls().Count(c => (string?)c["kind"] == "start");

        agents.RestartAllWasRunningCommand.Execute(null);

        await app.Until(() => agents.Agents.Count(a => a.State is AgentState.Starting or AgentState.Working) == 2, "two restarted agents to start");
        await DargApp.Settle(500);
        Assert.Equal(2, agents.Pending.Count);
        Assert.All(agents.Pending, a => Assert.StartsWith("waiting to start", a.StateText));
        await app.Until(() => app.ClaudeCalls().Count(c => (string?)c["kind"] == "start") - before >= 2, "the two started agents' processes to be logged");
        await DargApp.Settle(500);
        Assert.Equal(2, app.ClaudeCalls().Count(c => (string?)c["kind"] == "start") - before);
        Assert.Empty(agents.WasRunning); // each restart was asked for, so none is left listed
        Assert.Equal("", app.Crashes());
    });
}