using System.Diagnostics;
using Avalonia.Headless.XUnit;
using Darg.Core;
using Darg.Desktop.ViewModels;

namespace Darg.Desktop.Tests;

/// <summary>WOR-0209: an agent idle past the limit gives its claude process back, stays listed and resumes on its next message.</summary>
public class IdleCloseTests
{
    static bool Alive(int pid)
    {
        try { return !Process.GetProcessById(pid).HasExited; }
        catch (ArgumentException) { return false; }
    }

    static int StartPid(DargApp app, int n) => (int)app.ClaudeCalls().Where(c => (string?)c["kind"] == "start").ElementAt(n)["pid"]!;

    [AvaloniaFact]
    public async Task An_idle_agent_ends_its_process_stays_listed_and_resumes_on_a_message()
    {
        var before = IdleClose.Limit;
        try
        {
            using var app = DargApp.Make();
            await app.Start();
            IdleClose.Limit = TimeSpan.FromMilliseconds(800); // after Start, which reads the instance's setting
            var a = app.Agents.Start("say hello", app.Repo, name: "idle one");
            await app.Until(() => a.State == AgentState.Idle, "the turn to end");
            var sid = a.SessionId;
            var pid = StartPid(app, 0);
            Assert.NotNull(sid);

            await app.Until(() => a.State == AgentState.Saved, "the idle limit to close it");
            await app.Until(() => !Alive(pid), "its claude process to end");
            Assert.Contains(a, app.Agents.Agents);
            Assert.Equal("resting · send to carry on", a.StateText);
            Assert.Contains(a.Items.OfType<NoteItem>(), n => n.Text.StartsWith("Session closed by Darg (idle)"));
            Assert.Contains(a.Items.OfType<TextItem>(), _ => true); // the transcript is still there

            IdleClose.Limit = TimeSpan.Zero; // so it doesn't close again under the check
            a.Compose = "and again";
            a.SendCommand.Execute(null);
            await app.Until(() => a.State == AgentState.Idle && app.ClaudeCalls().Count(c => (string?)c["kind"] == "start") == 2, "the resumed turn to end");

            var resume = app.ClaudeCalls().Where(c => (string?)c["kind"] == "start").ElementAt(1)["args"]!.AsArray().Select(x => (string)x!).ToList();
            Assert.Equal(sid, resume[resume.IndexOf("--resume") + 1]);
            Assert.Equal(sid, a.SessionId);
            Assert.False(a.Resting);
            Assert.Contains("and again", app.Prompts().Last());
        }
        finally { IdleClose.Limit = before; }
    }

    /// <summary>WOR-0255: an agent whose turn ended with a background task running (a Monitor on a detached job) was closed as
    /// idle, which ended the task and with it the turn Claude Code starts when one ends, so the agent never woke. It keeps
    /// its process while the task runs, wakes when it ends, and is closed as idle only after that.</summary>
    [AvaloniaFact]
    public async Task An_agent_waiting_on_a_background_task_is_not_closed_as_idle_and_wakes_when_it_ends()
    {
        var before = IdleClose.Limit;
        try
        {
            using var app = DargApp.Make();
            await app.Start();
            IdleClose.Limit = TimeSpan.FromMilliseconds(600);
            var job = Path.Combine(app.Folder, "job-running");
            File.WriteAllText(job, "");
            var a = app.Agents.Start("start the job FAKE_BACKGROUND " + job, app.Repo, name: "waits on a job");
            await app.Until(() => a.State == AgentState.Idle && a.Background.Count == 1, "the turn to end with the task running");
            var pid = StartPid(app, 0);
            Assert.Equal("waiting on Watch the job", a.StateText);
            Assert.False(a.IsDone);
            Assert.True(a.IsLiveOnCard);

            await Task.Delay(2500); // four times the idle limit
            await DargApp.Settle();
            Assert.Equal(AgentState.Idle, a.State);
            Assert.True(a.Open);
            Assert.True(Alive(pid));
            Assert.False(a.Resting);
            app.Agents.CloseIdleCommand.Execute(null); // nor does Close idle close it: it isn't idle
            Assert.True(a.Open);

            // the job ends: Claude Code starts a turn by itself, in the same process
            var turns = a.Items.OfType<NoteItem>().Count(n => n.Text.StartsWith("Turn done"));
            // the timer arms as the task list empties, before the turn it starts arrives: 600 ms lost that race on a busy
            // machine (WOR-0291's run), closing the session the turn needed
            IdleClose.Limit = TimeSpan.FromSeconds(4);
            File.Delete(job);
            await app.Until(() => a.Items.OfType<NoteItem>().Count(n => n.Text.StartsWith("Turn done")) > turns, "the turn the task's end starts");
            Assert.Empty(a.Background);
            Assert.Equal(1, app.ClaudeCalls().Count(c => (string?)c["kind"] == "start"));

            // and now it's idle: closed as before
            await app.Until(() => a.State == AgentState.Saved && a.Resting, "the idle limit to close it once the task is over");
            await app.Until(() => !Alive(pid), "its claude process to end");
        }
        finally { IdleClose.Limit = before; }
    }

    /// <summary>WOR-0255: a card's work agent waiting on a background task still holds its card: it isn't forgotten as a
    /// finished task (WOR-0183), which would end its process and the task with it.</summary>
    [AvaloniaFact]
    public async Task A_card_agent_waiting_on_a_background_task_stays_on_its_card()
    {
        using var app = DargApp.Make();
        var job = Path.Combine(app.Folder, "card-job");
        File.WriteAllText(job, "");
        var card = app.Card("Render it FAKE_BACKGROUND " + job, "To Do");
        await app.Start();
        await app.Api("work-on", new { project = "proj", card = card.Id });
        var a = app.Agents.Agents.Single(x => x.CardId == card.Id);
        await app.Until(() => a.State == AgentState.Idle && a.Background.Count == 1, "the turn to end with the task running");
        await Task.Delay(1000);
        await DargApp.Settle();
        Assert.Contains(a, app.Agents.Agents);
        Assert.True(a.Open);
        Assert.False(app.Agents.IsFinished(a));

        File.Delete(job);
        // once the task's turn has ended there's nothing left to wait on: the task agent goes, as one does
        await app.Until(() => !app.Agents.Agents.Contains(a), "the agent to go once its task's turn ends");
    }

    [AvaloniaFact]
    public async Task A_message_half_typed_keeps_the_session_open()
    {
        var before = IdleClose.Limit;
        try
        {
            using var app = DargApp.Make();
            await app.Start();
            IdleClose.Limit = TimeSpan.FromMilliseconds(600);
            var a = app.Agents.Start("say hello", app.Repo, name: "typing");
            await app.Until(() => a.State == AgentState.Idle, "the turn to end");
            a.Compose = "still typing";
            await Task.Delay(2000);
            await DargApp.Settle();
            Assert.Equal(AgentState.Idle, a.State);
            Assert.True(a.Open);
        }
        finally { IdleClose.Limit = before; }
    }
}

/// <summary>WOR-0273: Continue all resumes every saved or resting agent, leaving finished ones.</summary>
public class ContinueSavedTests
{
    [AvaloniaFact]
    public async Task Continue_all_resumes_resting_agents_and_they_work_again()
    {
        var before = IdleClose.Limit;
        try
        {
            using var app = DargApp.Make();
            using var turns = app.HoldTurns(held: false); // first turns take one step; held again before Continue all
            await app.Start();
            IdleClose.Limit = TimeSpan.FromMilliseconds(800);
            var a = app.Agents.Start("say hello", app.Repo, name: "rest one");
            var b = app.Agents.Start("say hello", app.Repo, name: "rest two");
            var done = app.Agents.Start("say hello", app.Repo, name: "card done");
            await app.Until(() => a.Resting && b.Resting && done.Resting, "all three to rest");
            IdleClose.Limit = TimeSpan.Zero;
            await app.Until(() => app.Agents.ToContinue == 3, "the button to count three");
            Assert.Equal("▶ Continue all (3)", app.Agents.ContinueSavedText);
            done.CardDone = true; // its card is done: finished, so left alone (and Clear finished's to forget)
            await app.Until(() => app.Agents.ToContinue == 2, "the finished one to leave the count");

            turns.Hold();
            Assert.True(app.Agents.ContinueSavedCommand.CanExecute(null));
            app.Agents.ContinueSavedCommand.Execute(null);
            await app.Until(() => a.State == AgentState.Working && b.State == AgentState.Working, "both to show working again");
            Assert.Contains("working", a.StateText);
            Assert.Equal(2, app.Prompts().Count(p => p.Contains("Carry on")));
            Assert.Equal(AgentState.Saved, done.State);
            Assert.Equal(0, app.Agents.ToContinue);
            Assert.False(app.Agents.ContinueSavedCommand.CanExecute(null));

            turns.Release();
            await app.Until(() => a.State == AgentState.Idle && b.State == AgentState.Idle, "both to finish the resumed turn");
            Assert.False(a.Resting);
            Assert.Equal(2, app.Prompts().Count(p => p.Contains("Carry on")));
        }
        finally { IdleClose.Limit = before; }
    }

    /// <summary>WOR-0457: a resume starts a claude process as a new agent does, so Continue all stops at the project's cap
    /// and leaves the rest waiting, resuming as the ones at work stop.</summary>
    [AvaloniaFact]
    public async Task Continue_all_stops_at_the_cap_and_the_rest_resume_as_agents_stop()
    {
        var before = IdleClose.Limit;
        try
        {
            using var app = DargApp.Make();
            using var turns = app.HoldTurns(held: false);
            await app.Start();
            IdleClose.Limit = TimeSpan.FromMilliseconds(800);
            var agents = Enumerable.Range(1, 5).Select(i => app.Agents.Start("say hello", app.Repo, name: $"rest {i}")).ToList();
            await app.Until(() => agents.All(a => a.Resting), "all five to rest");
            IdleClose.Limit = TimeSpan.Zero;
            await app.Until(() => app.Agents.ToContinue == 5, "the button to count five");
            await app.Api("max-agents", new { project = "proj", max = 2 });

            turns.Hold();
            app.Agents.ContinueSavedCommand.Execute(null);
            await app.Until(() => agents.Count(a => a.State == AgentState.Working) == 2, "two to resume");
            await DargApp.Settle(500);
            Assert.Equal(2, agents.Count(a => a.State == AgentState.Working));
            Assert.Equal(3, agents.Count(a => a.IsPending));
            Assert.Equal(2, app.Prompts().Count(p => p.Contains("Carry on")));

            turns.Release(); // each stops and the next in line resumes, never more than two at once
            await app.Until(() => agents.All(a => a.State == AgentState.Idle), "all five to have carried on");
            Assert.Equal(5, app.Prompts().Count(p => p.Contains("Carry on")));
            Assert.Equal("", app.Crashes());
        }
        finally { IdleClose.Limit = before; }
    }}
