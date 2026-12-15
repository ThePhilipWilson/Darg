using System.Collections.Concurrent;

namespace Darg.Core.Boards;

/// <summary>The cards parsed from each board's items folder, kept by file with the size and write time they were read at
/// (WOR-0323). A board pass used to open every card file of every board (395 here) on any change in any board folder,
/// and the queues, the card API, card branches at each turn end and worktree cleaning each read them all again; now a
/// read lists the folder and opens only the files that changed. A <see cref="Card"/> is immutable, so sharing one between
/// readers is safe.
/// <para>A file read within <see cref="Racy"/> of its write time is opened again next time too (as git treats a racily
/// clean index entry): a second write in the same timestamp tick, keeping the size, would otherwise go unseen.</para></summary>
public static class CardFileCache
{
    /// <summary>How long after a file's write time a read of it is still not trusted (covers FAT's 2 s timestamps too).</summary>
    public static readonly TimeSpan Racy = TimeSpan.FromSeconds(2);

    sealed record Entry(DateTime Write, long Length, bool Trusted, Card? Card);

    /// <summary>Per store, per items folder (full path): file name to what was read from it. A store's own, so two stores
    /// (a fake and the disk, or two fakes) never share an entry.</summary>
    static readonly System.Runtime.CompilerServices.ConditionalWeakTable<IFileStore, ConcurrentDictionary<string, Dictionary<string, Entry>>> Stores = new();

    static ConcurrentDictionary<string, Dictionary<string, Entry>> ForStore(IFileStore files) => Stores.GetValue(files, _ => new(StringComparer.Ordinal));

    /// <summary>How many card files have been opened since the process started (for the tests and perf counts).</summary>
    public static long Opened => Interlocked.Read(ref _opened);
    static long _opened;

    /// <summary>Every card in <paramref name="items"/> (the <c>*.md</c> files but sync conflict copies), each parsed with
    /// <paramref name="parse"/> only when it is new or changed since its last read, going by the store's own stamp of the
    /// file. A file that won't parse is remembered as none, so it isn't opened each time either. Thread safe; an I/O error
    /// reading one file is thrown, as a plain read did.</summary>
    public static List<Card> Read(IFileStore files, string items, Func<string, Card?> parse)
    {
        var folders = ForStore(files);
        var key = Path.GetFullPath(items);
        var before = folders.TryGetValue(key, out var had) ? had : null;
        var now = new Dictionary<string, Entry>(StringComparer.Ordinal);
        var cards = new List<Card>();
        foreach (var file in files.Files(key, "*.md").Order(StringComparer.OrdinalIgnoreCase))
        {
            if (MineCopy.Is(file)) continue; // a sync conflict's copy, not a second card (AUT-0002)
            // the file's own size and write time, not the directory listing's: NTFS can update a directory entry late
            // (while another handle is open), which left a changed card read as it was
            long length, ticks;
            try { (length, ticks) = files.Stamp(file); }
            catch (Exception e) when (e is IOException or UnauthorizedAccessException) { continue; } // deleted since the listing
            var name = Path.GetFileName(file);
            var write = new DateTime(ticks, DateTimeKind.Utc);
            Entry? entry = null;
            lock (Stores) if (before?.TryGetValue(name, out var e) == true && e.Trusted && e.Write == write && e.Length == length) entry = e;
            if (entry is null)
            {
                var readAt = DateTime.UtcNow;
                FileReads.Note("card", file);
                Interlocked.Increment(ref _opened);
                entry = new Entry(write, length, readAt - write > Racy, parse(file));
            }
            now[name] = entry;
            if (entry.Card is not null) cards.Add(entry.Card);
        }
        lock (Stores) folders[key] = now; // files gone since drop out with the old map
        return cards;
    }
    sealed record Kept(DateTime Write, long Length, bool Trusted, object? Value);
    static readonly System.Runtime.CompilerServices.ConditionalWeakTable<IFileStore, ConcurrentDictionary<(Type, string), Kept>> DerivedByStore = new();

    /// <summary>What <paramref name="read"/> makes of one card file's text, read again only when the file's size or write
    /// time changed since (the same trust rule as <see cref="Read"/>): the open decision that every board pass looks up for
    /// each card in For Human Attention, say. A file that is gone gives the default. I/O errors are thrown.</summary>
    public static T? Of<T>(IFileStore files, string file, Func<string, T?> read)
    {
        var derived = DerivedByStore.GetValue(files, _ => new());
        var full = Path.GetFullPath(file);
        var key = (typeof(T), full);
        if (!files.Exists(full)) { derived.TryRemove(key, out _); return default; }
        var (length, ticks) = files.Stamp(full);
        var write = new DateTime(ticks, DateTimeKind.Utc);
        if (derived.TryGetValue(key, out var k) && k.Trusted && k.Write == write && k.Length == length) return (T?)k.Value;
        var readAt = DateTime.UtcNow;
        FileReads.Note("card", full);
        Interlocked.Increment(ref _opened);
        var value = read(files.ReadAllText(full));
        derived[key] = new Kept(write, length, readAt - write > Racy, value);
        return value;
    }
    /// <summary>Forget everything read (the tests, between cases that rewrite a file within one timestamp tick).</summary>
    public static void Clear() { lock (Stores) Stores.Clear(); DerivedByStore.Clear(); }
}
