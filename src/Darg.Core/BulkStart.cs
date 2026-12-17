namespace Darg.Core.Boards;

public static class BulkStart
{
    public const int AskAbove = 3;

    public enum Kind { None, Work, Qa, Improve }

    public static Column? Working(IReadOnlyList<Column> columns) =>
        columns.FirstOrDefault(c => c.Name.Equals("In Progress", StringComparison.OrdinalIgnoreCase)) ?? columns.FirstOrDefault();

    public static IReadOnlyList<string> WorkLists(IReadOnlyList<Column> columns)
    {
        var lists = new List<string>();
        if (columns.Count > 1) lists.Add(columns[0].Id);
        if (Working(columns) is { } w) lists.Add(w.Id);
        return lists.Distinct().Where(id => !IsDone(id, columns)).ToList();
    }

    public static IReadOnlyList<string> Sources(string listId, IReadOnlyList<Column> columns) => For(listId, columns) switch
    {
        Kind.Work when Working(columns)?.Id == listId => [.. WorkLists(columns), Board.Backlog],
        Kind.Work => WorkLists(columns),
        Kind.Qa => [listId],
        Kind.Improve => [Board.Backlog],
        _ => [],
    };

    public static string? ButtonList(Kind kind, IReadOnlyList<Column> columns) => kind switch
    {
        Kind.Work => Working(columns) is { } w && For(w.Id, columns) == Kind.Work ? w.Id : null,
        Kind.Qa => QaList(columns),
        Kind.Improve => Board.Backlog,
        _ => null,
    };

    public static string? QaList(IReadOnlyList<Column> columns) =>
        BoardColumns.Qa(columns) is { } name ? BoardStore.PlaceOf(name, columns) : null;

    public static Kind For(string listId, IReadOnlyList<Column> columns) =>
        listId == Board.Backlog ? Kind.Improve : WorkLists(columns).Contains(listId) ? Kind.Work : QaList(columns) == listId ? Kind.Qa : Kind.None;

    static bool IsDone(string id, IReadOnlyList<Column> columns) => columns.Count > 0 && columns[^1].Id == id;

    public static string Label(Kind kind, int count, int blocked = 0, int busy = 0) =>
        kind == Kind.Qa ? busy > 0 ? $"🧪 QA Run All ({count}, {busy} busy)" : $"🧪 QA Run All ({count})" : kind == Kind.Improve ? $"✦ Improve All ({count})" : blocked > 0 ? $"▶ Work All ({count}, {blocked} blocked)" : $"▶ Work All ({count})";

    public static bool NeedsAsking(int count) => count > AskAbove;

    public static string Question(Kind kind, int count) =>
        kind == Kind.Qa ? $"Start {count} QA agents, one per card?" : kind == Kind.Improve ? $"Start {count} improve agents, one per card?" : $"Start {count} agents, one per card?";

    public static string? Busy(bool live, bool working, bool background, bool needsYou, bool pending) =>
        working ? "its agent is working"
        : background ? "its agent is waiting on a background task"
        : needsYou ? "its agent is waiting on you"
        : pending ? "its agent is waiting to start"
        : live ? "its agent is still on it"
        : null;

    public static string LeftOutBusy(IReadOnlyList<(string Id, string Why)> busy) =>
        "left out " + string.Join(", ", busy.Select(b => $"{b.Id} ({b.Why})"));

    public static string Summary(Kind kind, IReadOnlyList<string> started, IReadOnlyList<(string Id, string Why)> failed,
        IReadOnlyList<(string Id, IReadOnlyList<BlockerState> Open)>? blocked = null, IReadOnlyList<(string Id, string Why)>? busy = null)
    {
        var what = kind == Kind.Qa ? "QA" : kind == Kind.Improve ? "improve" : "work";
        var said = started.Count switch
        {
            0 => $"Started no {what} agents",
            1 => $"Started {what} on {started[0]}",
            _ => $"Started {what} on {started.Count} cards: {string.Join(", ", started)}",
        };
        if (failed.Count > 0) said += $"; couldn't start {string.Join("; ", failed.Select(f => $"{f.Id} ({f.Why})"))}";
        if (blocked is { Count: > 0 }) said += "; " + BlockedStart.LeftOut(blocked);
        if (busy is { Count: > 0 }) said += "; " + LeftOutBusy(busy);
        return said;
    }
}
