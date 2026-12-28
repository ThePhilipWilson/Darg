using System.Globalization;
using System.Text;
using System.Text.Json.Nodes;

namespace Darg.Core.Platform;

public sealed class TimingLedger(TimeProvider? clock = null)
{
    public static TimingLedger Shared { get; } = new();

    public const int Keep = 256;

    readonly TimeProvider _clock = clock ?? TimeProvider.System;
    readonly object _lock = new();
    readonly Dictionary<string, Area> _areas = new(StringComparer.Ordinal);

    sealed class Area
    {
        public long Count;
        public double Total, Worst;
        public readonly double[] Recent = new double[Keep];
    }

    public void Record(string area, double ms)
    {
        if (string.IsNullOrWhiteSpace(area) || double.IsNaN(ms) || ms < 0) return;
        lock (_lock)
        {
            if (!_areas.TryGetValue(area, out var a)) _areas[area] = a = new Area();
            a.Recent[a.Count % Keep] = ms;
            a.Count++;
            a.Total += ms;
            if (ms > a.Worst) a.Worst = ms;
        }
    }

    public void Record(string area, TimeSpan took) => Record(area, took.TotalMilliseconds);

    public Scope Time(string area) => new(this, area, _clock.GetTimestamp());

    public readonly struct Scope(TimingLedger ledger, string area, long started) : IDisposable
    {
        public void Dispose() => ledger.Record(area, ledger._clock.GetElapsedTime(started));
    }

    public IReadOnlyList<AreaTiming> Summary()
    {
        lock (_lock)
        {
            return [.. _areas.Select(kv =>
            {
                var a = kv.Value;
                var n = (int)Math.Min(a.Count, Keep);
                var sorted = a.Recent.Take(n).Order().ToArray();
                var median = n == 0 ? 0 : n % 2 == 1 ? sorted[n / 2] : (sorted[n / 2 - 1] + sorted[n / 2]) / 2;
                return new AreaTiming(kv.Key, a.Count, median, a.Worst, a.Total);
            }).OrderByDescending(t => t.TotalMs).ThenBy(t => t.Area, StringComparer.Ordinal)];
        }
    }

    public void Clear() { lock (_lock) _areas.Clear(); }

    public string Report(int slowest = 3)
    {
        var all = Summary();
        if (all.Count == 0) return "Nothing timed yet.";
        var sb = new StringBuilder();
        sb.Append("Slowest by time taken in total: ")
          .AppendLine(string.Join(", ", all.Take(slowest).Select(t => $"{t.Area} ({Fmt(t.TotalMs)} over {t.Count})")));
        sb.AppendLine(Fmt("area", "count", "median", "worst", "total"));
        foreach (var t in all) sb.AppendLine(Fmt(t.Area, t.Count.ToString(CultureInfo.InvariantCulture), Fmt(t.MedianMs), Fmt(t.WorstMs), Fmt(t.TotalMs)));
        return sb.ToString();
    }

    public JsonObject ToJson(int slowest = 3)
    {
        var all = Summary();
        return new JsonObject
        {
            ["slowest"] = new JsonArray([.. all.Take(slowest).Select(t => (JsonNode?)t.Area)]),
            ["areas"] = new JsonArray([.. all.Select(t => (JsonNode?)new JsonObject
            {
                ["area"] = t.Area, ["count"] = t.Count, ["medianMs"] = Math.Round(t.MedianMs, 1),
                ["worstMs"] = Math.Round(t.WorstMs, 1), ["totalMs"] = Math.Round(t.TotalMs, 1),
            })]),
        };
    }

    static string Fmt(string a, string b, string c, string d, string e) => $"{a,-40} {b,7} {c,10} {d,10} {e,10}";

    static string Fmt(double ms) => ms >= 1000 ? $"{ms / 1000:0.0} s" : $"{ms:0} ms";
}

public sealed record AreaTiming(string Area, long Count, double MedianMs, double WorstMs, double TotalMs);
