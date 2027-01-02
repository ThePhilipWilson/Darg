using System.Globalization;
using System.Diagnostics;
using System.Text;

namespace Darg.Core.Platform;

public sealed class StallWatch
{
    public static StallWatch Shared { get; } = new();

    public TimeSpan Threshold { get; set; } = TimeSpan.FromMilliseconds(200);
    public TimeSpan Interval { get; init; } = TimeSpan.FromMilliseconds(50);
    public string? LogFile { get; set; }

    public IFileStore? Files { get; set; }
    public TimeProvider Clock { get; init; } = TimeProvider.System;
    long Now() => Clock.GetTimestamp();
    public Func<TimeSpan> GcPauses { get; init; } = GC.GetTotalPauseDuration;

    public Func<string?>? Sampler { get; set; }
    public TimeSpan SampleAfter { get; set; } = TimeSpan.FromSeconds(1);
    public TimeSpan SampleEvery { get; set; } = TimeSpan.FromSeconds(2);
    public int MaxSamples { get; set; } = 5;
    public Func<string?>? Machine { get; set; }
    public TimeSpan WatchdogHeld { get; set; } = TimeSpan.FromSeconds(1);
    public TimeSpan WatchEvery { get; set; } = TimeSpan.FromMilliseconds(250);
    public TimeSpan MachineWait { get; set; } = TimeSpan.FromSeconds(10);

    readonly object _lock = new();
    readonly Dictionary<string, Timed> _done = [];
    readonly Dictionary<string, Timed> _tally = [];
    readonly List<(double At, string Stack, double Took)> _samples = [];
    long _sampledFor = -1;
    int _sampledCount;
    long _watchedAt;
    double _watchGapMs;
    long _askingFor = -1;
    double _askedAtMs;
    long _askedAt;
    long _gaveNoneFor = -1;
    Task<string?>? _machine;
    double _machineAtMs;
    readonly Dictionary<long, DateTime> _logged = [];
    readonly List<Stall> _recent = [];
    long _last;
    bool _beating;
    TimeSpan _gcAtLast;
    [ThreadStatic] static List<string>? _open;

    public IReadOnlyList<Stall> Recent { get { lock (_lock) return _recent.ToList(); } }

    public Scope Section(string name)
    {
        var open = _open ??= [];
        open.Add(name);
        return new Scope(this, string.Join(" > ", open), open.Count == 1, Now());
    }

    public Action<string>? SectionEnded { get; set; }

    public TimingLedger? Ledger { get; set; }

    public event Action<string, double>? SectionTimed;

    void Ended(string path, bool top, long started)
    {
        var open = _open;
        if (open is { Count: > 0 }) open.RemoveAt(open.Count - 1);
        SectionEnded?.Invoke(path);
        var ms = Ms(Now() - started);
        SectionTimed?.Invoke(path, ms);
        if (top) Ledger?.Record("ui " + path, ms);
        lock (_lock)
        {
            _done[path] = _done.TryGetValue(path, out var t) ? t with { Ms = t.Ms + ms, Count = t.Count + 1 } : new Timed(path, ms, top, 1);
            if (top) _tally[path] = _tally.TryGetValue(path, out var a) ? a with { Ms = a.Ms + ms, Count = a.Count + 1 } : new Timed(path, ms, true, 1);
        }
    }

    public void Count(string name)
    {
        lock (_lock) _tally[name] = _tally.TryGetValue(name, out var a) ? a with { Count = a.Count + 1 } : new Timed(name, 0, false, 1);
    }

    public IReadOnlyList<Timed> TakeTally()
    {
        lock (_lock)
        {
            var all = _tally.Values.OrderByDescending(t => t.Ms).ThenByDescending(t => t.Count).ToList();
            _tally.Clear();
            return all;
        }
    }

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
            if (_watchedAt != 0) _watchGapMs = Math.Max(_watchGapMs, Ms(start - Math.Max(_watchedAt, last)));
            if (_sampledCount >= MaxSamples || held < SampleAfter.TotalMilliseconds + _sampledCount * SampleEvery.TotalMilliseconds)
            {
                _watchedAt = start;
                return;
            }
            count = ++_sampledCount;
            _askingFor = last; _askedAtMs = held; _askedAt = start;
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
            if (Interlocked.Read(ref _last) == last) _samples.Add((askedAt, stack, took));
            else if (_logged.TryGetValue(last, out var at)) endedAt = at;
        }
        if (endedAt is { } ended)
            Write(LateStack(ended, askedAt, took, stack));
    }

    public static string LateStack(DateTime stallLogged, double askedAtMs, double tookMs, string stack)
    {
        var sb = new StringBuilder();
        sb.Append(CultureInfo.InvariantCulture, $"    late stack for the stall logged at {stallLogged:yyyy-MM-dd HH:mm:ss.fff}: UI thread at {askedAtMs / 1000:0.0} s, the snapshot took {tookMs / 1000:0.0} s:").AppendLine();
        foreach (var frame in stack.Split('\n', StringSplitOptions.RemoveEmptyEntries)) sb.Append("      ").AppendLine(frame.TrimEnd());
        return sb.ToString();
    }

    public Stall? Beat()
    {
        var now = Now();
        List<Timed> sections;
        List<(double At, string Stack, double Took)> samples;
        string? noStack = null;
        Task<string?>? machine = null;
        double machineAt = 0;
        var gcNow = GcPauses();
        var at = Clock.GetLocalNow().DateTime;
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

    readonly Queue<(string? Text, Stall? Stall)> _writes = new();
    Task _writer = Task.CompletedTask;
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
                if (stall.Machine is null && stall.MachinePending is { } pending)
                {
                    try { if (pending.Wait(MachineWait)) stall = stall with { Machine = pending.Result }; } catch (Exception swallowed) when (swallowed is System.AggregateException or System.OperationCanceledException) { }
                }
                else if (stall.Machine is null && stall.NoStack is not null && Machine is { } machine)
                {
                    try { stall = stall with { Machine = machine(), MachineAtEnd = true }; } catch (Exception swallowed) { System.Diagnostics.Trace.WriteLine($"Stalls: {swallowed.Message}"); }
                }
                next = (null, stall);
            }
            try
            {
                if (next.Stall is { } done) text = done.Line() + Environment.NewLine + done.Detail();
                if (LogFile is not { } file || Files is not { } files || text is null) continue;
                LogKeep.Append(files, file, text);
            }
            catch (Exception swallowed) { System.Diagnostics.Trace.WriteLine($"Stalls: {swallowed.Message}"); }
        }
        WriterDone?.Invoke();
    }

    internal Action? WriterDone { get; set; }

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

public sealed record Timed(string Name, double Ms, bool Top, int Count = 1);

public sealed record StackSample(IReadOnlyList<double> At, string Stack)
{
    public double TookMs { get; init; }
}

public sealed record Stall(DateTime At, double Ms, IReadOnlyList<Timed> Sections)
{
    public double GcMs { get; init; }

    public IReadOnlyList<StackSample> Stacks { get; init; } = [];

    public string? NoStack { get; init; }

    public string? Machine { get; init; }
    public double MachineAtMs { get; init; }
    public bool MachineAtEnd { get; init; }
    internal Task<string?>? MachinePending { get; init; }

    public string Detail()
    {
        var sb = new StringBuilder();
        if (Machine is not null)
        {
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

    public double Unaccounted => Math.Max(0, Ms - Sections.Where(s => s.Top).Sum(s => s.Ms));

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
