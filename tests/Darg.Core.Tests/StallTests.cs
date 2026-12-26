using System.Diagnostics;
using Darg.Core;

namespace Darg.Core.Tests;

public sealed class StallTests
{
    static AgentLaunch SlowReader() => OperatingSystem.IsWindows()
        ? new AgentLaunch("powershell.exe", null, ["-NoProfile", "-Command", "Start-Sleep 3; $null = [Console]::In.ReadToEnd()"])
        : new AgentLaunch("/bin/sh", null, ["-c", "sleep 3; cat >/dev/null"]);

    [Fact]
    public async Task Send_returns_before_the_child_reads()
    {
        await using var s = AgentSession.Run(SlowReader());
        var clock = Stopwatch.StartNew();
        s.Send(new string('x', 256 * 1024));
        s.Send("and a second message after it");
        Assert.True(clock.ElapsedMilliseconds < 1000, $"Send held the caller for {clock.ElapsedMilliseconds} ms");
    }

    [Fact]
    public async Task The_process_is_started_off_the_callers_thread_and_what_was_sent_meanwhile_still_arrives()
    {
        var psi = OperatingSystem.IsWindows()
            ? new AgentLaunch("powershell.exe", null, ["-NoProfile", "-Command", "[Console]::Out.WriteLine([Console]::In.ReadLine()); [Console]::Out.WriteLine([Console]::In.ReadLine())"])
            : new AgentLaunch("/bin/sh", null, ["-c", "head -n 2"]);
        AgentSession? started = null;
        var caller = 0;
        var thread = new Thread(() =>
        {
            caller = Environment.CurrentManagedThreadId;
            started = AgentSession.Run(psi);
            started.Send("hello");
            started.Starting.Wait(TimeSpan.FromSeconds(90));
        });
        thread.Start();
        Assert.True(thread.Join(TimeSpan.FromSeconds(100)), "the start never finished");
        await using var s = started!;
        Assert.True(await s.Starting);
        Assert.NotEqual(0, s.StartedOnThread);
        Assert.NotEqual(caller, s.StartedOnThread);
        await DargWait(() => !s.Running, "the child to echo two lines and exit", seconds: 90);
    }

    [Fact]
    public async Task A_start_that_fails_off_the_callers_thread_is_said_as_an_exit_even_to_a_late_handler()
    {
        var psi = new AgentLaunch(Path.Combine(Path.GetTempPath(), $"no-such-claude-{Guid.NewGuid():N}.exe"), null, []);
        var s = AgentSession.Run(psi);
        s.Send("sent before the start failed: queued, never written");
        await DargWait(() => !s.Running, "the session to read as not running");
        var seen = new TaskCompletionSource<AgentEvent>();
        s.Event += e => seen.TrySetResult(e);
        var exited = Assert.IsType<SessionExited>(await seen.Task.WaitAsync(TimeSpan.FromSeconds(5)));
        Assert.Equal(-1, exited.ExitCode);
        Assert.StartsWith("Couldn't start Claude:", exited.Stderr);
        Assert.True(s.DisposeAsync().AsTask().Wait(TimeSpan.FromSeconds(2)), "dispose waited on a process that never ran");
    }

    static async Task DargWait(Func<bool> condition, string what, int seconds = 10)
    {
        var end = DateTime.UtcNow.AddSeconds(seconds);
        while (!condition())
        {
            if (DateTime.UtcNow > end) throw new TimeoutException($"Waited {seconds} s for: {what}");
            await Task.Delay(20);
        }
    }

    [Fact]
    public void A_gap_over_the_threshold_is_a_stall_with_what_ran_in_it()
    {
        long now = 0;
        var tick = Stopwatch.Frequency / 1000;
        var watch = new StallWatch { Clock = new TickClock(() => now) };
        watch.Beat();
        now += 50 * tick;
        Assert.Null(watch.Beat());

        using (watch.Section("Work on"))
        {
            now += 100 * tick;
            using (watch.Section("Agents.Start")) now += 200 * tick;
            using (watch.Section("Agents.Start")) now += 100 * tick;
        }
        using (watch.Section("Board.Reload")) now += 50 * tick;
        now += 150 * tick;
        var stall = watch.Beat();

        Assert.NotNull(stall);
        Assert.Equal(600, stall.Ms, 1);
        Assert.Equal(new[] { "Work on", "Work on > Agents.Start", "Board.Reload" }, stall.Sections.Select(s => s.Name));
        Assert.Equal(400, stall.Sections[0].Ms, 1);
        Assert.Equal(2, stall.Sections[1].Count);
        Assert.Equal(150, stall.Unaccounted, 1);
        Assert.Contains("Work on > Agents.Start 300 (x2)", stall.Line());
        Assert.Same(stall, watch.Recent.Single());

        now += 50 * tick;
        Assert.Null(watch.Beat());
        using (watch.Section("Agents.Start")) now += 300 * tick;
        Assert.Equal("Agents.Start", Assert.Single(watch.Beat()!.Sections).Name);
    }

    sealed class Item(string name) { public override string ToString() => name; }

    [Fact]
    public void A_list_brought_up_to_date_keeps_the_items_that_stay()
    {
        Item a = new("a"), b = new("b"), c = new("c"), d = new("d"), e = new("e");
        var shown = new System.Collections.ObjectModel.ObservableCollection<Item>([a, b, c, d]);
        var changes = 0;
        shown.CollectionChanged += (_, _) => changes++;
        ListSync.Sync(shown, [b, a, e, d]);

        Assert.Equal(new[] { b, a, e, d }, shown);
        Assert.True(changes <= 3, $"{changes} changes");
        ListSync.Sync(shown, [b, a, e, d]);
        Assert.Equal(new[] { b, a, e, d }, shown);
        ListSync.Sync(shown, []);
        Assert.Empty(shown);
    }

    [Fact]
    public void A_card_read_again_unchanged_is_the_same_card()
    {
        var card = new Card("WOR-1", "Title", "Backlog", "", "Bug", ["ui", "perf"], "WOR-1 - Title.md", "words");
        var again = card with { Labels = ["ui", "perf"] };
        Assert.NotEqual(card, again);
        Assert.True(card.SameAs(again));
        Assert.False(card.SameAs(again with { Labels = ["ui"] }));
        Assert.False(card.SameAs(again with { Description = "other words" }));
        Assert.False(card.SameAs(again with { Status = "In Progress" }));
    }

    [Fact]
    public void A_stall_is_appended_to_the_log()
    {
        var dir = Directory.CreateTempSubdirectory("darg-stalls").FullName;
        try
        {
            long now = 0;
            var watch = new StallWatch { Clock = new TickClock(() => now), Files = Darg.Core.Platform.Adapters.DiskFileStore.Instance, LogFile = Path.Combine(dir, "stalls.log") };
            watch.Beat();
            now += Stopwatch.Frequency;
            watch.Beat();
            watch.Flush();
            Assert.Contains("stall 1000 ms", File.ReadAllText(Path.Combine(dir, "stalls.log")));
        }
        finally { Directory.Delete(dir, true); }
    }
}
