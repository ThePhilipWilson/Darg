namespace Darg.Core.Boards;

public sealed record ListLayout(string Id, string Name, string Kind, IReadOnlyList<Card> Cards);

public sealed record BoardLayout(string Name, bool Inbox, IReadOnlyList<ListLayout> Lists);

public static class BoardLayouts
{
    public static readonly IReadOnlyList<string> Kinds = ["backlog", "qa", "attention", "rework", "done", "completed"];

    public static List<BoardLayout> Read(IFileStore files, string? boardsFolder, string? defaultBoard = null)
    {
        var all = new List<BoardLayout>();
        if (boardsFolder is null) return all;
        var names = BoardStore.List(files, boardsFolder);
        var inbox = StoryBoards.Inbox(names, defaultBoard);
        foreach (var name in names)
        {
            Board board;
            try { board = BoardStore.Load(files, Path.Combine(boardsFolder, name)); }
            catch (Exception e) when (e is IOException or System.Text.Json.JsonException or UnauthorizedAccessException) { continue; }
            var lists = board.ListOrder()
                .Select(l => new ListLayout(l.Id, l.Name, KindOf(board, l.Id), board.Lists.GetValueOrDefault(l.Id) ?? []))
                .ToList();
            all.Add(new BoardLayout(name, name == inbox, lists));
        }
        return all;
    }

    public static string KindOf(Board board, string listId)
    {
        if (listId == Board.Backlog) return "backlog";
        if (listId == Board.Completed) return "completed";
        if (listId == Board.Unsorted) return "";
        var c = board.Columns;
        string? Id(string? name) => name is null ? null : BoardStore.PlaceOf(name, c);
        if (listId == Id(BoardColumns.Qa(c))) return "qa";
        if (listId == Id(AttentionColumn.Find(c))) return "attention";
        if (listId == Id(BoardColumns.Rework(c))) return "rework";
        if (listId == c.LastOrDefault()?.Id) return "done";
        return "";
    }

    public static string? ListFor(Board board, string column)
    {
        column = column.Trim();
        if (column.Length == 0) return null;
        foreach (var (id, name) in board.ListOrder())
            if (id.Equals(column, StringComparison.OrdinalIgnoreCase) || name.Equals(column, StringComparison.OrdinalIgnoreCase)) return id;
        var kind = column.ToLowerInvariant();
        if (!Kinds.Contains(kind)) return null;
        if (kind == "done" && board.Columns.Count == 0) return Board.Completed;
        return board.ListOrder().Select(l => l.Id).FirstOrDefault(id => KindOf(board, id) == kind);
    }

    public static (string Board, string List) Move(IFileStore files, string boardsFolder, string cardId, string column, string? beforeId = null)
    {
        var found = CardIndex.Find(files, boardsFolder, cardId) ?? throw new ArgumentException($"No card {cardId} on these boards.");
        var folder = Path.Combine(boardsFolder, found.Board);
        var board = BoardStore.Load(files, folder);
        var list = ListFor(board, column) ?? throw new ArgumentException(
            $"No column \"{column}\" on {found.Board}. Columns: {string.Join(", ", board.ListOrder().Select(l => l.Name).Concat(Kinds))}.");
        var before = beforeId is null ? null
            : (board.Lists.GetValueOrDefault(list) ?? []).FirstOrDefault(c => c.Id.Equals(beforeId.Trim(), StringComparison.OrdinalIgnoreCase))?.Id;
        BoardStore.Move(files, folder, found.Card.Id, list, before);
        return (found.Board, board.ListOrder().First(l => l.Id == list).Name);
    }

    public static Card Add(IFileStore files, string boardsFolder, string boardName, string? column, string title, string description = "",
        IEnumerable<string>? labels = null, string priority = "", string? type = null, string? rank = null)
    {
        var name = BoardStore.List(files, boardsFolder).FirstOrDefault(b => b.Equals(boardName.Trim(), StringComparison.OrdinalIgnoreCase))
                   ?? throw new ArgumentException($"No board \"{boardName}\". Boards: {string.Join(", ", BoardStore.List(files, boardsFolder))}.");
        var folder = Path.Combine(boardsFolder, name);
        var board = BoardStore.Load(files, folder);
        string? list = null;
        if (!string.IsNullOrWhiteSpace(column))
            list = ListFor(board, column) ?? throw new ArgumentException(
                $"No column \"{column}\" on {name}. Columns: {string.Join(", ", board.ListOrder().Select(l => l.Name).Concat(Kinds))}.");
        var labelList = labels?.ToList() ?? [];
        var card = BoardStore.Create(files, folder, title, description, labelList, priority, type ?? CardTypes.Guess(title + "\n" + description, labelList));
        if (list is not null && list == board.Columns.LastOrDefault()?.Id) BoardStore.MoveToDone(files, folder, card.Id);
        else if (list is not null && list != Board.Backlog) BoardStore.Move(files, folder, card.Id, list);
        if (rank is not null) BoardStore.SetRank(files, folder, card.Id, rank);
        return BoardStore.ReadCards(files, folder).First(c => c.Id == card.Id);
    }
}
