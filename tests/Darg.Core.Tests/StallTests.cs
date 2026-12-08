using System.Diagnostics;
using Darg.Core;

namespace Darg.Core.Tests;

/// <summary>WOR-0076: what froze the window when several cards were started, and the stall watch that found it.</summary>
public sealed class StallTests
{
    /// <summary>A child that reads nothing for a few seconds, as claude reads nothing while it starts up.</summary>
    static ProcessStartInfo SlowReader()
    {
        var psi = OperatingSystem.IsWindows()
            // not ping: DevServerTests counts the ping processes started while it runs
            ? new ProcessStartInfo("powershell.exe", ["-NoProfile", "-Command", "Start-Sleep 3; $null = [Console]::In.ReadToEnd()"])
            : new ProcessStartInfo("/bin/sh", ["-c", "sleep 3; cat >/dev/null"]);
        psi.RedirectStandardInput = psi.RedirectStandardOutput = psi.RedirectStandardError = true;
        psi.UseShellExecute = false;
        psi.CreateNoWindow = true;
        return psi;
    }

    [Fact]
    public async Task Send_returns_before_the_child_reads()
    {
        await using var s = AgentSession.Run(SlowReader());
        var clock = Stopwatch.StartNew();
        s.Send(new string('x', 256 * 1024)); // far more than a pipe holds: written straight, this waited for the child
        s.Send("and a second message after it");
        Assert.True(clock.ElapsedMilliseconds < 1000, $"Send held the caller for {clock.ElapsedMilliseconds} ms");
    }

    /// <summary>WOR-0307: Process.Start took 40 to 130 ms, on the UI thread when an agent started there, the largest part of
    /// what Work on held the window. It runs on another thread, and what is sent meanwhile is written once it's there.</summary>
    [Fact]
    public async Task The_process_is_started_off_the_callers_thread_and_what_was_sent_meanwhile_still_arrives()
    {
        var psi = OperatingSystem.IsWindows()
            ? new ProcessStartInfo("powershell.exe", ["-NoProfile", "-Command", "[Console]::Out.WriteLine([Console]::In.ReadLine()); [Console]::Out.WriteLine([Console]::In.ReadLine())"])
            : new ProcessStartInfo("/bin/sh", ["-c", "head -n 2"]);
        psi.RedirectStandardInput = psi.RedirectStandardOutput = psi.RedirectStandardError = true;
        psi.UseShellExecute = false;
        psi.CreateNoWindow = true;
        // a thread of its own that stays busy until the start is done, as the UI thread is: a pool thread that awaited
        // could be handed the start itself
        AgentSession? started = null;
        var caller = 0;
        var thread = new Thread(() =>
        {
            caller = Environment.CurrentManagedThreadId;
            started = AgentSession.Run(psi);
            started.Send("hello");
            // the start is a pool work item: a suite holding the pool can keep it waiting for a thread, so these bounds
            // are a hang's too (WOR-0418)
            started.Starting.Wait(TimeSpan.FromSeconds(90));
        });
        thread.Start();
        Assert.True(thread.Join(TimeSpan.FromSeconds(100)), "the start never finished");
        await using var s = started!;
        Assert.True(await s.Starting);
        Assert.NotEqual(0, s.StartedOnThread);
        Assert.NotEqual(caller, s.StartedOnThread);
        // the initialize request and the message, sent before the process was there, were both written to it in order.
        // WOR-0418: the child is Windows PowerShell, whose start-up (loading .NET Framework and its modules) a machine
        // running other suites stretched past the 10 s this once allowed: it failed once in five at 16 s. Nothing here
        // is about how fast the child is, only that both lines reach it, so the bound is a hang's, not a speed's
        await DargWait(() => !s.Running, "the child to echo two lines and exit", seconds: 90);
    }

    /// <summary>WOR-0307: the process is started off the caller's thread, so a start that fails comes after Run has
    /// returned, often before anything listens. It is said as an exit to every handler, one added late too, and the
    /// session reads as not running and disposes at once.</summary>
    [Fact]
    public async Task A_start_that_fails_off_the_callers_thread_is_said_as_an_exit_even_to_a_late_handler()
    {
        var psi = new ProcessStartInfo(Path.Combine(Path.GetTempPath(), $"no-such-claude-{Guid.NewGuid():N}.exe"))
        {
            RedirectStandardInput = true, RedirectStandardOutput = true, RedirectStandardError = true, UseShellExecute = false, CreateNoWindow = true,
        };
        var s = AgentSession.Run(psi);
        s.Send("sent before the start failed: queued, never written");
        await DargWait(() => !s.Running, "the session to read as not running");
        var seen = new TaskCompletionSource<AgentEvent>();
        s.Event += e => seen.TrySetResult(e); // added after the failure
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
        var tick = Stopwatch.Frequency / 1000; // a millisecond
        var watch = new StallWatch { Now = () => now };
        watch.Beat();
        now += 50 * tick;
        Assert.Null(watch.Beat()); // a normal beat

        using (watch.Section("Work on"))
        {
            now += 100 * tick;
            using (watch.Section("Agents.Start")) now += 200 * tick;
            using (watch.Section("Agents.Start")) now += 100 * tick;
        }
        using (watch.Section("Board.Reload")) now += 50 * tick;
        now += 150 * tick; // layout: in no section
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
        Assert.Null(watch.Beat()); // sections from before don't carry over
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
        ListSync.Sync(shown, [b, a, e, d]); // c gone, a and b swapped, e new before d

        Assert.Equal(new[] { b, a, e, d }, shown);
        Assert.True(changes <= 3, $"{changes} changes"); // a remove, a move, an insert: not a rebuild of all four
        ListSync.Sync(shown, [b, a, e, d]);
        Assert.Equal(new[] { b, a, e, d }, shown);
        ListSync.Sync(shown, []);
        Assert.Empty(shown);
    }

    [Fact]
    public void A_card_read_again_unchanged_is_the_same_card()
    {
        var card = new Card("WOR-1", "Title", "Backlog", "", "Bug", ["ui", "perf"], "WOR-1 - Title.md", "words");
        var again = card with { Labels = ["ui", "perf"] }; // a fresh list, as each read of the file makes
        Assert.NotEqual(card, again); // what a record's == says: the label lists are different objects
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
            var watch = new StallWatch { Now = () => now, LogFile = Path.Combine(dir, "stalls.log") };
            watch.Beat();
            now += Stopwatch.Frequency; // a second
            watch.Beat();
            watch.Flush();
            Assert.Contains("stall 1000 ms", File.ReadAllText(Path.Combine(dir, "stalls.log")));
        }
        finally { Directory.Delete(dir, true); }
    }
}
