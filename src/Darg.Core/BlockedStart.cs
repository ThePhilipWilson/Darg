namespace Darg.Core.Boards;

/// <summary>Blocked cards don't start by themselves (WOR-0173, Philip's pick on 2026-11-20: hold until done): ▶ Work All
/// and ▶ Work on N leave out a card with an open blocker (<see cref="Blockers.Open"/>) and say so, Work on one blocked card
/// asks first, and the API's <c>work-on</c> / <c>work-all</c> refuse one unless told <c>force</c>. A card agent's prompt
/// names its blockers with their columns and newest reports, so it builds on their work rather than guessing at it.</summary>
public static class BlockedStart
{
    /// <summary>"WOR-0172, In Progress" for each open blocker, joined: what the card waits on, and where that is.</summary>
    public static string Waits(IReadOnlyList<BlockerState> open) =>
        string.Join("; ", open.Where(b => !b.IsWait).Select(b => b.Card is { } c ? $"{b.Id}, {c.Column}" : b.Id));

    /// <summary>The card's Blocked reason among its open blockers (WOR-0248), or null.</summary>
    static BlockerState? WaitOf(IReadOnlyList<BlockerState> open) => open.FirstOrDefault(b => b.IsWait);

    /// <summary>The inline question before Work on starts a blocked card: "Blocked by AND-0003, In Progress. Start anyway?",
    /// or "Blocked: waits on a release. Start anyway?" for a card marked blocked.</summary>
    public static string Question(IReadOnlyList<BlockerState> open) =>
        string.Join(" ", new[] { WaitOf(open) is { } w ? w.Text + "." : null,
            open.Any(b => !b.IsWait) ? $"Blocked by {Waits(open)}." : null }.OfType<string>()) + " Start anyway?";

    /// <summary>The API's refusal: names the card, its open blockers and the way past.</summary>
    public static string Refusal(string cardId, IReadOnlyList<BlockerState> open)
    {
        var cards = open.Count(b => !b.IsWait);
        var parts = new List<string>();
        if (WaitOf(open) is { } w) parts.Add($"{cardId} is marked {w.Text[0..1].ToLowerInvariant()}{w.Text[1..]}: it waits until that is cleared (unblock).");
        if (cards > 0) parts.Add($"{cardId} is blocked by {Waits(open)}: it waits until {(cards == 1 ? "that is" : "those are")} in QA or done.");
        return string.Join(" ", parts) + " Send force: true to start it anyway.";
    }

    /// <summary>What the status line says about cards left out for their blockers: "left out 2 blocked: WOR-0173 (waits on
    /// WOR-0172), WOR-0175 (waits on WOR-0174)". Empty when none were.</summary>
    public static string LeftOut(IReadOnlyList<(string Id, IReadOnlyList<BlockerState> Open)> blocked) =>
        blocked.Count == 0 ? ""
            : $"left out {blocked.Count} blocked: " + string.Join(", ", blocked.Select(b =>
                $"{b.Id} ({string.Join(", ", new[] { b.Open.FirstOrDefault(o => o.IsWait)?.Short, b.Open.Any(o => !o.IsWait) ? "waits on " + string.Join(", ", b.Open.Where(o => !o.IsWait).Select(o => o.Id)) : null }.OfType<string>())})"));

    /// <summary>The lines a card agent's prompt carries about its blockers, open or cleared: each one's title, column and the
    /// path of its newest report (<paramref name="newestReport"/>, null when it has none), so the agent starts from what they
    /// did. Empty when the card waits on nothing. An id no board has is said to be missing rather than left out.</summary>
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
