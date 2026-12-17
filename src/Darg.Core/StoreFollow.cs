namespace Darg.Core.Agents;

public sealed record ListedAgent(string Id, bool Live, DateTime Updated, DateTime SavedAt);

public sealed record StoreChanges(IReadOnlyList<AgentRecord> Added, IReadOnlyList<AgentRecord> Changed, IReadOnlyList<string> Removed)
{
    public IReadOnlyList<AgentRecord> TakenOver { get; init; } = [];
    public bool None => Added.Count == 0 && Changed.Count == 0 && Removed.Count == 0 && TakenOver.Count == 0;
}

public static class StoreFollow
{
    public static StoreChanges Diff(IEnumerable<AgentRecord> onDisk, IEnumerable<ListedAgent> listed, DateTime readAt,
        IReadOnlyDictionary<string, DateTime>? forgotten = null, MachineMark? here = null)
    {
        var disk = new Dictionary<string, AgentRecord>(StringComparer.Ordinal);
        foreach (var r in onDisk) disk.TryAdd(r.Id, r);
        var held = new Dictionary<string, ListedAgent>(StringComparer.Ordinal);
        foreach (var a in listed) held.TryAdd(a.Id, a);

        List<AgentRecord> added = [], changed = [], takenOver = [];
        List<string> removed = [];
        foreach (var (id, r) in disk)
        {
            if (held.TryGetValue(id, out var a))
            {
                if (a.SavedAt >= readAt || Same(a.Updated, r.Updated)) continue;
                if (!a.Live) changed.Add(r);
                else if (here is not null && !Machines.IsThis(r.Machine, here)) takenOver.Add(r);
            }
            else if (!(forgotten is not null && forgotten.TryGetValue(id, out var at) && at >= readAt)) added.Add(r);
        }
        foreach (var (id, a) in held)
            if (!disk.ContainsKey(id) && !a.Live && a.SavedAt < readAt) removed.Add(id);
        return new(added, changed, removed) { TakenOver = takenOver };
    }

    static bool Same(DateTime a, DateTime b) => a.ToUniversalTime() == b.ToUniversalTime();
}
