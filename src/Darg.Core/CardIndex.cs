namespace Darg.Core.Boards;

/// <summary>A card as found on one of a project's boards: which board, which list (its column's name, or Backlog,
/// Completed, Unsorted), the card file's full path, and whether that list is the board's QA, attention or done one.</summary>
public sealed record BoardCard(Card Card, string Board, string Column, string File, bool InQa, bool InAttention, bool Done);

/// <summary>An id two or more card files claim (MER-0008), its cards oldest first: <see cref="Newest"/> is the one to renumber.</summary>
public sealed record SameId(string Id, IReadOnlyList<BoardCard> Cards)
{
    public BoardCard Newest => Cards[^1];

    static bool Same(string a, string b) => string.Equals(Path.GetFullPath(a), Path.GetFullPath(b), StringComparison.OrdinalIgnoreCase);

    /// <summary>Whether the card in this file is the newest of them.</summary>
    public bool IsNewest(string file) => Same(file, Newest.File);

    /// <summary>The others with this id, for the card in <paramref name="file"/>.</summary>
    public IEnumerable<BoardCard> Others(string file) => Cards.Where(c => !Same(c.File, file));

    /// <summary>A tile's chip for one of the others: <c>same id as "Title" on Board</c> (the board left out when it's the tile's own).</summary>
    public static string Chip(BoardCard other, string? onBoard) =>
        string.Equals(other.Board, onBoard, StringComparison.OrdinalIgnoreCase)
            ? $"same id as \"{other.Card.Title}\""
            : $"same id as \"{other.Card.Title}\" on {other.Board}";

    /// <summary>The status line's words for the project's duplicates, said once; null when there are none.</summary>
    public static string? Text(IReadOnlyList<SameId> all) => all.Count == 0 ? null
        : string.Join(" ", all.Select(d => $"{d.Id} is in {d.Cards.Count} card files: {string.Join(" and ", d.Cards.Select(c => $"\"{c.Card.Title}\" ({c.Board})"))}."))
          + (all.Count == 1 ? " Renumber the newer from its panel, or delete a stale copy." : " Renumber each newer one from its panel, or delete a stale copy.");
}

/// <summary>Every card on a project's boards, for the API's <c>cards</c> and <c>card</c> commands (WOR-0140), so a
/// question about the board ("which QA cards have no agent?") is one read instead of grepping card files.</summary>
public static partial class CardIndex
{
    /// <summary>The words <c>column</c> takes besides a column's name: the board's QA, attention and done lists,
    /// whatever each board calls them (done is the last column and Completed).</summary>
    public static readonly IReadOnlyList<string> Kinds = ["qa", "attention", "done"];

    /// <summary>Every card on every board in the boards folder, board by board in board.json's order.</summary>
    public static List<BoardCard> Read(string? boardsFolder, IFileStore? files = null)
    {
        var all = new List<BoardCard>();
        if (boardsFolder is null) return all;
        foreach (var name in BoardStore.List(boardsFolder, files))
        {
            Board board;
            try { board = BoardStore.Load(Path.Combine(boardsFolder, name), files); }
            catch (Exception e) when (e is IOException or System.Text.Json.JsonException or UnauthorizedAccessException) { continue; }
            all.AddRange(Cards(name, board));
        }
        return all;
    }

    /// <summary>The cards of one board already read, as <see cref="Read"/> gives them (WOR-0229: a board on screen is
    /// indexed from what it read, without opening its card files again).</summary>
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

    /// <summary>One card read again from its own file (WOR-0304), placed by its Status among <paramref name="columns"/> as
    /// <see cref="Cards"/> places it: so a card moved on disk (its Status line, which is all a move writes on a board in a
    /// synced .darg) is seen without listing or reading the rest of its board. Null when the file is gone, won't read or no
    /// longer holds that card (moved to another board, renamed, deleted), for the caller to read the boards instead.</summary>
    public static BoardCard? Recheck(BoardCard had, IReadOnlyList<Column> columns, IFileStore? files = null)
    {
        files ??= DiskFileStore.Instance;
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

    /// <summary>Ids that two or more card files claim across the project's boards (MER-0008: a card made outside Darg's sync,
    /// by hand, by the third-party board app or by an agent picking an id), each with its cards oldest first
    /// (<see cref="Newer"/>), in id order. A pair on one board counts too (<see cref="Board.Duplicates"/>).</summary>
    public static List<SameId> Duplicates(IEnumerable<BoardCard> cards, Func<string, DateTime>? fileTime = null, IFileStore? files = null)
    {
        fileTime ??= f => FileCreated(f, files ?? DiskFileStore.Instance);
        return cards.GroupBy(c => c.Card.Id, StringComparer.OrdinalIgnoreCase).Where(g => g.Count() > 1)
            .Select(g => new SameId(g.First().Card.Id, Newer(g, fileTime)))
            .OrderBy(d => d.Id, StringComparer.OrdinalIgnoreCase).ToList();
    }

    /// <summary>Cards oldest first: by Created (a card without one counts as newest, as a hand-made copy rarely has it), then
    /// by when its file was made, then by path, so every read gives the same order.</summary>
    public static List<BoardCard> Newer(IEnumerable<BoardCard> cards, Func<string, DateTime> fileTime) =>
        cards.OrderBy(c => c.Card.Created ?? DateTime.MaxValue).ThenBy(c => fileTime(c.File))
            .ThenBy(c => c.File, StringComparer.OrdinalIgnoreCase).ToList();

    static DateTime FileCreated(string file, IFileStore files)
    {
        try { return files.CreatedUtc(file); }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException or ArgumentException) { return DateTime.MaxValue; }
    }

    /// <summary>The card with this id on any of the boards (case aside), or null.</summary>
    public static BoardCard? Find(string? boardsFolder, string id) =>
        Read(boardsFolder).FirstOrDefault(c => c.Card.Id.Equals(id.Trim(), StringComparison.OrdinalIgnoreCase));

    /// <summary>Whether the card sits in <paramref name="column"/>: a list's name, or one of <see cref="Kinds"/>.</summary>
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

    /// <summary>The cards that pass every filter given: a column (<see cref="InColumn"/>), a label (case aside), and text
    /// found in the id, title or description. A null or empty filter passes everything.</summary>
    public static IEnumerable<BoardCard> Filter(IEnumerable<BoardCard> cards, string? column, string? label, string? text) =>
        cards.Where(c =>
            (string.IsNullOrWhiteSpace(column) || InColumn(c, column))
            && (string.IsNullOrWhiteSpace(label) || c.Card.Labels.Any(l => l.Equals(label.Trim(), StringComparison.OrdinalIgnoreCase)))
            && (string.IsNullOrWhiteSpace(text) || new[] { c.Card.Id, c.Card.Title, c.Card.Description }.Any(s => s.Contains(text.Trim(), StringComparison.OrdinalIgnoreCase))));

    /// <summary>The card's <c>## QA notes</c> section (<see cref="QaNotes"/>), without its heading; "" when it has none. The heading is
    /// read as agents write it: any case, a colon or dated tail (<c>## QA notes (2026-11-18)</c>), trailing spaces. A card holding
    /// more than one such section (an agent's dated one, then Send back's) gives them all, in file order.</summary>
    public static string QaNotesOf(string cardText)
    {
        var text = cardText.Replace("\r\n", "\n");
        return string.Join("\n\n", QaNotesSections(text).Select(s => text[s.Start..s.End].Trim()).Where(s => s.Length > 0));
    }

    /// <summary>Each QA notes section of <paramref name="text"/> (\n line ends): where its heading line starts, where what is under
    /// it starts, and where it ends (the next <c>## </c> heading, or the end).</summary>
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

    /// <summary>The reports filed for the card, newest first: the reports folder's, then its archive's (top level and each story's).
    /// Opens only the files whose names may be the card's (<see cref="ReportCache.MayBeFor"/>), through the cache, so it
    /// costs a listing of the folders, not a read of every report in them (WOR-0228).</summary>
    public static List<AgentReport> ReportsFor(string reportsFolder, string cardId, IFileStore? files = null)
    {
        files ??= DiskFileStore.Instance;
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
