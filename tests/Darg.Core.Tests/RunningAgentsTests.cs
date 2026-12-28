using Darg.Core;

namespace Darg.Core.Tests;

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
        var run = RunningAgents.Start(_home, Darg.Core.Platform.Adapters.DiskFileStore.Instance);
        run.Running(Entry("a"));
        run.Running(Entry("b"));
        run.Running(Entry("c", project: "other"));
        run.Stopped("b");
        run.Flush();
        Assert.Equal(["a", "c"], RunningAgents.Read(Darg.Core.Platform.Adapters.DiskFileStore.Instance, run.RunningFile).Select(e => e.Id).Order());

        var next = RunningAgents.Start(_home, Darg.Core.Platform.Adapters.DiskFileStore.Instance);
        Assert.Equal(["a"], next.WasRunning("proj").Select(e => e.Id));
        Assert.Equal(["c"], next.WasRunning("other").Select(e => e.Id));
        Assert.False(File.Exists(next.RunningFile));
        var kept = next.WasRunning("proj")[0];
        Assert.Equal("s-1", kept.Session);
        Assert.Equal("fix it", kept.Record!.Items.Single().Text);
        Assert.Equal("WOR-0001", kept.Record.CardId);
    }

    [Fact]
    public void Not_seen_to_it_is_still_listed_after_another_restart_until_dismissed()
    {
        RunningAgents.Start(_home, Darg.Core.Platform.Adapters.DiskFileStore.Instance).Running(Entry("a"));
        RunningAgents.For(_home, Darg.Core.Platform.Adapters.DiskFileStore.Instance).Flush();
        RunningAgents.Start(_home, Darg.Core.Platform.Adapters.DiskFileStore.Instance);
        var third = RunningAgents.Start(_home, Darg.Core.Platform.Adapters.DiskFileStore.Instance);
        Assert.Single(third.WasRunning("proj"));
        third.Dismiss("proj", "a");
        third.Flush();
        Assert.Empty(RunningAgents.Start(_home, Darg.Core.Platform.Adapters.DiskFileStore.Instance).WasRunning("proj"));
    }

    [Fact]
    public void Carrying_on_is_kept_until_a_crash_cuts_it_off_again()
    {
        RunningAgents.Start(_home, Darg.Core.Platform.Adapters.DiskFileStore.Instance).Running(Entry("a"));
        RunningAgents.For(_home, Darg.Core.Platform.Adapters.DiskFileStore.Instance).Flush();
        var next = RunningAgents.Start(_home, Darg.Core.Platform.Adapters.DiskFileStore.Instance);
        var at = new DateTimeOffset(2026, 12, 1, 7, 49, 0, TimeSpan.Zero);
        Assert.True(next.CarriedOn("proj", "a", at));
        Assert.False(next.CarriedOn("proj", "a"));
        Assert.False(next.CarriedOn("proj", "nobody"));
        next.Flush();
        Assert.Equal(at, Assert.Single(RunningAgents.Start(_home, Darg.Core.Platform.Adapters.DiskFileStore.Instance).WasRunning("proj")).CarriedOn);

        var third = RunningAgents.For(_home, Darg.Core.Platform.Adapters.DiskFileStore.Instance);
        third.Running(Entry("a"));
        third.Flush();
        Assert.Null(Assert.Single(RunningAgents.Start(_home, Darg.Core.Platform.Adapters.DiskFileStore.Instance).WasRunning("proj")).CarriedOn);
    }

    [Fact]
    public void Closing_freezes_the_record_so_agents_ending_as_the_app_goes_stay_listed()
    {
        var run = RunningAgents.Start(_home, Darg.Core.Platform.Adapters.DiskFileStore.Instance);
        run.Running(Entry("a"));
        run.Freeze();
        run.Stopped("a");
        Assert.Single(RunningAgents.Start(_home, Darg.Core.Platform.Adapters.DiskFileStore.Instance).WasRunning("proj"));
    }

    [Fact]
    public void An_entry_noted_again_keeps_when_it_was_first_seen_running()
    {
        var run = RunningAgents.Start(_home, Darg.Core.Platform.Adapters.DiskFileStore.Instance);
        var first = Entry("a");
        first.Since = new DateTimeOffset(2026, 12, 1, 5, 0, 0, TimeSpan.Zero);
        run.Running(first);
        run.Running(Entry("a", session: "s-2"));
        run.Flush();
        var e = Assert.Single(RunningAgents.Read(Darg.Core.Platform.Adapters.DiskFileStore.Instance, run.RunningFile));
        Assert.Equal("s-2", e.Session);
        Assert.Equal(first.Since, e.Since);
    }

    [Fact]
    public void Ten_agents_flipping_together_write_each_file_once_or_twice()
    {
        var files = new MemoryFileStore();
        var clock = new Microsoft.Extensions.Time.Testing.FakeTimeProvider();
        var run = RunningAgents.Start(_home, files, clock: clock);
        Parallel.For(0, 10, new ParallelOptions { MaxDegreeOfParallelism = 10 }, i =>
        {
            var id = "a" + i;
            for (var flip = 0; flip < 5; flip++)
            {
                run.Running(Entry(id, session: "s-" + flip));
                run.Stopped(id);
            }
            run.Running(Entry(id, session: "s-last"));
        });
        Assert.True(SpinWait.SpinUntil(() => { clock.Advance(BurstWriter.DefaultQuiet); return run.RunningWrites > 0; }, TimeSpan.FromSeconds(60)), "never written");
        clock.Advance(BurstWriter.DefaultQuiet * 2);
        Assert.InRange(run.RunningWrites, 1, 2);
        Assert.Equal(0, run.WasWrites);
        var kept = RunningAgents.Read(files, run.RunningFile);
        Assert.Equal(10, kept.Count);
        Assert.All(kept, e => Assert.Equal("s-last", e.Session));

        Parallel.For(0, 10, i => run.Stopped("a" + i));
        run.Flush();
        Assert.InRange(run.RunningWrites, 2, 3);
        Assert.False(files.Exists(run.RunningFile));
    }

    [Fact]
    public void Flush_writes_on_the_callers_thread_without_waiting_for_the_pool()
    {
        int? wroteOn = null;
        var writer = new BurstWriter(() => wroteOn = Environment.CurrentManagedThreadId, TimeSpan.FromHours(1));
        writer.Ask();
        writer.Flush();
        Assert.Equal(Environment.CurrentManagedThreadId, wroteOn);
        Assert.Equal(1, writer.Writes);
        writer.Flush();
        Assert.Equal(1, writer.Writes);
    }

    [Fact]
    public void A_burst_is_written_by_a_thread_of_its_own_not_a_pool_thread()
    {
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
        var run = RunningAgents.Start(_home, Darg.Core.Platform.Adapters.DiskFileStore.Instance);
        var held = new FileStream(run.RunningFile + ".tmp", FileMode.Create, FileAccess.ReadWrite, FileShare.None);
        try
        {
            run.Running(Entry("a"));
            run.Flush();
            Assert.False(File.Exists(run.RunningFile));
        }
        finally { held.Dispose(); }
        Assert.True(SpinWait.SpinUntil(() => RunningAgents.Read(Darg.Core.Platform.Adapters.DiskFileStore.Instance, run.RunningFile).Count == 1, TimeSpan.FromSeconds(10)), "never written once let go");
    }

    [Fact]
    public void A_burst_that_ends_as_it_began_writes_nothing()
    {
        var since = new DateTimeOffset(2026, 12, 6, 9, 0, 0, TimeSpan.Zero);
        RunningEntry A() { var e = Entry("a"); e.Since = since; return e; }
        var run = RunningAgents.Start(_home, Darg.Core.Platform.Adapters.DiskFileStore.Instance, TimeSpan.FromMinutes(5));
        run.Running(A());
        run.Flush();
        Assert.True(run.WaitSettled(TimeSpan.FromSeconds(60)), "the writer never settled");
        var writes = run.RunningWrites;
        Assert.Equal(1, writes);
        run.Stopped("a");
        run.Running(A());
        run.Flush();
        Assert.Equal(writes, run.RunningWrites);
    }

    [Fact]
    public void A_file_that_will_not_read_is_none_and_a_long_prompt_is_clipped()
    {
        File.WriteAllText(Path.Combine(_home, RunningAgents.FileName), "{ half written");
        Assert.Empty(RunningAgents.Start(_home, Darg.Core.Platform.Adapters.DiskFileStore.Instance).WasRunning("proj"));
        var clipped = RunningAgents.Clip(new string('x', RunningAgents.PromptLength + 50));
        Assert.Equal(RunningAgents.PromptLength + 1, clipped.Length);
        Assert.EndsWith("…", clipped);
    }


    [Fact]
    public void A_task_notification_taken_without_a_turn_is_marked_as_ending_none()
    {
        var notice = Assert.IsType<TurnFinished>(Assert.Single(StreamParser.Parse(
            """{"type":"result","subtype":"success","is_error":false,"duration_api_ms":0,"num_turns":0,"result":"","total_cost_usd":0,"origin":{"kind":"task-notification"}}""")));
        Assert.True(notice.NoTurn);
        Assert.False(Assert.IsType<TurnFinished>(Assert.Single(StreamParser.Parse(
            """{"type":"result","subtype":"success","is_error":false,"num_turns":1,"result":"banana","total_cost_usd":0.001}"""))).NoTurn);
        Assert.False(Assert.IsType<TurnFinished>(Assert.Single(StreamParser.Parse(
            """{"type":"result","subtype":"success","is_error":false,"num_turns":2,"result":"took it","origin":{"kind":"task-notification"}}"""))).NoTurn);
        Assert.False(Assert.IsType<TurnFinished>(Assert.Single(StreamParser.Parse(
            """{"type":"result","subtype":"error_during_execution","is_error":true,"num_turns":0,"errors":["No conversation found"],"origin":{"kind":"task-notification"}}"""))).NoTurn);
    }
}
