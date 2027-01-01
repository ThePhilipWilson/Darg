namespace Darg.Core.Agents;

public sealed class AwayRecap
{
    public enum Kind { Finished, NeedsYou, Failed }

    public sealed record Item(string ProjectId, string Project, Kind Kind, string Agent, DateTime At);

    public const string Heading = "since you were gone";

    public static TimeSpan AwayAfter { get; set; } = TimeSpan.FromMinutes(5);

    readonly List<Item> _items = [];

    public int Count { get { lock (_items) return _items.Count; } }

    public void Add(Item item) { lock (_items) _items.Add(item); }

    public static Kind KindOf(string what) =>
        what == "has a question" || what == "needs your decision" || what == "has gone quiet" || what.StartsWith("wants to use ", StringComparison.Ordinal) ? Kind.NeedsYou
        : what.Contains("error", StringComparison.OrdinalIgnoreCase) ? Kind.Failed
        : Kind.Finished;

    public static bool IsRoutine(string what) => KindOf(what) == Kind.Finished;

    public IReadOnlyList<Item> Take()
    {
        lock (_items) { var all = _items.ToArray(); _items.Clear(); return all; }
    }

    public static IReadOnlyList<(string ProjectId, string Project, string Counts, string Line)> Lines(IEnumerable<Item> items) =>
        items.GroupBy(i => i.ProjectId).Select(g =>
        {
            var parts = new List<string>();
            var finished = g.Count(i => i.Kind == Kind.Finished);
            var needs = g.Count(i => i.Kind == Kind.NeedsYou);
            var failed = g.Count(i => i.Kind == Kind.Failed);
            if (needs > 0) parts.Add($"{needs} {(needs == 1 ? "needs" : "need")} you");
            if (failed > 0) parts.Add($"{failed} failed");
            if (finished > 0) parts.Add($"{finished} finished");
            var name = g.First().Project;
            var counts = string.Join(", ", parts);
            return (g.Key, name, counts, $"{name}: {counts}");
        }).ToList();
}
