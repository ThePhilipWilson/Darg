using System.Collections.Concurrent;

namespace Darg.Core.Boards;

public static class CardFileCache
{
    public static readonly TimeSpan Racy = TimeSpan.FromSeconds(2);

    sealed record Entry(DateTime Write, long Length, bool Trusted, Card? Card);

    static readonly System.Runtime.CompilerServices.ConditionalWeakTable<IFileStore, ConcurrentDictionary<string, Dictionary<string, Entry>>> Stores = new();

    static ConcurrentDictionary<string, Dictionary<string, Entry>> ForStore(IFileStore files) => Stores.GetValue(files, _ => new(StringComparer.Ordinal));

    public static long Opened => Interlocked.Read(ref _opened);
    static long _opened;

    public static List<Card> Read(IFileStore files, string items, Func<string, Card?> parse, TimeProvider? time = null)
    {
        var folders = ForStore(files);
        var key = Path.GetFullPath(items);
        var before = folders.TryGetValue(key, out var had) ? had : null;
        var now = new Dictionary<string, Entry>(StringComparer.Ordinal);
        var cards = new List<Card>();
        foreach (var file in files.Files(key, "*.md").Order(StringComparer.OrdinalIgnoreCase))
        {
            if (MineCopy.Is(file)) continue;
            long length, ticks;
            try { (length, ticks) = files.Stamp(file); }
            catch (Exception e) when (e is IOException or UnauthorizedAccessException) { continue; }
            var name = Path.GetFileName(file);
            var write = new DateTime(ticks, DateTimeKind.Utc);
            Entry? entry = null;
            lock (Stores) if (before?.TryGetValue(name, out var e) == true && e.Trusted && e.Write == write && e.Length == length) entry = e;
            if (entry is null)
            {
                var readAt = (time ?? TimeProvider.System).GetUtcNow().UtcDateTime;
                FileReads.Note("card", file);
                Interlocked.Increment(ref _opened);
                entry = new Entry(write, length, readAt - write > Racy, parse(file));
            }
            now[name] = entry;
            if (entry.Card is not null) cards.Add(entry.Card);
        }
        lock (Stores) folders[key] = now;
        return cards;
    }
    sealed record Kept(DateTime Write, long Length, bool Trusted, object? Value);
    static readonly System.Runtime.CompilerServices.ConditionalWeakTable<IFileStore, ConcurrentDictionary<(Type, string), Kept>> DerivedByStore = new();

    public static T? Of<T>(IFileStore files, string file, Func<string, T?> read, TimeProvider? time = null)
    {
        var derived = DerivedByStore.GetValue(files, _ => new());
        var full = Path.GetFullPath(file);
        var key = (typeof(T), full);
        if (!files.Exists(full)) { derived.TryRemove(key, out _); return default; }
        var (length, ticks) = files.Stamp(full);
        var write = new DateTime(ticks, DateTimeKind.Utc);
        if (derived.TryGetValue(key, out var k) && k.Trusted && k.Write == write && k.Length == length) return (T?)k.Value;
        var readAt = (time ?? TimeProvider.System).GetUtcNow().UtcDateTime;
        FileReads.Note("card", full);
        Interlocked.Increment(ref _opened);
        var value = read(files.ReadAllText(full));
        derived[key] = new Kept(write, length, readAt - write > Racy, value);
        return value;
    }
    public static void Clear() { lock (Stores) Stores.Clear(); DerivedByStore.Clear(); }
}
