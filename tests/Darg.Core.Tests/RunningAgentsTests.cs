using Darg.Core;

namespace Darg.Core.Tests;

/// <summary>WOR-0259: which agents are running is kept on disk, so a crash leaves a record of them; and the line a resumed
/// session sends first for a leftover background task ends no turn.</summary>
public class RunningAgentsTests : IDisposable
{
    readonly string _home = Path.Combine(Path.GetTempPath(), "darg-running-" + Guid.NewGuid().ToString("N"));

    public RunningAgentsTests() => Directory.CreateDirectory(_home);
    public void Dispose() { try { Directory.Delete(_home, true); } catch (IOException) { } }

    static RunningEntry Entry(string id, string project = "proj", string? session = "s-" + "1") => new()
    {
        Id = id, Project = project, ProjectName = "Proj", Name = id + " work", Card = "WOR-0001", Purpose = "work", Session = session,
        Cwd = "D:/repo", Prompt = "fix it", Since = DateTimeOffset.Now,
        Record = new AgentRecord { Id = id, Name = id + " work", Cwd = "D:/repo", CardId = "WOR-0001", SessionId = session, Items = [new() { Kind = "user", Text = "fix it" }] },
    };

    [Fact]
    public void What_was_running_when_the_run_ended_is_listed_next_start_and_nothing_else()
    {
        var run = RunningAgents.Start(_home);
        run.Running(Entry("a"));
        run.Running(Entry("b"));
        run.Running(Entry("c", project: "other"));
        run.Stopped("b"); // its turn ended
        run.Flush();
        Assert.Equal(["a", "c"], RunningAgents.Read(run.RunningFile).Select(e => e.Id).Order());

        // a crash: nothing more is written, and the next start reads what the file holds
        var next = RunningAgents.Start(_home);
        Assert.Equal(["a"], next.WasRunning("proj").Select(e => e.Id));
        Assert.Equal(["c"], next.WasRunning("other").Select(e => e.Id));
        Assert.False(File.Exists(next.RunningFile)); // this run's record starts empty
        var kept = next.WasRunning("proj")[0];
        Assert.Equal("s-1", kept.Session);
        Assert.Equal("fix it", kept.Record!.Items.Single().Text);
        Assert.Equal("WOR-0001", kept.Record.CardId);
    }

    [Fact]
    public void Not_seen_to_it_is_still_listed_after_another_restart_until_dismissed()
    {
        RunningAgents.Start(_home).Running(Entry("a"));
        RunningAgents.For(_home).Flush();
        RunningAgents.Start(_home);
        var third = RunningAgents.Start(_home); // restarted again without restarting or dismissing it
        Assert.Single(third.WasRunning("proj"));
        third.Dismiss("proj", "a");
        third.Flush();
        Assert.Empty(RunningAgents.Start(_home).WasRunning("proj"));
    }

    [Fact]
    public void Carrying_on_is_kept_until_a_crash_cuts_it_off_again()
    {
        RunningAgents.Start(_home).Running(Entry("a"));
        RunningAgents.For(_home).Flush();
        var next = RunningAgents.Start(_home);
        var at = new DateTimeOffset(2026, 12, 1, 7, 49, 0, TimeSpan.Zero);
        Assert.True(next.CarriedOn("proj", "a", at));
        Assert.False(next.CarriedOn("proj", "a")); // marked once: when it first carried on stands
        Assert.False(next.CarriedOn("proj", "nobody"));
        next.Flush();
        Assert.Equal(at, Assert.Single(RunningAgents.Start(_home).WasRunning("proj")).CarriedOn); // kept across a start

        // running again when the next crash comes: the newer account stands, and it is one to restart again
        var third = RunningAgents.For(_home);
        third.Running(Entry("a"));
        third.Flush();
        Assert.Null(Assert.Single(RunningAgents.Start(_home).WasRunning("proj")).CarriedOn);
    }

    [Fact]
    public void Closing_freezes_the_record_so_agents_ending_as_the_app_goes_stay_listed()
    {
        var run = RunningAgents.Start(_home);
        run.Running(Entry("a"));
        run.Freeze();
        run.Stopped("a"); // its session ending as Darg closes
        Assert.Single(RunningAgents.Start(_home).WasRunning("proj"));
    }

    [Fact]
    public void An_entry_noted_again_keeps_when_it_was_first_seen_running()
    {
        var run = RunningAgents.Start(_home);
        var first = Entry("a");
        first.Since = new DateTimeOffset(2026, 12, 1, 5, 0, 0, TimeSpan.Zero);
        run.Running(first);
        run.Running(Entry("a", session: "s-2")); // a fresh session: written again, still since 05:00
        run.Flush();
        var e = Assert.Single(RunningAgents.Read(run.RunningFile));
        Assert.Equal("s-2", e.Session);
        Assert.Equal(first.Since, e.Since);
    }

    [Fact]
    public void Ten_agents_flipping_together_write_each_file_once_or_twice()
    {
        // WOR-0326: every Running and Idle flip rewrote both files, five writes per agent per turn (measured on WOR-0314)
        var run = RunningAgents.Start(_home);
        Parallel.For(0, 10, new ParallelOptions { MaxDegreeOfParallelism = 10 }, i =>
        {
            var id = "a" + i;
            for (var flip = 0; flip < 5; flip++)
            {
                run.Running(Entry(id, session: "s-" + flip)); // a changed session: each one a change to keep
                run.Stopped(id);
            }
            run.Running(Entry(id, session: "s-last"));
        });
        // written by itself once the burst is over, as in the app (waited for, not slept: a loaded pool runs it late; WOR-0379:
        // a full suite beside another took over 10 s to give the writer's loop a pool thread)
        Assert.True(SpinWait.SpinUntil(() => run.RunningWrites > 0, TimeSpan.FromSeconds(60)), "never written");
        Thread.Sleep(BurstWriter.DefaultQuiet * 2); // room for any write a burst would wrongly add
        Assert.InRange(run.RunningWrites, 1, 2);
        Assert.Equal(0, run.WasWrites); // nothing in it changed: not written again
        var kept = RunningAgents.Read(run.RunningFile);
        Assert.Equal(10, kept.Count);
        Assert.All(kept, e => Assert.Equal("s-last", e.Session));

        // ending their turns together: one more write takes the file away
        Parallel.For(0, 10, i => run.Stopped("a" + i));
        run.Flush();
        Assert.InRange(run.RunningWrites, 2, 3);
        Assert.False(File.Exists(run.RunningFile));
    }

    [Fact]
    public void Flush_writes_on_the_callers_thread_without_waiting_for_the_pool()
    {
        // WOR-0379: Flush woke the pool loop and gave it 5 s, and a loaded pool ran it later than that, so a full unit run
        // beside another suite read an empty file. Asked with a quiet time no test outlasts, only Flush itself can write.
        int? wroteOn = null;
        var writer = new BurstWriter(() => wroteOn = Environment.CurrentManagedThreadId, TimeSpan.FromHours(1));
        writer.Ask();
        writer.Flush();
        Assert.Equal(Environment.CurrentManagedThreadId, wroteOn);
        Assert.Equal(1, writer.Writes);
        writer.Flush(); // nothing asked since: nothing written
        Assert.Equal(1, writer.Writes);
    }

    [Fact]
    public void A_burst_is_written_by_a_thread_of_its_own_not_a_pool_thread()
    {
        // WOR-0379: on the pool, a loaded machine (a full suite beside another) gave the loop a thread 10 s and more late
        bool? onPool = null;
        using var wrote = new ManualResetEventSlim();
        var writer = new BurstWriter(() => { onPool = Thread.CurrentThread.IsThreadPoolThread; wrote.Set(); }, TimeSpan.FromMilliseconds(20));
        writer.Ask();
        Assert.True(wrote.Wait(TimeSpan.FromSeconds(30)), "never written");
        Assert.False(onPool);
    }

    [Fact]
    public void A_write_another_program_holds_up_is_tried_again()
    {
        // WOR-0379: a failed write was dropped until something else changed
        var run = RunningAgents.Start(_home);
        var held = new FileStream(run.RunningFile + ".tmp", FileMode.Create, FileAccess.ReadWrite, FileShare.None);
        try
        {
            run.Running(Entry("a"));
            run.Flush(); // its own few tries all meet the held file
            Assert.False(File.Exists(run.RunningFile));
        }
        finally { held.Dispose(); }
        Assert.True(SpinWait.SpinUntil(() => RunningAgents.Read(run.RunningFile).Count == 1, TimeSpan.FromSeconds(10)), "never written once let go");
    }

    [Fact]
    public void A_burst_that_ends_as_it_began_writes_nothing()
    {
        var since = new DateTimeOffset(2026, 12, 6, 9, 0, 0, TimeSpan.Zero);
        RunningEntry A() { var e = Entry("a"); e.Since = since; return e; }
        // WOR-0445: the first burst's loop, woken by Flush, ends a moment later on its own thread; on a loaded machine a
        // Stopped made in that moment was written by it alone (3 writes, not 1). So wait for it to end, and give the next
        // burst a quiet time no stall can outlast: only the Flush below writes it.
        var run = RunningAgents.Start(_home, TimeSpan.FromMinutes(5));
        run.Running(A());
        run.Flush();
        Assert.True(run.WaitSettled(TimeSpan.FromSeconds(60)), "the writer never settled");
        var writes = run.RunningWrites;
        Assert.Equal(1, writes);
        run.Stopped("a");
        run.Running(A()); // an Idle and Running flip within the burst
        run.Flush();
        Assert.Equal(writes, run.RunningWrites);
    }

    [Fact]
    public void A_file_that_will_not_read_is_none_and_a_long_prompt_is_clipped()
    {
        File.WriteAllText(Path.Combine(_home, RunningAgents.FileName), "{ half written");
        Assert.Empty(RunningAgents.Start(_home).WasRunning("proj"));
        var clipped = RunningAgents.Clip(new string('x', RunningAgents.PromptLength + 50));
        Assert.Equal(RunningAgents.PromptLength + 1, clipped.Length);
        Assert.EndsWith("…", clipped);
    }

    // ---- the resume's task notification (measured on Claude Code 2.1.326, 2026-12-01)

    [Fact]
    public void A_task_notification_taken_without_a_turn_is_marked_as_ending_none()
    {
        var notice = Assert.IsType<TurnFinished>(Assert.Single(StreamParser.Parse(
            """{"type":"result","subtype":"success","is_error":false,"duration_api_ms":0,"num_turns":0,"result":"","total_cost_usd":0,"origin":{"kind":"task-notification"}}""")));
        Assert.True(notice.NoTurn);
        // a real turn's end, a self-started turn that called the model, and a failure all still end a turn
        Assert.False(Assert.IsType<TurnFinished>(Assert.Single(StreamParser.Parse(
            """{"type":"result","subtype":"success","is_error":false,"num_turns":1,"result":"banana","total_cost_usd":0.001}"""))).NoTurn);
        Assert.False(Assert.IsType<TurnFinished>(Assert.Single(StreamParser.Parse(
            """{"type":"result","subtype":"success","is_error":false,"num_turns":2,"result":"took it","origin":{"kind":"task-notification"}}"""))).NoTurn);
        Assert.False(Assert.IsType<TurnFinished>(Assert.Single(StreamParser.Parse(
            """{"type":"result","subtype":"error_during_execution","is_error":true,"num_turns":0,"errors":["No conversation found"],"origin":{"kind":"task-notification"}}"""))).NoTurn);
    }
}
