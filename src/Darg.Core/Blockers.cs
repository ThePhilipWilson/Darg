using System.Text.RegularExpressions;

namespace Darg.Core.Boards;

public sealed record BlockerState(string Id, BoardCard? Card, bool Cleared, bool Cycle, string? Reason = null, string? Until = null)
{
    public bool IsWait => Reason is not null;
    public bool Found => Card is not null || IsWait;
    public bool Shows => !Cleared || Cycle || !Found;
    public bool IsWarning => !Found || Cycle;
    public string Chip => IsWait ? CardWait.Chip(Reason!) : !Found ? $"{Id}: no such card" : Cycle ? $"{Id}: a cycle" : $"waits on {Id}";
    public string Tip => IsWait ? Text : "Blocked by " + Text;
    public string Short => IsWait ? CardWait.Chip(Reason!, 40) : Id;
    public string Text => IsWait ? CardWait.Text(Reason!, Until)
        : Card is not { } c ? $"{Id}: no board of this project has it"
        : $"{Id}: {c.Card.Title} ({c.Column}{(c.Board.Length > 0 ? " on " + c.Board : "")})"
          + (Cycle ? ", and it waits on this card too: a cycle" : Cleared ? ", cleared" : "");
}

public static class Blockers
{
    public const string Field = "Blocked by";

    static readonly Regex IdPattern = new(@"\b([A-Za-z][A-Za-z0-9]*-\d+)\b");

    public static IReadOnlyList<string> ParseIds(string? value)
    {
        if (string.IsNullOrWhiteSpace(value)) return [];
        var ids = new List<string>();
        foreach (Match m in IdPattern.Matches(value))
        {
            var id = m.Groups[1].Value.ToUpperInvariant();
            if (!ids.Contains(id)) ids.Add(id);
        }
        return ids;
    }

    public static string Format(IEnumerable<string> ids) => string.Join(", ", ParseIds(string.Join(",", ids)));

    public static bool IsCleared(BoardCard c) => c.InQa || c.Done;

    public static Dictionary<string, BoardCard> Index(IEnumerable<BoardCard> cards)
    {
        var index = new Dictionary<string, BoardCard>(StringComparer.OrdinalIgnoreCase);
        foreach (var c in cards) index.TryAdd(c.Card.Id, c);
        return index;
    }

    public static IReadOnlyList<BlockerState> Of(Card card, IReadOnlyDictionary<string, BoardCard> index)
    {
        if (!card.HasBlockers) return [];
        var states = new List<BlockerState>();
        if (card.Blocked is { } reason) states.Add(new BlockerState("", null, false, false, reason, card.BlockedUntil));
        states.AddRange(card.BlockedBy.Select(id =>
        {
            var found = index.GetValueOrDefault(id);
            return new BlockerState(id, found, found is not null && IsCleared(found), Reaches(id, card.Id, index));
        }));
        return states;
    }

    public static IReadOnlyList<BlockerState> Open(Card card, IReadOnlyDictionary<string, BoardCard> index) =>
        Of(card, index).Where(b => b.Found && !b.Cleared).ToList();

    public static IReadOnlyList<BoardCard> Blocks(string id, IEnumerable<BoardCard> cards) =>
        cards.Where(c => !c.Card.Id.Equals(id, StringComparison.OrdinalIgnoreCase)
                         && c.Card.BlockedBy.Contains(id, StringComparer.OrdinalIgnoreCase))
            .DistinctBy(c => c.Card.Id, StringComparer.OrdinalIgnoreCase).ToList();

    public static bool Reaches(string from, string target, IReadOnlyDictionary<string, BoardCard> index)
    {
        var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        var todo = new Stack<string>();
        todo.Push(from);
        while (todo.Count > 0)
        {
            var id = todo.Pop();
            if (id.Equals(target, StringComparison.OrdinalIgnoreCase)) return true;
            if (!seen.Add(id) || index.GetValueOrDefault(id) is not { } c) continue;
            foreach (var next in c.Card.BlockedBy) todo.Push(next);
        }
        return false;
    }

    public static bool InCycle(Card card, IReadOnlyDictionary<string, BoardCard> index) =>
        card.BlockedBy.Any(id => Reaches(id, card.Id, index));
}
