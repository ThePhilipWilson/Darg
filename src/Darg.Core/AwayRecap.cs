namespace Darg.Core.Agents;

/// <summary>What happened while the person was away (WOR-0468): routine "finished" notices are held rather than toasted
/// one by one, and everything that happened (finished, needs you, failed) is told as one line per project when they come
/// back. Pure: the app feeds it and shows what it says.</summary>
public sealed class AwayRecap
{
    public enum Kind { Finished, NeedsYou, Failed }

    public sealed record Item(string ProjectId, string Project, Kind Kind, string Agent, DateTime At);

    public const string Heading = "since you were gone";

    /// <summary>How long the window has been in the background before routine finishes are held for the recap. A short
    /// look away still toasts as before.</summary>
    public static TimeSpan AwayAfter { get; set; } = TimeSpan.FromMinutes(5);

    readonly List<Item> _items = [];

    public int Count { get { lock (_items) return _items.Count; } }

    public void Add(Item item) { lock (_items) _items.Add(item); }

    /// <summary>The words a notification's "what" falls under: a question, permission ask or decision needs the person; an
    /// error is a failure; anything else (a turn that ended) is a finish.</summary>
    public static Kind KindOf(string what) =>
        what == "has a question" || what == "needs your decision" || what.StartsWith("wants to use ", StringComparison.Ordinal) ? Kind.NeedsYou
        : what.Contains("error", StringComparison.OrdinalIgnoreCase) ? Kind.Failed
        : Kind.Finished;

    /// <summary>A routine notice: one that need not interrupt (a finish).</summary>
    public static bool IsRoutine(string what) => KindOf(what) == Kind.Finished;

    /// <summary>Takes everything noted so far, leaving the recap empty.</summary>
    public IReadOnlyList<Item> Take()
    {
        lock (_items) { var all = _items.ToArray(); _items.Clear(); return all; }
    }

    /// <summary>One line per project, in the order each first appears: "Alpha: 8 finished, 1 needs you, 1 failed".</summary>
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
