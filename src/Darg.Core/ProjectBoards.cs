namespace Darg.Core.Boards;

public sealed class ProjectBoards
{
    public IReadOnlyList<Board> Boards { get; }

    ProjectBoards(IReadOnlyList<Board> boards)
    {
        Boards = boards;
        _cardBoards = new Lazy<Dictionary<string, string>>(() =>
        {
            var map = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
            foreach (var b in Boards) foreach (var c in b.AllCards) map.TryAdd(c.Id, b.Name);
            return map;
        });
        _done = new Lazy<IReadOnlyList<(Card, string, bool)>>(() =>
        {
            var found = new List<(Card, string, bool)>();
            foreach (var b in Boards)
            {
                if (b.Columns.LastOrDefault()?.Name is not { } last) continue;
                var place = BoardStore.PlaceOf(last, b.Columns);
                foreach (var c in b.AllCards)
                {
                    var p = BoardStore.PlaceOf(c.Status, b.Columns);
                    if (p == place || p == Board.Completed) found.Add((c, Path.GetFullPath(Path.Combine(b.Folder, "items", c.File)), p == place));
                }
            }
            return found;
        });
        _doneIds = new Lazy<HashSet<string>>(() => _done.Value.Select(d => d.Item1.Id).ToHashSet(StringComparer.OrdinalIgnoreCase));
    }

    public static ProjectBoards Empty { get; } = new([]);

    public static ProjectBoards Read(IFileStore files, string? boardsFolder, IReadOnlyDictionary<string, Board>? already = null)
    {
        var boards = new List<Board>();
        foreach (var name in BoardStore.List(files, boardsFolder))
        {
            var folder = Path.Combine(boardsFolder!, name);
            if (already is not null && already.TryGetValue(Key(folder), out var loaded)) { boards.Add(loaded); continue; }
            try { boards.Add(BoardStore.Load(files, folder)); }
            catch (Exception e) when (e is IOException or UnauthorizedAccessException or System.Text.Json.JsonException) { }
        }
        return new ProjectBoards(boards);
    }

    public static string Key(string folder) => Path.GetFullPath(folder).TrimEnd('\\', '/').ToUpperInvariant();

    readonly Lazy<Dictionary<string, string>> _cardBoards;
    readonly Lazy<IReadOnlyList<(Card Card, string File, bool InLast)>> _done;
    readonly Lazy<HashSet<string>> _doneIds;

    public Dictionary<string, string> CardBoards() => new(_cardBoards.Value, StringComparer.OrdinalIgnoreCase);

    public Card? Find(string id)
    {
        foreach (var b in Boards) foreach (var c in b.AllCards) if (c.Id.Equals(id, StringComparison.OrdinalIgnoreCase)) return c;
        return null;
    }

    public List<(Card Card, string File)> DoneCards(bool completedToo = false) =>
        _done.Value.Where(d => d.InLast || completedToo).Select(d => (d.Card, d.File)).ToList();

    public IReadOnlySet<string> DoneCardIds() => _doneIds.Value;

    public bool StillWorked(string cardId) => CutOffTurn.StillWorkedOn(Boards, cardId);
}
