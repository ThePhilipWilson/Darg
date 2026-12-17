namespace Darg.Core.Boards;

public sealed class ColumnWatch
{
    HashSet<string>? _seen, _attention, _qa, _done;
    string? _folder;

    public sealed record Moves(IReadOnlyList<Card> Attention, IReadOnlyList<Card> Qa, IReadOnlyList<Card> Done);

    public Moves Read(string folder, Board board) => Read(folder, board.Columns, board.AllCards.ToList());

    public Moves Read(string folder, IReadOnlyList<Column> columns, IReadOnlyList<Card> cards)
    {
        HashSet<string> In(params string?[] places) =>
            cards.Where(c => places.Contains(BoardStore.PlaceOf(c.Status, columns))).Select(c => c.Id).ToHashSet();
        string? Place(string? column) => column is null ? null : BoardStore.PlaceOf(column, columns);
        var attention = In(Place(AttentionColumn.Find(columns)));
        var qa = In(Place(BoardColumns.Qa(columns)));
        var done = In(Place(columns.LastOrDefault()?.Name), Board.Completed);
        var known = _seen is not null && _folder == folder;
        var before = (_seen, _attention, _qa, _done);
        (_seen, _attention, _qa, _done, _folder) = (cards.Select(c => c.Id).ToHashSet(), attention, qa, done, folder);
        if (!known) return new([], [], []);
        foreach (var c in cards)
            if (!before._seen!.Contains(c.Id) && CardRenumber.OldIdOf(c.Id) is { } old && before._seen.Contains(old))
                foreach (var set in new[] { before._seen, before._attention!, before._qa!, before._done! })
                    if (set.Contains(old)) set.Add(c.Id);
        var a = cards.Where(c => attention.Contains(c.Id) && !before._attention!.Contains(c.Id)).ToList();
        var moved = cards.Where(c => before._seen!.Contains(c.Id)).ToList();
        var q = moved.Where(c => qa.Contains(c.Id) && !before._qa!.Contains(c.Id)).ToList();
        var d = moved.Where(c => done.Contains(c.Id) && !before._done!.Contains(c.Id)).ToList();
        return new(a, q, d);
    }
}

public static class ReportFlow
{
    static readonly TimeSpan QaWithin = TimeSpan.FromMinutes(2), DoneWithin = TimeSpan.FromMinutes(10);

    public static string? EnteredQa(IFileStore files, string reports, Card card, string cardFile, string repo, DateTime now, string? agentPurpose) =>
        agentPurpose is not null ? null : DecisionReport.Write(files, reports, card, cardFile, repo, now, QaWithin);

    public static string? EnteredAttention(IFileStore files, string reports, Card card, string cardFile, string repo, DateTime now) =>
        DecisionReport.Write(files, reports, card, cardFile, repo, now, QaWithin);

    public static (List<AgentReport> Archived, string? Done) EnteredDone(IFileStore files, string reports, Card card, string cardFile, string repo, DateTime now, string? agentPurpose, string? docs = null)
    {
        var archived = DecisionReport.Archive(files, reports, card.Id);
        if (agentPurpose is not null && agentPurpose != AgentPurposes.Qa) return (archived, null);
        return (archived, DecisionReport.WriteDone(files, reports, card, cardFile, repo, now, archived, DoneWithin, docs));
    }
}
