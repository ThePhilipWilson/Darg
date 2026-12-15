using System.Diagnostics;
using Darg.Core;

namespace Darg.Core.Tests;

/// <summary>WOR-0301: seven stalls of 17 to 82 s on the real instance had no stack and no section, and nothing said
/// why. Now a stall held past the watchdog's look says why it has no stack, carries the machine's load, and a
/// snapshot that comes back after its stall ended is logged after it instead of dropped.</summary>
public sealed class StallNoStackTests : IDisposable
{
    static readonly long Tick = Stopwatch.Frequency / 1000; // a millisecond
    readonly string _dir = Directory.CreateTempSubdirectory("darg-nostack").FullName;
    string Log => Path.Combine(_dir, "stalls.log");

    public void Dispose()
    {
        try { Directory.Delete(_dir, true); } catch (IOException) { }
    }

    // WOR-0370: how long a wait on another thread may take before the test gives up. Every clock the watch reads is
    // the test's own, so this only bounds a machine too loaded to schedule a thread; 10 s failed once in a full run
    // beside other agents' suites with commit at 87%.
    static readonly TimeSpan Patience = TimeSpan.FromSeconds(60);

    /// <summary>The watchdog's step on a thread of its own, as the app's watchdog thread runs it (UiStacks), never a
    /// pool thread: a unit run's other tests can hold the pool long enough that Task.Run's step hadn't started in 10 s.</summary>
    static Task OnOwnThread(Action step) =>
        Task.Factory.StartNew(step, CancellationToken.None, TaskCreationOptions.LongRunning, TaskScheduler.Default);

    [Fact]
    public void A_snapshot_still_out_when_the_stall_ends_is_named_and_its_stack_logged_after_it()
    {
        long now = 0;
        using var entered = new ManualResetEventSlim();
        using var release = new ManualResetEventSlim();
        var watch = new StallWatch
        {
            Clock = new TickClock(() => Interlocked.Read(ref now)), LogFile = Log,
            Sampler = () => { entered.Set(); release.Wait(); return "System.IO.FileSystem.CreateDirectory\nDarg.Core.Slow.Thing\n"; },
        };
        watch.Beat();
        Interlocked.Exchange(ref now, 1100 * Tick);
        var watchdog = OnOwnThread(watch.Watch);
        Assert.True(entered.Wait(Patience), "the watchdog never asked for the snapshot");
        Interlocked.Exchange(ref now, 64_000 * Tick);
        var stall = watch.Beat()!;

        Assert.Empty(stall.Stacks);
        Assert.Equal("the snapshot asked for at 1.1 s hadn't come back 62.9 s later (logged below as a late stack if it does)", stall.NoStack);

        release.Set();
        Assert.True(watchdog.Wait(Patience), "the watchdog's step didn't end once the snapshot came back");
        watch.Flush(Patience);
        var lines = File.ReadAllLines(Log);
        Assert.True(lines.Length >= 5, "the late stack wasn't logged after the stall:\n" + string.Join("\n", lines));
        Assert.Contains("stall 64000 ms", lines[0]);
        Assert.Equal("    no stack: " + stall.NoStack, lines[1]);
        Assert.StartsWith($"    late stack for the stall logged at {stall.At:yyyy-MM-dd HH:mm:ss.fff}:", lines[2]);
        Assert.EndsWith(": UI thread at 1.1 s, the snapshot took 62.9 s:", lines[2]);
        Assert.Equal("      System.IO.FileSystem.CreateDirectory", lines[3]);
        Assert.Equal("      Darg.Core.Slow.Thing", lines[4]);
    }

    /// <summary>WOR-0370: a line written just as the writer found the queue empty, before its task had ended, saw a
    /// writer still running and started none, so it sat unwritten (a late stack written then was never logged).</summary>
    [Fact]
    public void Every_line_written_while_the_writer_is_finishing_still_reaches_the_log()
    {
        long now = 0;
        var watch = new StallWatch { Clock = new TickClock(() => Interlocked.Read(ref now)), LogFile = Log };
        using var second = new ManualResetEventSlim();
        var once = 0;
        // the second stall is logged from inside the first writer's last moment, on another thread, as the watchdog's
        // late stack is: the writer is still running then, its queue already looked at and found empty
        watch.WriterDone = () =>
        {
            if (Interlocked.Exchange(ref once, 1) != 0) return;
            var t = new Thread(() => { Interlocked.Exchange(ref now, 1000 * Tick); watch.Beat(); second.Set(); });
            t.Start();
            Assert.True(t.Join(Patience));
        };
        watch.Beat();
        Interlocked.Exchange(ref now, 400 * Tick);
        watch.Beat();
        Assert.True(second.Wait(Patience), "the writer never finished the first stall");
        watch.Flush(Patience);

        var text = File.ReadAllText(Log);
        Assert.Contains(" stall 400 ms", text);
        Assert.Contains(" stall 600 ms", text);
    }

    [Fact]
    public void A_stall_the_watchdog_slept_through_says_the_whole_process_was_held_and_reads_the_machine_as_it_logs()
    {
        long now = 0;
        var watch = new StallWatch { Clock = new TickClock(() => now), LogFile = Log, Sampler = () => "x\n", Machine = () => "commit 97%, disk 1 D: queue 14 busy 100%" };
        watch.Beat();
        now = 300 * Tick;
        watch.Watch(); // too early for a stack; the watchdog's last step
        now = 20_000 * Tick; // and nothing from it for 19.7 s
        var stall = watch.Beat()!;
        watch.Flush(Patience);

        Assert.Equal("the watchdog's own thread didn't run for 19.7 s of it, so the whole process was held (paging, suspended, or the machine asleep)", stall.NoStack);
        var text = File.ReadAllText(Log);
        Assert.Contains("    machine as it was logged: commit 97%, disk 1 D: queue 14 busy 100%", text);
        Assert.Contains("    no stack: the watchdog's own thread didn't run for 19.7 s", text);
    }

    [Fact]
    public void A_stall_while_the_watchdog_is_busy_with_an_earlier_one_says_so()
    {
        long now = 0;
        using var entered = new ManualResetEventSlim();
        using var release = new ManualResetEventSlim();
        var watch = new StallWatch { Clock = new TickClock(() => Interlocked.Read(ref now)), Sampler = () => { entered.Set(); release.Wait(); return "x\n"; } };
        watch.Beat();
        Interlocked.Exchange(ref now, 1000 * Tick);
        var watchdog = OnOwnThread(watch.Watch);
        Assert.True(entered.Wait(Patience));
        Interlocked.Exchange(ref now, 2000 * Tick);
        watch.Beat(); // the first stall ends, its snapshot still out
        Interlocked.Exchange(ref now, 30_000 * Tick);
        var second = watch.Beat()!;
        release.Set();
        watchdog.Wait(Patience);

        Assert.Equal("the watchdog was still taking the stack of an earlier stall, asked for 29.0 s before this one ended", second.NoStack);
    }

    [Fact]
    public void A_stall_with_its_stack_carries_the_machine_read_at_the_first_look_and_a_slow_snapshot_says_how_long()
    {
        long now = 0;
        var reads = 0;
        var watch = new StallWatch
        {
            Clock = new TickClock(() => Interlocked.Read(ref now)), LogFile = Log,
            Machine = () => { Interlocked.Increment(ref reads); return "commit 60%, 2.0 GB RAM free"; },
            Sampler = () => { Interlocked.Add(ref now, 700 * Tick); return "Wait\n"; }, // a snapshot that takes 0.7 s
        };
        watch.Beat();
        Interlocked.Exchange(ref now, 1100 * Tick);
        watch.Watch();
        Interlocked.Exchange(ref now, 3200 * Tick);
        watch.Watch(); // the second stack: the machine isn't read again
        var stall = watch.Beat()!;
        watch.Flush(Patience);

        Assert.Null(stall.NoStack);
        Assert.Equal(1, reads);
        Assert.Contains("    UI thread at 1.1 s, 3.2 s (the snapshot took 0.7 s):", stall.Detail());
        Assert.Contains("    machine at 1.1 s: commit 60%, 2.0 GB RAM free", File.ReadAllText(Log));
    }

    /// <summary>QA, round 1: the machine was read on the watchdog's thread before the stack, a cold read takes most
    /// of a second, and a stall ending inside it was blamed on the process being held or the sampler giving none.</summary>
    [Fact]
    public void A_slow_machine_read_never_holds_up_the_stack_and_a_stall_ending_during_it_keeps_both()
    {
        long now = 0;
        using var reading = new ManualResetEventSlim();
        using var release = new ManualResetEventSlim();
        var asked = 0;
        var watch = new StallWatch
        {
            Clock = new TickClock(() => Interlocked.Read(ref now)), LogFile = Log, MachineWait = Patience,
            Machine = () => { reading.Set(); release.Wait(); return "commit 70%, disk 0 D: queue 9 busy 100%"; },
            Sampler = () => { Interlocked.Increment(ref asked); return "System.IO.File.ReadAllText\nDarg.Core.Slow.Read\n"; },
        };
        watch.Beat();
        Interlocked.Exchange(ref now, 1100 * Tick);
        var watchdog = OnOwnThread(watch.Watch);
        Assert.True(watchdog.Wait(Patience), "the watchdog waited on the machine read");
        Assert.True(reading.Wait(Patience));
        Assert.Equal(1, asked); // the stack was taken while the machine was still being read
        Interlocked.Exchange(ref now, 2100 * Tick);
        var stall = watch.Beat()!; // the stall ends with the machine read still out

        Assert.Null(stall.NoStack);
        Assert.Contains("Darg.Core.Slow.Read", stall.Detail());
        release.Set();
        watch.Flush(Patience);
        var text = File.ReadAllText(Log);
        Assert.Contains("    machine at 1.1 s: commit 70%, disk 0 D: queue 9 busy 100%", text);
        Assert.DoesNotContain("no stack", text);
    }

    [Fact]
    public void A_stall_ending_with_the_snapshot_and_the_machine_read_both_out_blames_the_snapshot()
    {
        long now = 0;
        using var inSampler = new ManualResetEventSlim();
        using var release = new ManualResetEventSlim();
        var watch = new StallWatch
        {
            Clock = new TickClock(() => Interlocked.Read(ref now)), LogFile = Log, MachineWait = Patience,
            Machine = () => { release.Wait(); return "commit 95%"; },
            Sampler = () => { inSampler.Set(); release.Wait(); return "x\n"; },
        };
        watch.Beat();
        Interlocked.Exchange(ref now, 1100 * Tick);
        var watchdog = OnOwnThread(watch.Watch);
        Assert.True(inSampler.Wait(Patience));
        Interlocked.Exchange(ref now, 1700 * Tick);
        var stall = watch.Beat()!;
        release.Set();
        watchdog.Wait(Patience);
        watch.Flush(Patience);

        Assert.Equal("the snapshot asked for at 1.1 s hadn't come back 0.6 s later (logged below as a late stack if it does)", stall.NoStack);
        Assert.Contains("    machine at 1.1 s: commit 95%", File.ReadAllText(Log));
    }

    [Fact]
    public void Only_a_sampler_that_answered_nothing_is_blamed_for_giving_none()
    {
        long now = 0;
        var watch = new StallWatch { Clock = new TickClock(() => now), Sampler = () => null };
        watch.Beat();
        now = 1100 * Tick;
        watch.Watch();
        now = 1800 * Tick;
        watch.Watch(); // a step inside the stall, so the watchdog wasn't held
        now = 2000 * Tick;
        Assert.Equal("the sampler gave none", watch.Beat()!.NoStack);
    }

    [Fact]
    public void A_stall_that_ends_just_past_the_look_gets_no_note()
    {
        long now = 0;
        var watch = new StallWatch { Clock = new TickClock(() => now), Sampler = () => "x\n" };
        watch.Beat();
        now = 900 * Tick;
        watch.Watch();
        now = 1200 * Tick; // ended before the watchdog's next step: too short to say anything about
        Assert.Null(watch.Beat()!.NoStack);

        var start = now;
        now = start + 900 * Tick;
        watch.Watch();
        now = start + 1700 * Tick; // past a second and two steps, with no step after the first: named, but not as a held process
        Assert.Equal("the watchdog didn't get to look in time", watch.Beat()!.NoStack);
    }

    [Fact]
    public void The_log_is_written_off_the_thread_that_beats()
    {
        long now = 0;
        var beatThread = Environment.CurrentManagedThreadId;
        var readOn = 0;
        var watch = new StallWatch { Clock = new TickClock(() => now), LogFile = Log, Machine = () => { readOn = Environment.CurrentManagedThreadId; return "commit 50%"; } };
        watch.Beat();
        now = 5000 * Tick;
        var stall = watch.Beat()!;
        watch.Flush(Patience);

        Assert.Equal("stacks are off (DARG_STACKS=0, or the watchdog isn't running)", stall.NoStack);
        Assert.NotEqual(0, readOn);
        Assert.NotEqual(beatThread, readOn);
        Assert.Contains("machine as it was logged: commit 50%", File.ReadAllText(Log));
    }

    [Fact]
    public void The_machine_reading_names_the_commit_charge_here()
    {
        if (!OperatingSystem.IsWindows()) return;
        var reading = MachineLoad.Read();
        Assert.NotNull(reading);
        Assert.Matches(@"^commit \d+%, \d+\.\d GB RAM free", reading);
    }
}
