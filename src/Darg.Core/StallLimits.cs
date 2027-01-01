using System.Globalization;
using System.Text.RegularExpressions;

namespace Darg.Core.Agents;

public sealed record StallLimit(string Kind, TimeSpan Limit, TimeSpan? P90, int Steps)
{
    public string Reason => P90 is { } p
        ? $"{Kind} agents usually take {StallLimits.Span(p)} between steps (90th percentile of {Steps} in agents.log); the limit is {StallLimits.Span(Limit)}"
        : $"too few {Kind} steps in agents.log to measure ({Steps}); the limit is the {StallLimits.Span(Limit)} minimum";
}

public sealed partial class StallLimits(IFileStore files, string logFile, TimeProvider clock)
{
    public static TimeSpan Floor { get; set; } = TimeSpan.FromMinutes(10);
    public static double Times { get; set; } = 3;
    public static int MinSteps { get; set; } = 20;
    public static TimeSpan Refresh { get; set; } = TimeSpan.FromMinutes(30);

    readonly object _gate = new();
    Dictionary<string, (TimeSpan P90, int Steps)>? _measured;
    DateTimeOffset _measuredAt;
    bool _measuring;

    public StallLimit? For(string kind)
    {
        Dictionary<string, (TimeSpan P90, int Steps)>? known;
        lock (_gate)
        {
            var stale = _measured is null || clock.GetUtcNow() - _measuredAt >= Refresh;
            if (stale && !_measuring)
            {
                _measuring = true;
                _ = Task.Run(Measure);
            }
            known = _measured;
        }
        return known is null ? null : Limit(kind, known);
    }

    void Measure()
    {
        Dictionary<string, (TimeSpan, int)> result;
        try { result = files.Exists(logFile) ? Gaps(files.ReadAllLines(logFile)) : []; }
        catch (Exception e) { System.Diagnostics.Trace.WriteLine($"StallLimits: {e.Message}"); result = []; }
        lock (_gate) { _measured = result; _measuredAt = clock.GetUtcNow(); _measuring = false; }
    }

    public static StallLimit Limit(string kind, IReadOnlyDictionary<string, (TimeSpan P90, int Steps)> measured)
    {
        if (measured.TryGetValue(kind, out var m) && m.Steps >= MinSteps)
            return new StallLimit(kind, Max(TimeSpan.FromTicks((long)(m.P90.Ticks * Times)), Floor), m.P90, m.Steps);
        return new StallLimit(kind, Floor, null, measured.TryGetValue(kind, out var few) ? few.Steps : 0);
    }

    static TimeSpan Max(TimeSpan a, TimeSpan b) => a > b ? a : b;

    [GeneratedRegex(@"^(?<at>\d{4}-\d\d-\d\d \d\d:\d\d:\d\d\.\d{3}) (?<id>\S+) \+[\d.,]+ s(?: turn (?<turn>\d+) \+[\d.,]+ s)? · (?<what>.*)$")]
    private static partial Regex Line();

    public static Dictionary<string, (TimeSpan P90, int Steps)> Gaps(IEnumerable<string> lines)
    {
        var kindOf = new Dictionary<string, string>();
        var last = new Dictionary<string, (DateTime At, string Turn)>();
        var gaps = new List<(string Id, TimeSpan Gap)>();
        foreach (var text in lines)
        {
            var m = Line().Match(text);
            if (!m.Success || !DateTime.TryParseExact(m.Groups["at"].Value, "yyyy-MM-dd HH:mm:ss.fff", CultureInfo.InvariantCulture, DateTimeStyles.None, out var at)) continue;
            var id = m.Groups["id"].Value;
            var what = m.Groups["what"].Value;
            if (what.StartsWith("agent ", StringComparison.Ordinal) && !m.Groups["turn"].Success) kindOf[id] = what["agent ".Length..].Trim();
            var turn = m.Groups["turn"].Success ? m.Groups["turn"].Value : "";
            if (turn.Length == 0) { last.Remove(id); continue; }
            if (last.TryGetValue(id, out var before) && before.Turn == turn && !what.StartsWith("turn end", StringComparison.Ordinal) && at >= before.At)
                gaps.Add((id, at - before.At));
            last[id] = (at, turn);
        }
        return gaps.Where(g => kindOf.ContainsKey(g.Id))
            .GroupBy(g => kindOf[g.Id])
            .ToDictionary(g => g.Key, g =>
            {
                var sorted = g.Select(x => x.Gap).Order().ToList();
                var rank = (int)Math.Ceiling(0.9 * sorted.Count) - 1;
                return (sorted[Math.Max(rank, 0)], sorted.Count);
            });
    }

    public static string Span(TimeSpan t) =>
        t.TotalMinutes >= 1 ? $"{Math.Round(t.TotalMinutes):0} min" : $"{Math.Max(1, Math.Round(t.TotalSeconds)):0} s";
}
