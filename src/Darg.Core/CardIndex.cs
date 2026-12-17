namespace Darg.Core.Boards;

public sealed record BoardCard(Card Card, string Board, string Column, string File, bool InQa, bool InAttention, bool Done);

public sealed record SameId(string Id, IReadOnlyList<BoardCard> Cards)
{
    public BoardCard Newest => Cards[^1];

    static bool Same(string a, string b) => string.Equals(Path.GetFullPath(a), Path.GetFullPath(b), StringComparison.OrdinalIgnoreCase);

    public bool IsNewest(string file) => Same(file, Newest.File);

    public IEnumerable<BoardCard> Others(string file) => Cards.Where(c => !Same(c.File, file));

    public static string Chip(BoardCard other, string? onBoard) =>
        string.Equals(other.Board, onBoard, StringComparison.OrdinalIgnoreCase)
            ? $"same id as \"{other.Card.Title}\""
            : $"same id as \"{other.Card.Title}\" on {other.Board}";

    public static string? Text(IReadOnlyList<SameId> all) => all.Count == 0 ? null
        : string.Join(" ", all.Select(d => $"{d.Id} is in {d.Cards.Count} card files: {string.Join(" and ", d.Cards.Select(c => $"\"{c.Card.Title}\" ({c.Board})"))}."))
          + (all.Count == 1 ? " Renumber the newer from its panel, or delete a stale copy." : " Renumber each newer one from its panel, or delete a stale copy.");
}

public static partial class CardIndex
{
    public static readonly IReadOnlyList<string> Kinds = ["qa", "attention", "done"];

    public static List<BoardCard> Read(IFileStore files, string? boardsFolder)
    {
        var all = new List<BoardCard>();
        if (boardsFolder is null) return all;
        foreach (var name in BoardStore.List(files, boardsFolder))
        {
            Board board;
            try { board = BoardStore.Load(files, Path.Combine(boardsFolder, name)); }
            catch (Exception e) when (e is IOException or System.Text.Json.JsonException or UnauthorizedAccessException) { continue; }
            all.AddRange(Cards(name, board));
        }
        return all;
    }

    public static List<BoardCard> Cards(string name, Board board)
    {
        var all = new List<BoardCard>();
        var qa = BoardColumns.Qa(board.Columns) is { } q ? BoardStore.PlaceOf(q, board.Columns) : null;
        var attention = AttentionColumn.Find(board.Columns) is { } a ? BoardStore.PlaceOf(a, board.Columns) : null;
        var last = board.Columns.LastOrDefault()?.Id;
        foreach (var (listId, listName) in board.ListOrder())
            foreach (var card in board.Lists.GetValueOrDefault(listId) ?? [])
                all.Add(new BoardCard(card, name, listName, Path.GetFullPath(Path.Combine(board.Folder, "items", card.File)),
                    listId == qa, listId == attention, listId == Board.Completed || listId == last));
        return all;
    }

    public static BoardCard? Recheck(IFileStore files, BoardCard had, IReadOnlyList<Column> columns)
    {
        Card? card;
        try { card = files.Exists(had.File) ? BoardStore.Parse(files.ReadAllText(had.File), Path.GetFileName(had.File)) : null; }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException) { return null; }
        if (card is null || !string.Equals(card.Id, had.Card.Id, StringComparison.OrdinalIgnoreCase)) return null;
        var listId = BoardStore.PlaceOf(card.Status, columns);
        var name = listId switch
        {
            Board.Backlog => "Backlog",
            Board.Completed => "Completed",
            Board.Unsorted => "Unsorted",
            _ => columns.First(c => c.Id == listId).Name,
        };
        var qa = BoardColumns.Qa(columns) is { } q ? BoardStore.PlaceOf(q, columns) : null;
        var attention = AttentionColumn.Find(columns) is { } a ? BoardStore.PlaceOf(a, columns) : null;
        return new BoardCard(card, had.Board, name, had.File, listId == qa, listId == attention,
            listId == Board.Completed || listId == columns.LastOrDefault()?.Id);
    }

    public static List<SameId> Duplicates(IFileStore files, IEnumerable<BoardCard> cards, Func<string, DateTime>? fileTime = null)
    {
        fileTime ??= f => FileCreated(f, files);
        return cards.GroupBy(c => c.Card.Id, StringComparer.OrdinalIgnoreCase).Where(g => g.Count() > 1)
            .Select(g => new SameId(g.First().Card.Id, Newer(g, fileTime)))
            .OrderBy(d => d.Id, StringComparer.OrdinalIgnoreCase).ToList();
    }

    public static List<BoardCard> Newer(IEnumerable<BoardCard> cards, Func<string, DateTime> fileTime) =>
        cards.OrderBy(c => c.Card.Created ?? DateTime.MaxValue).ThenBy(c => fileTime(c.File))
            .ThenBy(c => c.File, StringComparer.OrdinalIgnoreCase).ToList();

    static DateTime FileCreated(string file, IFileStore files)
    {
        try { return files.CreatedUtc(file); }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException or ArgumentException) { return DateTime.MaxValue; }
    }

    public static BoardCard? Find(IFileStore files, string? boardsFolder, string id) =>
        Read(files, boardsFolder).FirstOrDefault(c => c.Card.Id.Equals(id.Trim(), StringComparison.OrdinalIgnoreCase));

    public static bool InColumn(BoardCard c, string column)
    {
        column = column.Trim();
        if (c.Column.Equals(column, StringComparison.OrdinalIgnoreCase)) return true;
        return column.ToLowerInvariant() switch
        {
            "qa" => c.InQa,
            "attention" => c.InAttention,
            "done" => c.Done,
            _ => false,
        };
    }

    public static IEnumerable<BoardCard> Filter(IEnumerable<BoardCard> cards, string? column, string? label, string? text) =>
        cards.Where(c =>
            (string.IsNullOrWhiteSpace(column) || InColumn(c, column))
            && (string.IsNullOrWhiteSpace(label) || c.Card.Labels.Any(l => l.Equals(label.Trim(), StringComparison.OrdinalIgnoreCase)))
            && (string.IsNullOrWhiteSpace(text) || new[] { c.Card.Id, c.Card.Title, c.Card.Description }.Any(s => s.Contains(text.Trim(), StringComparison.OrdinalIgnoreCase))));

    public static string QaNotesOf(string cardText)
    {
        var text = cardText.Replace("\r\n", "\n");
        return string.Join("\n\n", QaNotesSections(text).Select(s => text[s.Start..s.End].Trim()).Where(s => s.Length > 0));
    }

    public static List<(int Heading, int Start, int End)> QaNotesSections(string text)
    {
        var padded = "\n" + text;
        var found = new List<(int, int, int)>();
        foreach (System.Text.RegularExpressions.Match m in QaHeadingRx().Matches(padded))
        {
            var start = m.Index + m.Length;
            var next = padded.IndexOf("\n## ", start, StringComparison.Ordinal);
            found.Add((m.Index, start - 1, (next >= 0 ? next : padded.Length) - 1));
        }
        return found;
    }

    [System.Text.RegularExpressions.GeneratedRegex(@"\n##[ \t]+QA[ \t]+notes(?:[ \t]*[:(\-–—][^\n]*|[ \t]*)(?=\n|$)", System.Text.RegularExpressions.RegexOptions.IgnoreCase)]
    private static partial System.Text.RegularExpressions.Regex QaHeadingRx();

    public static List<AgentReport> ReportsFor(IFileStore files, string reportsFolder, string cardId)
    {
        var all = new List<AgentReport>();
        void From(string dir, string story)
        {
            if (!files.DirectoryExists(dir)) return;
            try
            {
                foreach (var f in files.Files(dir, "*.md"))
                    if (!MineCopy.Is(f) && ReportCache.MayBeFor(Path.GetFileName(f), cardId) && ReportCache.Get(f, files) is { } r)
                        all.Add(story.Length > 0 ? r with { Story = story } : r);
            }
            catch (Exception x) when (x is IOException or UnauthorizedAccessException) { }
        }
        From(reportsFolder, "");
        var archive = ReportArchive.Folder(reportsFolder);
        From(archive, "");
        if (files.DirectoryExists(archive))
            foreach (var d in files.Folders(archive)) From(d, Path.GetFileName(d));
        return all.Where(r => r.Card.Equals(cardId, StringComparison.OrdinalIgnoreCase))
            .DistinctBy(r => Path.GetFullPath(r.File), StringComparer.OrdinalIgnoreCase)
            .OrderByDescending(r => r.Date, StringComparer.Ordinal).ThenByDescending(r => r.Id, StringComparer.Ordinal).ToList();
    }
}
