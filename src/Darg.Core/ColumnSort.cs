namespace Darg.Core.Boards;

public enum SortBy { Manual, Title, Newest, Longest }

public readonly record struct ColumnSort(SortBy By, bool Reversed = false)
{
    public static readonly ColumnSort Manual = new(SortBy.Manual);
    public bool IsManual => By == SortBy.Manual;

    public static string Label(SortBy by) => by switch
    {
        SortBy.Title => "A-Z", SortBy.Newest => "Newest", SortBy.Longest => "Longest in column", _ => "Manual",
    };

    public List<Card> Apply(IEnumerable<Card> cards)
    {
        var list = cards.ToList();
        if (IsManual) return list;
        var rev = Reversed;
        IOrderedEnumerable<Card> sorted = By switch
        {
            SortBy.Title => rev ? list.OrderByDescending(c => c.Title, StringComparer.OrdinalIgnoreCase) : list.OrderBy(c => c.Title, StringComparer.OrdinalIgnoreCase),
            SortBy.Newest => (rev ? list.OrderBy(c => c.Created ?? DateTime.MinValue) : list.OrderByDescending(c => c.Created ?? DateTime.MinValue))
                .ThenBy(c => c.Number * (rev ? 1 : -1)),
            _ => rev ? list.OrderByDescending(c => c.InColumnSince ?? DateTime.MaxValue) : list.OrderBy(c => c.InColumnSince ?? DateTime.MaxValue),
        };
        return sorted.ToList();
    }
}

public static class ColumnSorts
{
    public static string FileFor(string projectId, string instanceFolder) =>
        Path.Combine(Path.GetDirectoryName(ReportStore.FolderFor(projectId, instanceFolder))!, "column-sorts");

    public static Dictionary<string, ColumnSort> Load(IFileStore files, string projectId, string instanceFolder)
    {
        var all = new Dictionary<string, ColumnSort>();
        try
        {
            var file = FileFor(projectId, instanceFolder);
            if (!files.Exists(file)) return all;
            foreach (var line in files.ReadAllLines(file))
            {
                var p = line.Split('\t');
                if (p.Length >= 2 && Enum.TryParse<SortBy>(p[1], true, out var by) && by != SortBy.Manual)
                    all[p[0]] = new ColumnSort(by, p.Length > 2 && p[2] == "reversed");
            }
        }
        catch (Exception swallowed) when (swallowed is System.IO.IOException or System.UnauthorizedAccessException) { }
        return all;
    }

    public static void Save(IFileStore files, string projectId, IReadOnlyDictionary<string, ColumnSort> sorts, string instanceFolder)
    {
        try
        {
            var file = FileFor(projectId, instanceFolder);
            files.CreateDirectory(Path.GetDirectoryName(file)!);
            files.WriteAllLines(file, sorts.Where(s => !s.Value.IsManual).OrderBy(s => s.Key, StringComparer.OrdinalIgnoreCase)
                .Select(s => $"{s.Key}\t{s.Value.By}\t{(s.Value.Reversed ? "reversed" : "")}"));
        }
        catch (Exception swallowed) when (swallowed is System.IO.IOException or System.UnauthorizedAccessException) { }
    }
}

public sealed class MovedWatch
{
    Dictionary<string, string>? _places;
    string? _folder;
    readonly Dictionary<string, int> _misses = new(StringComparer.OrdinalIgnoreCase);

    public const int MaxMisses = 10;
    public static int Tries { get; set; } = 4;
    public static TimeSpan TryEvery { get; set; } = TimeSpan.FromMilliseconds(25);

    public bool Missed { get; private set; }

    public IReadOnlyList<string> Read(IFileStore files, string folder, Board board, TimeProvider? clock = null)
    {
        var now = board.Lists.SelectMany(l => l.Value.Select(c => (Place: l.Key, Card: c))).ToList();
        var known = _places is not null && _folder == folder;
        var before = _places;
        var twice = board.Duplicates.Select(d => d.Id).ToHashSet(StringComparer.OrdinalIgnoreCase);
        _places = new Dictionary<string, string>();
        foreach (var (place, card) in now) _places[card.Id] = place;
        _folder = folder;
        Missed = false;
        if (!known) { _misses.Clear(); return []; }
        var stamped = new List<string>();
        foreach (var (place, card) in now)
        {
            if (twice.Contains(card.Id) || !before!.TryGetValue(card.Id, out var was) || was == place) { _misses.Remove(card.Id); continue; }
            if (card.Moved is { } m && (clock ?? TimeProvider.System).GetLocalNow().DateTime - m < TimeSpan.FromSeconds(10)) { _misses.Remove(card.Id); continue; }
            var file = Path.GetFullPath(Path.Combine(folder, "items", card.File));
            lock (_wrote) _wrote[file] = null;
            if (Stamp(files, folder, card)) { stamped.Add(card.Id); _misses.Remove(card.Id); }
            else if ((_misses[card.Id] = _misses.GetValueOrDefault(card.Id) + 1) < MaxMisses)
            {
                _places[card.Id] = was;
                Missed = true;
            }
            else _misses.Remove(card.Id);
            lock (_wrote) { if (StampOf(files, file) is { } after) _wrote[file] = after; else _wrote.Remove(file); }
        }
        return stamped;
    }

    static bool Stamp(IFileStore files, string folder, Card card)
    {
        for (var i = 1; ; i++)
        {
            try { BoardStore.MarkMoved(files, folder, card); return true; }
            catch (IOException e) when (BoardStore.Busy(e) && i < Tries) { Thread.Sleep(TryEvery); }
            catch (Exception) { return false; }
        }
    }

    readonly Dictionary<string, (long, long)?> _wrote = new(StringComparer.OrdinalIgnoreCase);

    public bool Wrote(IFileStore files, string path)
    {
        var file = Path.GetFullPath(path);
        lock (_wrote)
        {
            if (!_wrote.TryGetValue(file, out var was)) return false;
            if (was is null) return true;
            if (StampOf(files, file) == was) return true;
            _wrote.Remove(file);
            return false;
        }
    }

    static (long, long)? StampOf(IFileStore files, string file)
    {
        try { return files.Exists(file) ? files.Stamp(file) : null; }
        catch (Exception) { return null; }
    }
}
