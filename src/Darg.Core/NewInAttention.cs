using System.Text.Json;

namespace Darg.Core.Boards;

/// <summary>Cards new in a board's For Human Attention column that the person hasn't seen yet (WOR-0264): the board's tab
/// and the project's tab carry a count of them. Every read of the project's boards (<see cref="Read"/>) notes which cards
/// each attention column holds; one there now that wasn't at the last read, whoever put it there, is new. It stays new
/// until its board is on screen (<see cref="Seen(string)"/>), its panel is opened (<see cref="SeenCard"/>), or it leaves
/// the column (answered, sent back, moved). Both what each column held and what is new are kept in a file per project
/// in the instance folder (this machine's, not the synced <c>.darg</c>), so a card that lands while Darg is closed is new at the next start; a board read for the
/// first time (or the first read ever) only learns what is there.</summary>
public sealed class NewInAttention
{
    readonly string? _file;
    /// <summary>Per board: the cards in its attention column at the last read.</summary>
    readonly Dictionary<string, HashSet<string>> _known = new(StringComparer.OrdinalIgnoreCase);
    /// <summary>Per board: the cards there not yet seen.</summary>
    readonly Dictionary<string, HashSet<string>> _new = new(StringComparer.OrdinalIgnoreCase);

    /// <summary>The writes asked for, one after another, when made with <c>later</c>.</summary>
    Task _writing = Task.CompletedTask;
    readonly bool _later;
    readonly IFileStore _files;

    /// <summary>Kept in <paramref name="file"/> (none: in memory only). With <paramref name="later"/> the file is written in
    /// the background, in order (the app's, whose passes land on the UI thread), else at once.</summary>
    public NewInAttention(string? file = null, bool later = false, IFileStore? files = null)
    {
        _files = files ?? DiskFileStore.Instance;
        _file = file;
        _later = later;
        if (file is null || !_files.Exists(file)) return;
        try
        {
            var kept = JsonSerializer.Deserialize<Kept>(_files.ReadAllText(file));
            Fill(_known, kept?.Known);
            Fill(_new, kept?.New);
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException or JsonException) { }
        static void Fill(Dictionary<string, HashSet<string>> into, Dictionary<string, List<string>>? from)
        {
            foreach (var (board, ids) in from ?? []) into[board] = ids.ToHashSet(StringComparer.OrdinalIgnoreCase);
        }
    }

    /// <summary>The project's file: <c>attention-new/&lt;id&gt;.json</c> in the instance folder. Never the synced <c>.darg</c>,
    /// since what the person has seen is this machine's (and a file changing on every board move would leave <c>.darg</c>
    /// always with something to commit), nor <c>projects/&lt;id&gt;/</c>, which <see cref="ProjectData.Migrate"/> takes for
    /// old data and moves into <c>.darg</c>.</summary>
    public static string FileFor(string projectId, string? instanceFolder = null) =>
        Path.Combine(instanceFolder ?? InstanceConfig.Folder(), "attention-new", ProjectData.Safe(projectId) + ".json");

    public static NewInAttention Load(string projectId, string? instanceFolder = null) => new(FileFor(projectId, instanceFolder), later: true);

    sealed record Kept(Dictionary<string, List<string>> Known, Dictionary<string, List<string>> New);

    /// <summary>The cards in a board's attention column (none when it has no such column).</summary>
    public static HashSet<string> InAttention(Board board)
    {
        var ids = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        if (AttentionColumn.Find(board.Columns) is not { } column) return ids;
        var place = BoardStore.PlaceOf(column, board.Columns);
        foreach (var c in board.AllCards) if (BoardStore.PlaceOf(c.Status, board.Columns) == place) ids.Add(c.Id);
        return ids;
    }

    /// <summary>Every board of the project as just read: cards that arrived in an attention column are new, new ones no
    /// longer there are dropped, and boards gone are forgotten. Returns whether anything new changed (saved if so).</summary>
    public bool Read(IEnumerable<Board> boards)
    {
        var changed = false;
        var names = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        foreach (var board in boards)
        {
            names.Add(board.Name);
            var now = InAttention(board);
            if (_known.TryGetValue(board.Name, out var before))
            {
                var arrived = now.Where(id => !before.Contains(id)).ToList();
                if (arrived.Count > 0)
                {
                    var set = _new.TryGetValue(board.Name, out var s) ? s : _new[board.Name] = new(StringComparer.OrdinalIgnoreCase);
                    foreach (var id in arrived)
                        // a card renumbered since (MER-0007) is new only if it was under its old id
                        if (CardRenumber.OldIdOf(id) is not { } old || !before.Contains(old) || set.Contains(old)) changed |= set.Add(id);
                }
                changed |= !before.SetEquals(now);
            }
            else changed = true;
            _known[board.Name] = now;
            // dealt with: answered, sent back or moved off the column
            if (_new.TryGetValue(board.Name, out var fresh) && fresh.RemoveWhere(id => !now.Contains(id)) > 0) changed = true;
            if (fresh is { Count: 0 }) _new.Remove(board.Name);
        }
        foreach (var gone in _known.Keys.Where(k => !names.Contains(k)).ToList()) { _known.Remove(gone); changed = true; }
        foreach (var gone in _new.Keys.Where(k => !names.Contains(k)).ToList()) { _new.Remove(gone); changed = true; }
        if (changed) Save();
        return changed;
    }

    /// <summary>The board was on screen: none of its cards is new any more. Returns whether any was.</summary>
    public bool Seen(string board)
    {
        if (!_new.Remove(board)) return false;
        Save();
        return true;
    }

    /// <summary>A card's panel was opened: it isn't new any more, on whatever board. Returns whether it was.</summary>
    public bool SeenCard(string cardId)
    {
        var changed = false;
        foreach (var (board, ids) in _new.ToList())
            if (ids.Remove(cardId)) { changed = true; if (ids.Count == 0) _new.Remove(board); }
        if (changed) Save();
        return changed;
    }

    /// <summary>The new cards on a board.</summary>
    public IReadOnlyCollection<string> On(string board) => _new.TryGetValue(board, out var ids) ? ids : [];

    /// <summary>How many new cards the project has, every board's.</summary>
    public int Count => _new.Values.Sum(s => s.Count);

    /// <summary>Every write asked for so far has been made.</summary>
    public Task Flush() => _writing;

    void Save()
    {
        if (_file is not { } file) return;
        var json = JsonSerializer.Serialize(new Kept(_known.ToDictionary(k => k.Key, k => k.Value.Order().ToList()),
            _new.ToDictionary(k => k.Key, k => k.Value.Order().ToList())));
        if (_later) _writing = _writing.ContinueWith(_ => Write(file, json), TaskScheduler.Default);
        else Write(file, json);
    }

    void Write(string file, string json)
    {
        try
        {
            _files.WriteAllText(file, json);
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException) { }
    }
}
