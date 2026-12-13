namespace Darg.Core.Agents;

/// <summary>A saved agent as the list holds it, for <see cref="StoreFollow.Diff"/>: its id, whether it is live here (a
/// session open, at work, waiting to start, or set to carry on after a usage reset), the <see cref="AgentRecord.Updated"/>
/// it last read or wrote, and when it last asked to be saved (its own save may be newer than a read of the folder).</summary>
public sealed record ListedAgent(string Id, bool Live, DateTime Updated, DateTime SavedAt);

/// <summary>What a read of a store folder changes in the list: records to add, saved ones to load again, and ids to drop; and
/// (AGE-0006) agents live here whose record now names another machine, taken over there: their sessions here end.</summary>
public sealed record StoreChanges(IReadOnlyList<AgentRecord> Added, IReadOnlyList<AgentRecord> Changed, IReadOnlyList<string> Removed)
{
    public IReadOnlyList<AgentRecord> TakenOver { get; init; } = [];
    public bool None => Added.Count == 0 && Changed.Count == 0 && Removed.Count == 0 && TakenOver.Count == 0;
}

/// <summary>The Agents list and Fettle's chats follow their folders (AGE-0007): a record a pull brings in is listed, one
/// changed elsewhere that isn't live here is read again, one deleted that isn't live here leaves the list. A live one is
/// left alone either way: its next save writes what it holds, deleted file or not.</summary>
public static class StoreFollow
{
    /// <param name="onDisk">The folder as read (<see cref="AgentStore.List"/>, which counts saves still waiting to be written).</param>
    /// <param name="listed">The agents the list holds now.</param>
    /// <param name="readAt">When the read began: an agent saved or forgotten since may be newer than it, and is left as it is.</param>
    /// <param name="forgotten">Ids forgotten here, with when: one forgotten since the read began isn't added back from it.</param>
    /// <param name="here">This machine (AGE-0006): a live agent whose changed record names another is taken over, not left alone.</param>
    public static StoreChanges Diff(IEnumerable<AgentRecord> onDisk, IEnumerable<ListedAgent> listed, DateTime readAt,
        IReadOnlyDictionary<string, DateTime>? forgotten = null, MachineMark? here = null)
    {
        var disk = new Dictionary<string, AgentRecord>(StringComparer.Ordinal);
        foreach (var r in onDisk) disk.TryAdd(r.Id, r); // newest first: the first of an id stands
        var held = new Dictionary<string, ListedAgent>(StringComparer.Ordinal);
        foreach (var a in listed) held.TryAdd(a.Id, a);

        List<AgentRecord> added = [], changed = [], takenOver = [];
        List<string> removed = [];
        foreach (var (id, r) in disk)
        {
            if (held.TryGetValue(id, out var a))
            {
                if (a.SavedAt >= readAt || Same(a.Updated, r.Updated)) continue; // its own save, or one newer than the read
                if (!a.Live) changed.Add(r);
                else if (here is not null && !Machines.IsThis(r.Machine, here)) takenOver.Add(r);
            }
            else if (!(forgotten is not null && forgotten.TryGetValue(id, out var at) && at >= readAt)) added.Add(r);
        }
        foreach (var (id, a) in held)
            if (!disk.ContainsKey(id) && !a.Live && a.SavedAt < readAt) removed.Add(id);
        return new(added, changed, removed) { TakenOver = takenOver };
    }

    /// <summary>The same save: a DateTime read back from JSON may come back in another kind than it was written.</summary>
    static bool Same(DateTime a, DateTime b) => a.ToUniversalTime() == b.ToUniversalTime();
}
