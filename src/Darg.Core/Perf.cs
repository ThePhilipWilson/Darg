using System.Globalization;
using System.Diagnostics;
using System.Text;

namespace Darg.Core.Platform;

public sealed class PerfLog(StallWatch watch)
{
    public static PerfLog Shared { get; } = new(StallWatch.Shared);

    public string? LogFile { get; set; }

    public IFileStore? Files { get; set; }

    Reading? _last;

    public Func<Reading> Read { get; init; } = Reading.Now;

    public string? Tick()
    {
        var now = Read();
        var tally = watch.TakeTally();
        var stalls = watch.Recent;
        var fresh = _last is { } l ? stalls.Where(s => s.At > l.At).ToList() : [];
        var last = _last;
        _last = now;
        if (last is null) return null;
        var line = Line(last, now, tally, fresh);
        if (LogFile is { } file && Files is { } files)
            try
            {
                LogKeep.Append(files, file, line + Environment.NewLine);
            }
            catch (Exception e) when (e is IOException or UnauthorizedAccessException) { }
        return line;
    }

    public static string Line(Reading a, Reading b, IReadOnlyList<Timed> tally, IReadOnlyList<Stall> stalls)
    {
        var secs = Math.Max(0.001, (b.At - a.At).TotalSeconds);
        var sb = new StringBuilder($"{b.At:yyyy-MM-dd HH:mm:ss} perf {secs:0} s");
        sb.Append(CultureInfo.InvariantCulture, $" · CPU {(b.Cpu - a.Cpu).TotalSeconds / secs:0.00} cores");
        sb.Append(CultureInfo.InvariantCulture, $" · {b.WorkingSet / 1048576} MB working set, {b.GcHeap / 1048576} MB GC heap, {b.Gen2 - a.Gen2} gen2");
        sb.Append(CultureInfo.InvariantCulture, $" · GC paused {(b.GcPaused - a.GcPaused).TotalMilliseconds:0} ms");
        sb.Append(CultureInfo.InvariantCulture, $" · pool {b.Threads} threads, {b.Queued} queued");
        sb.Append(stalls.Count == 0 ? " · UI never held" : $" · UI held {stalls.Sum(s => s.Ms) / 1000:0.0} s in {stalls.Count} stalls");
        var shown = tally.Take(15).ToList();
        if (shown.Count > 0)
            sb.Append(" · ").Append(string.Join(", ", shown.Select(t => t.Ms >= 1 ? $"{t.Name} {t.Ms:0} ms (x{t.Count})" : $"{t.Name} (x{t.Count})")));
        if (tally.Count > shown.Count) sb.Append(CultureInfo.InvariantCulture, $", +{tally.Count - shown.Count} more");
        return sb.ToString();
    }
}

public sealed record Reading(DateTime At, TimeSpan Cpu, long WorkingSet, long GcHeap, int Gen2, TimeSpan GcPaused, int Threads, long Queued)
{
    public static Reading Now() => Now(TimeProvider.System);

    public static Reading Now(TimeProvider clock)
    {
        using var p = Process.GetCurrentProcess();
        return new Reading(clock.GetLocalNow().DateTime, p.TotalProcessorTime, p.WorkingSet64, GC.GetGCMemoryInfo().HeapSizeBytes,
            GC.CollectionCount(2), GC.GetTotalPauseDuration(), ThreadPool.ThreadCount, ThreadPool.PendingWorkItemCount);
    }
}
