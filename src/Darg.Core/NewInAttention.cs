using System.Text.Json;

namespace Darg.Core.Boards;

public sealed class NewInAttention
{
    readonly string? _file;
    readonly Dictionary<string, HashSet<string>> _known = new(StringComparer.OrdinalIgnoreCase);
    readonly Dictionary<string, HashSet<string>> _new = new(StringComparer.OrdinalIgnoreCase);

    Task _writing = Task.CompletedTask;
    readonly bool _later;
    readonly IFileStore _files;

    public NewInAttention(IFileStore files, string? file = null, bool later = false)
    {
        _files = files;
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

    public static string FileFor(string projectId, string instanceFolder) =>
        Path.Combine(instanceFolder, "attention-new", ProjectData.Safe(projectId) + ".json");

    public static NewInAttention Load(string projectId, IFileStore files, string instanceFolder) => new(files, FileFor(projectId, instanceFolder), later: true);

    sealed record Kept(Dictionary<string, List<string>> Known, Dictionary<string, List<string>> New);

    public static HashSet<string> InAttention(Board board)
    {
        var ids = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        if (AttentionColumn.Find(board.Columns) is not { } column) return ids;
        var place = BoardStore.PlaceOf(column, board.Columns);
        foreach (var c in board.AllCards) if (BoardStore.PlaceOf(c.Status, board.Columns) == place) ids.Add(c.Id);
        return ids;
    }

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
                        if (CardRenumber.OldIdOf(id) is not { } old || !before.Contains(old) || set.Contains(old)) changed |= set.Add(id);
                }
                changed |= !before.SetEquals(now);
            }
            else changed = true;
            _known[board.Name] = now;
            if (_new.TryGetValue(board.Name, out var fresh) && fresh.RemoveWhere(id => !now.Contains(id)) > 0) changed = true;
            if (fresh is { Count: 0 }) _new.Remove(board.Name);
        }
        foreach (var gone in _known.Keys.Where(k => !names.Contains(k)).ToList()) { _known.Remove(gone); changed = true; }
        foreach (var gone in _new.Keys.Where(k => !names.Contains(k)).ToList()) { _new.Remove(gone); changed = true; }
        if (changed) Save();
        return changed;
    }

    public bool Seen(string board)
    {
        if (!_new.Remove(board)) return false;
        Save();
        return true;
    }

    public bool SeenCard(string cardId)
    {
        var changed = false;
        foreach (var (board, ids) in _new.ToList())
            if (ids.Remove(cardId)) { changed = true; if (ids.Count == 0) _new.Remove(board); }
        if (changed) Save();
        return changed;
    }

    public IReadOnlyCollection<string> On(string board) => _new.TryGetValue(board, out var ids) ? ids : [];

    public int Count => _new.Values.Sum(s => s.Count);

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
