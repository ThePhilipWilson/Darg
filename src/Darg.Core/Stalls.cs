using System.Globalization;
using System.Diagnostics;
using System.Text;

namespace Darg.Core.Platform;

/// <summary>Watches the UI thread for stalls (WOR-0076). A heartbeat on the UI thread calls <see cref="Beat"/>
/// every <see cref="Interval"/>; a gap over <see cref="Threshold"/> means the thread was held that long (no input,
/// no repaint), and it is logged with the named sections (<see cref="Section"/>) that ran during it, slowest
/// first, so the log says what held it. Time in no section is layout, rendering and bindings.</summary>
public sealed class StallWatch
{
    public static StallWatch Shared { get; } = new();

    public TimeSpan Threshold { get; set; } = TimeSpan.FromMilliseconds(200);
    public TimeSpan Interval { get; init; } = TimeSpan.FromMilliseconds(50);
    /// <summary>Where stalls are appended (stalls.log in the instance folder); null: kept only in <see cref="Recent"/>.</summary>
    public string? LogFile { get; set; }
    /// <summary>The clock for time stamps, the stall's wall time and <see cref="Flush"/>'s wait; a fake one moves them in a test.</summary>
    public TimeProvider Clock { get; init; } = TimeProvider.System;
    long Now() => Clock.GetTimestamp();
    /// <summary>Time the process has spent paused for garbage collection so far (the test's, or the runtime's).</summary>
    public Func<TimeSpan> GcPauses { get; init; } = GC.GetTotalPauseDuration;

    /// <summary>Gets the UI thread's stack as text, from another thread (the Desktop's ClrMD snapshot), for
    /// <see cref="Watch"/> to call while the UI thread is held; null: no stacks taken.</summary>
    public Func<string?>? Sampler { get; set; }
    /// <summary>How long the UI thread must be held before its stack is taken, then how often again, and how many at most per stall.</summary>
    public TimeSpan SampleAfter { get; set; } = TimeSpan.FromSeconds(1);
    public TimeSpan SampleEvery { get; set; } = TimeSpan.FromSeconds(2);
    public int MaxSamples { get; set; } = 5;
    /// <summary>Reads how loaded the machine is (<see cref="MachineLoad.Read"/>), at the stall's first sample, for its
    /// log entry (WOR-0301); null: not read. It runs on a thread of its own, never in front of the stack: a cold
    /// read takes most of a second.</summary>
    public Func<string?>? Machine { get; set; }
    /// <summary>A gap this long between the watchdog's own steps means its thread was held too: the whole process waited.</summary>
    public TimeSpan WatchdogHeld { get; set; } = TimeSpan.FromSeconds(1);
    /// <summary>How often the watchdog steps (<see cref="Watch"/>); a stall shorter than <see cref="SampleAfter"/> and two
    /// of these may end before its look, so it gets no note about a missing stack.</summary>
    public TimeSpan WatchEvery { get; set; } = TimeSpan.FromMilliseconds(250);
    /// <summary>How long the log writer waits for a machine reading still out when its stall ended, before logging the
    /// stall without it (WOR-0412: a test sets its own, since on a loaded machine the reading's thread can take longer).</summary>
    public TimeSpan MachineWait { get; set; } = TimeSpan.FromSeconds(10);

    readonly object _lock = new();
    readonly Dictionary<string, Timed> _done = [];
    // every top-level section and counted event since the last perf line (WOR-0161)
    readonly Dictionary<string, Timed> _tally = [];
    readonly List<(double At, string Stack, double Took)> _samples = [];
    long _sampledFor = -1;
    int _sampledCount;
    // WOR-0301: what the watchdog did about the stall now running, so a stall with no stack says why
    long _watchedAt;          // when the watchdog's last step ended (0: never)
    double _watchGapMs;       // its longest gap between steps during the stall _sampledFor
    long _askingFor = -1;     // the stall whose stack is being taken now (-1: none)
    double _askedAtMs;        // how far into that stall it was asked for
    long _askedAt;            // and when
    long _gaveNoneFor = -1;   // the stall the sampler last answered null for
    Task<string?>? _machine;  // the machine's load, being read or read, for the stall _sampledFor
    double _machineAtMs;
    // when each logged stall began (its last beat before the gap) and when it was logged, for a stack that comes back after it
    readonly Dictionary<long, DateTime> _logged = [];
    readonly List<Stall> _recent = [];
    long _last;
    bool _beating;
    TimeSpan _gcAtLast;
    [ThreadStatic] static List<string>? _open;

    /// <summary>The last stalls seen (up to 50), newest last.</summary>
    public IReadOnlyList<Stall> Recent { get { lock (_lock) return _recent.ToList(); } }

    /// <summary>Time a piece of work: <c>using var _ = StallWatch.Shared.Section("Board.Reload");</c>. Sections
    /// inside sections are named by their path ("Work on > Agents.Start"). Meant for UI-thread work: a section on another thread doesn't hold the UI.</summary>
    public Scope Section(string name)
    {
        var open = _open ??= [];
        open.Add(name);
        return new Scope(this, string.Join(" > ", open), open.Count == 1, Now());
    }

    /// <summary>Called with each section's path as it ends (the tests watch for sections run inside each other, WOR-0227).</summary>
    public Action<string>? SectionEnded { get; set; }

    /// <summary>Called with each section's path and how long it took as it ends, on the thread that ran it (WOR-0391: a test
    /// that caps how long a command holds the UI says which sections the time went to when it fails).</summary>
    public event Action<string, double>? SectionTimed;

    void Ended(string path, bool top, long started)
    {
        var open = _open;
        if (open is { Count: > 0 }) open.RemoveAt(open.Count - 1);
        SectionEnded?.Invoke(path);
        var ms = Ms(Now() - started);
        SectionTimed?.Invoke(path, ms);
        // added up by name, so a flood of small pieces of work shows as well as one slow one
        lock (_lock)
        {
            _done[path] = _done.TryGetValue(path, out var t) ? t with { Ms = t.Ms + ms, Count = t.Count + 1 } : new Timed(path, ms, top, 1);
            if (top) _tally[path] = _tally.TryGetValue(path, out var a) ? a with { Ms = a.Ms + ms, Count = a.Count + 1 } : new Timed(path, ms, true, 1);
        }
    }

    /// <summary>Count an event that isn't timed (a file watcher firing, an API request), for the perf line.</summary>
    public void Count(string name)
    {
        lock (_lock) _tally[name] = _tally.TryGetValue(name, out var a) ? a with { Count = a.Count + 1 } : new Timed(name, 0, false, 1);
    }

    /// <summary>The top-level sections and counted events since the last call, busiest first, and starts again.</summary>
    public IReadOnlyList<Timed> TakeTally()
    {
        lock (_lock)
        {
            var all = _tally.Values.OrderByDescending(t => t.Ms).ThenByDescending(t => t.Count).ToList();
            _tally.Clear();
            return all;
        }
    }

    /// <summary>The watchdog's step, called from a thread of its own every few hundred ms: while the UI thread has
    /// gone <see cref="SampleAfter"/> without a beat, take its stack with <see cref="Sampler"/> (then every
    /// <see cref="SampleEvery"/>, up to <see cref="MaxSamples"/>), to go into the stall's log entry. The stack says
    /// what held it when no section does ("in no section": a wait, a lock, a file read nobody timed, layout).</summary>
    public void Watch()
    {
        if (Sampler is not { } sampler || !Volatile.Read(ref _beating)) return;
        var start = Now();
        var last = Interlocked.Read(ref _last);
        var held = Ms(start - last);
        int count;
        lock (_lock)
        {
            if (_sampledFor != last) { _sampledFor = last; _sampledCount = 0; _watchGapMs = 0; _machine = null; }
            // the gap since the watchdog's last step, counted only inside this stall: over WatchdogHeld, its thread was held too
            if (_watchedAt != 0) _watchGapMs = Math.Max(_watchGapMs, Ms(start - Math.Max(_watchedAt, last)));
            if (_sampledCount >= MaxSamples || held < SampleAfter.TotalMilliseconds + _sampledCount * SampleEvery.TotalMilliseconds)
            {
                _watchedAt = start;
                return;
            }
            count = ++_sampledCount;
            // asking from here on, in the same step as counting the look, so a stall ending now is told as one whose snapshot is out
            _askingFor = last; _askedAtMs = held; _askedAt = start;
            // the machine is read beside the snapshot, never in front of it
            if (count == 1 && Machine is { } machine)
            {
                _machineAtMs = held;
                _machine = Task.Factory.StartNew(() =>
                {
                    try { return machine(); }
                    catch (Exception e) { return $"couldn't read it: {e.GetType().Name}"; }
                }, CancellationToken.None, TaskCreationOptions.LongRunning, TaskScheduler.Default);
            }
        }
        var asked = start;
        var askedAt = held;
        string? stack;
        try { stack = sampler(); }
        catch (Exception e) { stack = $"(couldn't take the stack: {e.GetType().Name}: {e.Message})"; }
        var back = Now();
        var took = Ms(back - asked);
        DateTime? endedAt = null;
        lock (_lock)
        {
            _askingFor = -1;
            _watchedAt = back;
            if (stack is null) { _gaveNoneFor = last; return; }
            if (Interlocked.Read(ref _last) == last) _samples.Add((askedAt, stack, took)); // no beat since: it's this stall's
            else if (_logged.TryGetValue(last, out var at)) endedAt = at;
        }
        // it came back after the stall ended: the stall is logged already, so the stack goes after it, naming it (WOR-0301)
        if (endedAt is { } ended)
            Write(LateStack(ended, askedAt, took, stack));
    }

    /// <summary>A stack that came back after its stall was logged, as stalls.log's lines for it.</summary>
    public static string LateStack(DateTime stallLogged, double askedAtMs, double tookMs, string stack)
    {
        var sb = new StringBuilder();
        sb.Append(CultureInfo.InvariantCulture, $"    late stack for the stall logged at {stallLogged:yyyy-MM-dd HH:mm:ss.fff}: UI thread at {askedAtMs / 1000:0.0} s, the snapshot took {tookMs / 1000:0.0} s:").AppendLine();
        foreach (var frame in stack.Split('\n', StringSplitOptions.RemoveEmptyEntries)) sb.Append("      ").AppendLine(frame.TrimEnd());
        return sb.ToString();
    }

    /// <summary>A heartbeat on the UI thread. Returns the stall when the gap since the last beat was over the
    /// threshold (and logs it), else null. The sections that ended since the last beat go with it either way.</summary>
    public Stall? Beat()
    {
        var now = Now();
        List<Timed> sections;
        List<(double At, string Stack, double Took)> samples;
        string? noStack = null;
        Task<string?>? machine = null;
        double machineAt = 0;
        var gcNow = GcPauses();
        var at = Clock.GetLocalNow().DateTime; // the stall's time, also what a late stack names it by
        var (last, gcLast, beating) = (_last, _gcAtLast, _beating);
        lock (_lock)
        {
            sections = [.. _done.Values]; _done.Clear();
            samples = [.. _samples]; _samples.Clear();
            Interlocked.Exchange(ref _last, now);
            if (beating && Ms(now - last) >= Threshold.TotalMilliseconds)
            {
                if (_sampledFor == last) { machine = _machine; machineAt = _machineAtMs; }
                if (samples.Count == 0 && Ms(now - last) >= (SampleAfter + 2 * WatchEvery).TotalMilliseconds) noStack = WhyNoStack(last, now);
                _logged[last] = at;
                if (_logged.Count > 20) _logged.Remove(_logged.Keys.Min());
            }
        }
        _gcAtLast = gcNow;
        Volatile.Write(ref _beating, true);
        if (!beating) return null;
        var gap = Ms(now - last);
        if (gap < Threshold.TotalMilliseconds) return null;
        var stall = new Stall(at, gap, sections.Where(s => s.Ms >= 1).OrderByDescending(s => s.Ms).ToList())
        {
            GcMs = (gcNow - gcLast).TotalMilliseconds,
            Stacks = samples.GroupBy(x => x.Stack).Select(g => new StackSample(g.Select(x => x.At).ToList(), g.Key) { TookMs = g.Max(x => x.Took) }).ToList(),
            NoStack = noStack,
            Machine = machine is { IsCompletedSuccessfully: true } done ? done.Result : null,
            MachinePending = machine is { IsCompleted: false } ? machine : null,
            MachineAtMs = machineAt,
        };
        lock (_lock)
        {
            _recent.Add(stall);
            if (_recent.Count > 50) _recent.RemoveAt(0);
        }
        Log(stall);
        return stall;
    }

    /// <summary>Why a stall held past <see cref="SampleAfter"/> has no stack (called under the lock as it's logged).</summary>
    string WhyNoStack(long last, long now)
    {
        if (Sampler is null) return "stacks are off (DARG_STACKS=0, or the watchdog isn't running)";
        if (_askingFor == last)
            return $"the snapshot asked for at {_askedAtMs / 1000:0.0} s hadn't come back {Ms(now - _askedAt) / 1000:0.0} s later (logged below as a late stack if it does)";
        if (_askingFor != -1)
            return $"the watchdog was still taking the stack of an earlier stall, asked for {Ms(now - _askedAt) / 1000:0.0} s before this one ended";
        var gap = _sampledFor == last ? _watchGapMs : 0;
        var since = _watchedAt == 0 ? double.PositiveInfinity : Ms(now - Math.Max(_watchedAt, last));
        gap = Math.Max(gap, since);
        if (gap >= WatchdogHeld.TotalMilliseconds)
            return double.IsPositiveInfinity(gap)
                ? "the watchdog never ran during it"
                : $"the watchdog's own thread didn't run for {gap / 1000:0.0} s of it, so the whole process was held (paging, suspended, or the machine asleep)";
        return _gaveNoneFor == last ? "the sampler gave none" : "the watchdog didn't get to look in time";
    }

    void Log(Stall stall) => Write(null, stall);

    // stalls.log is written off the UI thread (WOR-0301): an append on a saturated drive held it, and that hold
    // showed as the next stall, in no section
    readonly Queue<(string? Text, Stall? Stall)> _writes = new();
    Task _writer = Task.CompletedTask;
    // set while a writer is draining, cleared under the lock in the same step that finds the queue empty (WOR-0370):
    // a write landing after that look but before the writer's task completed saw it still running and started none,
    // so its line sat in the queue until the next write (a late stack, say, never logged)
    bool _draining;

    void Write(string? text, Stall? stall = null)
    {
        if (LogFile is null) return;
        lock (_writes)
        {
            _writes.Enqueue((text, stall));
            if (_draining) return;
            _draining = true;
            _writer = Task.Factory.StartNew(Drain, CancellationToken.None, TaskCreationOptions.LongRunning, TaskScheduler.Default);
        }
    }

    void Drain()
    {
        while (true)
        {
            (string? Text, Stall? Stall) next;
            lock (_writes) { if (!_writes.TryDequeue(out next)) { _draining = false; break; } }
            var text = next.Text;
            if (next.Stall is { } stall)
            {
                // still being read when the stall ended: wait for it here, off the UI thread
                if (stall.Machine is null && stall.MachinePending is { } pending)
                {
                    try { if (pending.Wait(MachineWait)) stall = stall with { Machine = pending.Result }; } catch (Exception swallowed) when (swallowed is System.AggregateException or System.OperationCanceledException) { }
                }
                // the watchdog didn't read the machine for it (it was held, busy or off): read it now, saying so
                else if (stall.Machine is null && stall.NoStack is not null && Machine is { } machine)
                {
                    try { stall = stall with { Machine = machine(), MachineAtEnd = true }; } catch (Exception swallowed) { System.Diagnostics.Trace.WriteLine($"Stalls: {swallowed.Message}"); }
                }
                next = (null, stall);
            }
            try
            {
                // a throw here would end the writer with _draining still set, and nothing would be logged again
                if (next.Stall is { } done) text = done.Line() + Environment.NewLine + done.Detail();
                if (LogFile is not { } file) continue;
                LogKeep.Append(file, text);
            }
            catch (Exception swallowed) { System.Diagnostics.Trace.WriteLine($"Stalls: {swallowed.Message}"); }
        }
        WriterDone?.Invoke(); // the tests' way into the gap between the writer's last look and its task ending
    }

    /// <summary>Called on the writer's thread after it found nothing left to write, before its task ends (tests).</summary>
    internal Action? WriterDone { get; set; }

    /// <summary>Waits until everything queued for stalls.log is written (tests, and closing), up to <paramref name="limit"/> (10 s).</summary>
    public void Flush(TimeSpan? limit = null)
    {
        var until = Clock.GetUtcNow() + (limit ?? TimeSpan.FromSeconds(10));
        while (true)
        {
            Task writer;
            lock (_writes) { if (!_draining) return; writer = _writer; }
            var left = until - Clock.GetUtcNow();
            if (left <= TimeSpan.Zero || !writer.Wait(left)) return;
        }
    }

    double Ms(long ticks) => ticks * 1000.0 / Clock.TimestampFrequency;

    public readonly struct Scope(StallWatch watch, string path, bool top, long started) : IDisposable
    {
        public void Dispose() => watch.Ended(path, top, started);
    }
}

/// <summary>A section of work that ended during a stall: its path ("Work on > Agents.Start"), how long it took in
/// all, whether it's a top-level one (top-level ones don't overlap, so they add up), and how many times it ran.</summary>
public sealed record Timed(string Name, double Ms, bool Top, int Count = 1);

/// <summary>A stack of the UI thread taken during a stall, and how far into the stall (ms) each time it was seen.</summary>
public sealed record StackSample(IReadOnlyList<double> At, string Stack)
{
    /// <summary>How long the slowest snapshot of this stack took (WOR-0301).</summary>
    public double TookMs { get; init; }
}

/// <summary>A gap in the UI thread's heartbeat, with the sections that ran in it, slowest first.</summary>
public sealed record Stall(DateTime At, double Ms, IReadOnlyList<Timed> Sections)
{
    /// <summary>How much of the gap the garbage collector had every thread paused (it may overlap sections).</summary>
    public double GcMs { get; init; }

    /// <summary>The UI thread's stacks taken while it was held (<see cref="StallWatch.Watch"/>), each one once with every time it was seen.</summary>
    public IReadOnlyList<StackSample> Stacks { get; init; } = [];

    /// <summary>Why a stall held past the watchdog's first look has no stack (WOR-0301); null when it has one or was too short.</summary>
    public string? NoStack { get; init; }

    /// <summary>How loaded the machine was (<see cref="MachineLoad"/>), read <see cref="MachineAtMs"/> into the stall, or as it was logged when <see cref="MachineAtEnd"/>.</summary>
    public string? Machine { get; init; }
    public double MachineAtMs { get; init; }
    public bool MachineAtEnd { get; init; }
    /// <summary>The machine's load still being read when the stall ended; the log writer waits for it.</summary>
    internal Task<string?>? MachinePending { get; init; }

    /// <summary>The stacks, indented under the stall's line in stalls.log ("" when none were taken).</summary>
    public string Detail()
    {
        var sb = new StringBuilder();
        if (Machine is not null)
        {
            // a reading of more than a line (the busiest processes' disk I/O under a saturated disk, WOR-0363): each further line on its own
            var lines = Machine.Split('\n', StringSplitOptions.RemoveEmptyEntries);
            sb.Append("    machine ").Append(MachineAtEnd ? "as it was logged" : $"at {MachineAtMs / 1000:0.0} s").Append(": ").AppendLine(lines.FirstOrDefault()?.TrimEnd() ?? "");
            foreach (var more in lines.Skip(1)) sb.Append("    ").AppendLine(more.TrimEnd());
        }
        if (NoStack is not null) sb.Append("    no stack: ").AppendLine(NoStack);
        foreach (var s in Stacks)
        {
            sb.Append("    UI thread at ").Append(string.Join(", ", s.At.Select(a => $"{a / 1000:0.0} s")));
            if (s.TookMs >= 500) sb.Append(CultureInfo.InvariantCulture, $" (the snapshot took {s.TookMs / 1000:0.0} s)");
            sb.AppendLine(":");
            foreach (var frame in s.Stack.Split('\n', StringSplitOptions.RemoveEmptyEntries)) sb.Append("      ").AppendLine(frame.TrimEnd());
        }
        return sb.ToString();
    }

    /// <summary>The part of the gap no section accounts for: layout, rendering, bindings, or unmeasured work.</summary>
    public double Unaccounted => Math.Max(0, Ms - Sections.Where(s => s.Top).Sum(s => s.Ms));

    /// <summary>One line for stalls.log: "00:31:02.114 stall 1834 ms: Work on 1650, Work on > Agents.Start 300 · 184 ms in none".</summary>
    public string Line()
    {
        var sb = new StringBuilder($"{At:yyyy-MM-dd HH:mm:ss.fff} stall {Ms:0} ms");
        var shown = Sections.Take(12).ToList();
        if (shown.Count > 0) sb.Append(": ").Append(string.Join(", ", shown.Select(s => s.Count > 1 ? $"{s.Name} {s.Ms:0} (x{s.Count})" : $"{s.Name} {s.Ms:0}")));
        if (Sections.Count > shown.Count) sb.Append(CultureInfo.InvariantCulture, $", +{Sections.Count - shown.Count} more");
        sb.Append(CultureInfo.InvariantCulture, $" · {Unaccounted:0} ms in no section");
        if (GcMs >= 1) sb.Append(CultureInfo.InvariantCulture, $" · GC paused {GcMs:0} ms");
        return sb.ToString();
    }
}
