namespace Darg.Core.Boards;

/// <summary>How a column's cards are ordered on screen (WOR-0146). Manual is board.json's own order (the drag order);
/// the others are a view over it that leaves it untouched.</summary>
public enum SortBy { Manual, Title, Newest, Longest }

/// <summary>A column's sort: what by, and whether the natural order is reversed. Natural is A to Z, newest first, longest
/// in the column first.</summary>
public readonly record struct ColumnSort(SortBy By, bool Reversed = false)
{
    public static readonly ColumnSort Manual = new(SortBy.Manual);
    public bool IsManual => By == SortBy.Manual;

    public static string Label(SortBy by) => by switch
    {
        SortBy.Title => "A-Z", SortBy.Newest => "Newest", SortBy.Longest => "Longest in column", _ => "Manual",
    };

    /// <summary>The cards in this order. Manual keeps them as given; ties keep the given (manual) order.</summary>
    public List<Card> Apply(IEnumerable<Card> cards)
    {
        var list = cards.ToList();
        if (IsManual) return list;
        // Newest: when it was made, its number breaking ties (Created is a date only). Longest: how long since it entered
        // its column (Moved, else Created); a card with neither sorts as newest of all, so it never leads.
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

/// <summary>The sort picked for each column, kept per project beside its shown-boards (not in board.json, which Tatty
/// reads): one line per column, <c>board/listId&lt;TAB&gt;by&lt;TAB&gt;reversed</c>.</summary>
public static class ColumnSorts
{
    public static string FileFor(string projectId, string instanceFolder) =>
        Path.Combine(Path.GetDirectoryName(ReportStore.FolderFor(projectId, instanceFolder))!, "column-sorts");

    public static Dictionary<string, ColumnSort> Load(string projectId, string instanceFolder)
    {
        var all = new Dictionary<string, ColumnSort>();
        try
        {
            var file = FileFor(projectId, instanceFolder);
            if (!File.Exists(file)) return all;
            foreach (var line in File.ReadAllLines(file))
            {
                var p = line.Split('\t');
                if (p.Length >= 2 && Enum.TryParse<SortBy>(p[1], true, out var by) && by != SortBy.Manual)
                    all[p[0]] = new ColumnSort(by, p.Length > 2 && p[2] == "reversed");
            }
        }
        catch (Exception swallowed) when (swallowed is System.IO.IOException or System.UnauthorizedAccessException) { }
        return all;
    }

    public static void Save(string projectId, IReadOnlyDictionary<string, ColumnSort> sorts, string instanceFolder)
    {
        try
        {
            var file = FileFor(projectId, instanceFolder);
            Directory.CreateDirectory(Path.GetDirectoryName(file)!);
            File.WriteAllLines(file, sorts.Where(s => !s.Value.IsManual).OrderBy(s => s.Key, StringComparer.OrdinalIgnoreCase)
                .Select(s => $"{s.Key}\t{s.Value.By}\t{(s.Value.Reversed ? "reversed" : "")}"));
        }
        catch (Exception swallowed) when (swallowed is System.IO.IOException or System.UnauthorizedAccessException) { }
    }
}

/// <summary>Stamps Moved on a card whose column changed outside <see cref="BoardStore.Move"/> (an agent editing the
/// card's Status line, a hand edit), noticed between one read of a board and the next. The first read of a folder only
/// learns where cards are, so a change made while the app was closed isn't stamped (the card falls back to its last
/// Moved or Created). A stamp that can't be written because the card file is held (WOR-0346: another read of the board
/// had it open, and the stamp was lost for good, since the new place was already learned) is tried again a few times at
/// once; failing that the card's old place is kept, so the next read tries it again (up to <see cref="MaxMisses"/> reads
/// in a row), and <see cref="Missed"/> says another read is wanted.</summary>
public sealed class MovedWatch
{
    Dictionary<string, string>? _places;
    string? _folder;
    /// <summary>Per card id, how many reads in a row failed to write its stamp.</summary>
    readonly Dictionary<string, int> _misses = new(StringComparer.OrdinalIgnoreCase);

    /// <summary>How many reads in a row may fail to stamp a card before its new place is taken unstamped.</summary>
    public const int MaxMisses = 10;
    /// <summary>How often one read tries to write a stamp while its file is held, and how long it waits between tries.</summary>
    public static int Tries { get; set; } = 4;
    public static TimeSpan TryEvery { get; set; } = TimeSpan.FromMilliseconds(25);

    /// <summary>Whether the last read left a stamp unwritten that the next read will try again: ask for one.</summary>
    public bool Missed { get; private set; }

    /// <summary>Returns the ids stamped. A card whose Moved already changed with its column (Move did it) is left.</summary>
    public IReadOnlyList<string> Read(IFileStore files, string folder, Board board)
    {
        var now = board.Lists.SelectMany(l => l.Value.Select(c => (Place: l.Key, Card: c))).ToList();
        var known = _places is not null && _folder == folder;
        var before = _places;
        // two files can claim one id (Board.Duplicates): such an id has no one place, so it's never stamped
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
            if (card.Moved is { } m && DateTime.Now - m < TimeSpan.FromSeconds(10)) { _misses.Remove(card.Id); continue; } // already stamped by Move
            var file = Path.GetFullPath(Path.Combine(folder, "items", card.File));
            lock (_wrote) _wrote[file] = null; // being written: a watcher event meanwhile is ours too
            if (Stamp(files, folder, card)) { stamped.Add(card.Id); _misses.Remove(card.Id); }
            else if ((_misses[card.Id] = _misses.GetValueOrDefault(card.Id) + 1) < MaxMisses)
            {
                _places[card.Id] = was; // not stamped: the next read sees it moved and tries again
                Missed = true;
            }
            else _misses.Remove(card.Id);
            lock (_wrote) { if (StampOf(file) is { } after) _wrote[file] = after; else _wrote.Remove(file); }
        }
        return stamped;
    }

    /// <summary>Write the card's Moved stamp, trying again while another reader or writer holds its file.</summary>
    static bool Stamp(IFileStore files, string folder, Card card)
    {
        for (var i = 1; ; i++)
        {
            try { BoardStore.MarkMoved(files, folder, card); return true; }
            catch (IOException e) when (BoardStore.Busy(e) && i < Tries) { Thread.Sleep(TryEvery); }
            catch (Exception) { return false; }
        }
    }

    /// <summary>The card files this watch stamped, with their size and write time just after (null while writing). The read
    /// that stamped them reads them again at once, so a board watcher's event for one of them needs no second pass
    /// (WOR-0323: every column change an agent made cost two).</summary>
    readonly Dictionary<string, (DateTime, long)?> _wrote = new(StringComparer.OrdinalIgnoreCase);

    /// <summary>Whether <paramref name="path"/> is a card file this watch stamped and nobody has written since (or is being
    /// stamped now). Thread safe, for a file watcher's thread. A file changed since is forgotten and answers false.</summary>
    public bool Wrote(string path)
    {
        var file = Path.GetFullPath(path);
        lock (_wrote)
        {
            if (!_wrote.TryGetValue(file, out var was)) return false;
            if (was is null) return true;
            if (StampOf(file) == was) return true;
            _wrote.Remove(file);
            return false;
        }
    }

    static (DateTime, long)? StampOf(string file)
    {
        try { var i = new FileInfo(file); return i.Exists ? (i.LastWriteTimeUtc, i.Length) : null; }
        catch (Exception) { return null; }
    }
}
