namespace Darg.Core.Boards;

public static class BlockedStart
{
    public static string Waits(IReadOnlyList<BlockerState> open) =>
        string.Join("; ", open.Where(b => !b.IsWait).Select(b => b.Card is { } c ? $"{b.Id}, {c.Column}" : b.Id));

    static BlockerState? WaitOf(IReadOnlyList<BlockerState> open) => open.FirstOrDefault(b => b.IsWait);

    public static string Question(IReadOnlyList<BlockerState> open) =>
        string.Join(" ", new[] { WaitOf(open) is { } w ? w.Text + "." : null,
            open.Any(b => !b.IsWait) ? $"Blocked by {Waits(open)}." : null }.OfType<string>()) + " Start anyway?";

    public static string Refusal(string cardId, IReadOnlyList<BlockerState> open)
    {
        var cards = open.Count(b => !b.IsWait);
        var parts = new List<string>();
        if (WaitOf(open) is { } w) parts.Add($"{cardId} is marked {w.Text[0..1].ToLowerInvariant()}{w.Text[1..]}: it waits until that is cleared (unblock).");
        if (cards > 0) parts.Add($"{cardId} is blocked by {Waits(open)}: it waits until {(cards == 1 ? "that is" : "those are")} in QA or done.");
        return string.Join(" ", parts) + " Send force: true to start it anyway.";
    }

    public static string LeftOut(IReadOnlyList<(string Id, IReadOnlyList<BlockerState> Open)> blocked) =>
        blocked.Count == 0 ? ""
            : $"left out {blocked.Count} blocked: " + string.Join(", ", blocked.Select(b =>
                $"{b.Id} ({string.Join(", ", new[] { b.Open.FirstOrDefault(o => o.IsWait)?.Short, b.Open.Any(o => !o.IsWait) ? "waits on " + string.Join(", ", b.Open.Where(o => !o.IsWait).Select(o => o.Id)) : null }.OfType<string>())})"));

    public static IReadOnlyList<string> PromptLines(IReadOnlyList<BlockerState> blockers, Func<string, string?> newestReport)
    {
        if (blockers.Count == 0) return [];
        var lines = new List<string>();
        if (blockers.FirstOrDefault(b => b.IsWait) is { } wait) lines.AddRange(CardWait.PromptLines(wait.Reason!, wait.Until));
        blockers = blockers.Where(b => !b.IsWait).ToList();
        if (blockers.Count == 0) return lines;
        lines.Add("This card is blocked by (its Blocked by line):");
        foreach (var b in blockers)
        {
            if (b.Card is not { } c) { lines.Add($"- {b.Id}: no board of this project has it."); continue; }
            var state = b.Cleared ? "cleared" : "not finished yet";
            var report = newestReport(b.Id) is { } file ? $" Its newest report: {file}" : " It has no report yet.";
            lines.Add($"- {b.Id}: {c.Card.Title} ({c.Column}, {state}).{report}");
        }
        lines.Add(blockers.Any(b => b.Found && !b.Cleared)
            ? "Read their reports and build on their work. One is not finished yet: it was started anyway, so check what of it has landed before relying on it, and say in your report what you had to assume."
            : "Read their reports and build on their work rather than redoing or guessing at it.");
        return lines;
    }
}
