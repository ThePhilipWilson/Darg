namespace Darg.Core.Sync;

public static class SyncedFolder
{
    public const string Name = "synced";

    public static string Path(string instanceFolder) =>
        System.IO.Path.Combine(instanceFolder, Name);

    public static string File(string name, string instanceFolder) => System.IO.Path.Combine(Path(instanceFolder), name);

    public static readonly IReadOnlyList<string> Files = ["settings.json", "profiles.md"];
    public static readonly IReadOnlyList<string> Folders = ["flows"];

    public static string Migrate(string instanceFolder)
    {
        var instance = instanceFolder;
        var synced = Path(instance);
        var what = new List<string>();
        var kept = 0;
        foreach (var name in Files)
        {
            var from = System.IO.Path.Combine(instance, name);
            if (!System.IO.File.Exists(from)) continue;
            Directory.CreateDirectory(synced);
            var outcome = MoveFile(from, System.IO.Path.Combine(synced, name));
            if (outcome != Outcome.None) what.Add(name);
            if (outcome == Outcome.Kept) kept++;
        }
        if (MovePush(instance, synced, out var pushKept)) { what.Add("the phone notification settings"); if (pushKept) kept++; }
        foreach (var name in Folders)
        {
            var from = System.IO.Path.Combine(instance, name);
            if (!Directory.Exists(from)) continue;
            var (m, k) = MoveFolder(from, System.IO.Path.Combine(synced, name));
            if (m + k > 0) what.Add(m + k == 1 ? $"1 file in {name}/" : $"{m + k} files in {name}/");
            kept += k;
        }
        if (what.Count == 0) return "";
        var list = what.Count == 1 ? what[0] : string.Join(", ", what.Take(what.Count - 1)) + " and " + what[^1];
        var line = $"Moved {list} into synced/.";
        return kept == 0 ? line
            : line + $" {Count(kept, "file")} already there differed: the old {(kept == 1 ? "one is" : "ones are")} beside {(kept == 1 ? "it" : "them")} as .mine.";
    }

    static readonly System.Collections.Concurrent.ConcurrentDictionary<string, string> Early = new(StringComparer.OrdinalIgnoreCase);

    public static void MigrateEarly(string instanceFolder)
    {
        var instance = Full(instanceFolder);
        if (Migrate(instance) is { Length: > 0 } line) Early[instance] = line;
    }

    public static string TakeMigrated(string instanceFolder)
    {
        var instance = Full(instanceFolder);
        Early.TryRemove(instance, out var early);
        var now = Migrate(instance);
        return string.Join(" ", new[] { early ?? "", now }.Where(s => s.Length > 0));
    }

    static string Full(string instanceFolder) => System.IO.Path.GetFullPath(instanceFolder).TrimEnd('\\', '/');

    static bool MovePush(string instance, string synced, out bool kept)
    {
        kept = false;
        var file = InstanceConfig.FilePath(instance);
        try
        {
            if (!System.IO.File.Exists(file)) return false;
            var node = System.Text.Json.Nodes.JsonNode.Parse(System.IO.File.ReadAllText(file), null,
                new System.Text.Json.JsonDocumentOptions { CommentHandling = System.Text.Json.JsonCommentHandling.Skip, AllowTrailingCommas = true }) as System.Text.Json.Nodes.JsonObject;
            var key = node?.Select(k => k.Key).FirstOrDefault(k => string.Equals(k, "push", StringComparison.OrdinalIgnoreCase));
            if (node is null || key is null) return false;
            var old = node[key];
            var json = new System.Text.Json.JsonSerializerOptions { WriteIndented = true };
            if (old is not null)
            {
                Directory.CreateDirectory(synced);
                var to = NtfySettings.FilePath(instance);
                var temp = to + ".incoming";
                System.IO.File.WriteAllText(temp, old.ToJsonString(json));
                if (!System.IO.File.Exists(to)) System.IO.File.Move(temp, to);
                else if (Equivalent(temp, to)) System.IO.File.Delete(temp);
                else
                {
                    var n = 1;
                    while (System.IO.File.Exists(MineCopy.For(to, n))) n++;
                    System.IO.File.Move(temp, MineCopy.For(to, n));
                    kept = true;
                }
            }
            node.Remove(key);
            System.IO.File.WriteAllText(file, node.ToJsonString(json));
            return true;
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException or System.Text.Json.JsonException) { return false; }
    }

    static bool Equivalent(string a, string b)
    {
        try { return System.Text.Json.Nodes.JsonNode.DeepEquals(System.Text.Json.Nodes.JsonNode.Parse(System.IO.File.ReadAllText(a)), System.Text.Json.Nodes.JsonNode.Parse(System.IO.File.ReadAllText(b))); }
        catch (System.Text.Json.JsonException) { return false; }
    }

    enum Outcome { None, Moved, Kept }

    static Outcome MoveFile(string from, string to)
    {
        try
        {
            if (!System.IO.File.Exists(to)) { System.IO.File.Move(from, to); return Outcome.Moved; }
            if (Same(from, to)) { System.IO.File.Delete(from); return Outcome.Moved; }
            if (System.IO.Path.GetFileName(to) == FlowStore.StartersFile)
            {
                var names = System.IO.File.ReadAllLines(to).Concat(System.IO.File.ReadAllLines(from)).Select(l => l.Trim())
                    .Where(l => l.Length > 0).Distinct(StringComparer.OrdinalIgnoreCase).Order(StringComparer.OrdinalIgnoreCase);
                System.IO.File.WriteAllLines(to, names);
                System.IO.File.Delete(from);
                return Outcome.Moved;
            }
            var n = 1;
            while (System.IO.File.Exists(MineCopy.For(to, n))) n++;
            System.IO.File.Move(from, MineCopy.For(to, n));
            return Outcome.Kept;
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException) { return Outcome.None; }
    }

    static (int Moved, int Kept) MoveFolder(string from, string to)
    {
        int moved = 0, kept = 0;
        try
        {
            Directory.CreateDirectory(to);
            foreach (var dir in Directory.GetDirectories(from))
            {
                var (m, k) = MoveFolder(dir, System.IO.Path.Combine(to, System.IO.Path.GetFileName(dir)));
                moved += m;
                kept += k;
            }
            foreach (var file in Directory.GetFiles(from))
                switch (MoveFile(file, System.IO.Path.Combine(to, System.IO.Path.GetFileName(file))))
                {
                    case Outcome.Moved: moved++; break;
                    case Outcome.Kept: kept++; break;
                }
            if (Directory.GetFileSystemEntries(from).Length == 0) Directory.Delete(from);
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException) { }
        return (moved, kept);
    }

    static bool Same(string a, string b)
    {
        var fa = new FileInfo(a);
        var fb = new FileInfo(b);
        return fa.Length == fb.Length && System.IO.File.ReadAllBytes(a).AsSpan().SequenceEqual(System.IO.File.ReadAllBytes(b));
    }

    static string Count(int n, string what) => $"{n} {what}{(n == 1 ? "" : "s")}";
}

public enum SyncedKind
{
    Settings,
    Profiles,
    Flows,
    Ntfy,
    Projects,
    LastOpen,
}

public sealed class SyncedWatch : IDisposable
{
    public static TimeSpan Quiet { get; set; } = TimeSpan.FromMilliseconds(400);

    readonly IFileWatcher? _watcher;
    readonly Timer _timer;
    readonly Action<IReadOnlySet<SyncedKind>> _changed;
    readonly object _gate = new();
    HashSet<SyncedKind> _pending = [];
    bool _disposed;

    public SyncedWatch(string folder, Action<IReadOnlySet<SyncedKind>> changed, IFileWatch watch)
    {
        _changed = changed;
        _timer = new Timer(_ => Fire());
        try
        {
            Directory.CreateDirectory(folder);
            _watcher = watch.Watch(folder, subfolders: true);
            var root = folder;
            _watcher.Changed += c => { if (c.OldPath is not null) Saw(root, c.OldPath); Saw(root, c.Path); };
            _watcher.Lost += () => Note(Enum.GetValues<SyncedKind>().Where(k => k != SyncedKind.LastOpen));
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException or ArgumentException) { _watcher?.Dispose(); _watcher = null; }
    }

    public bool Watching => _watcher is not null;

    void Saw(string root, string path)
    {
        if (KindOf(System.IO.Path.GetRelativePath(root, path)) is { } kind && kind != SyncedKind.LastOpen) Note([kind]);
    }

    void Note(IEnumerable<SyncedKind> kinds)
    {
        lock (_gate)
        {
            if (_disposed) return;
            _pending.UnionWith(kinds);
            _timer.Change(Quiet, Timeout.InfiniteTimeSpan);
        }
    }

    void Fire()
    {
        HashSet<SyncedKind> kinds;
        lock (_gate)
        {
            if (_disposed || _pending.Count == 0) return;
            kinds = _pending;
            _pending = [];
        }
        try { _changed(kinds); }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException or InvalidOperationException) { }
    }

    public static SyncedKind? KindOf(string relative)
    {
        var parts = relative.Replace('\\', '/').Split('/', StringSplitOptions.RemoveEmptyEntries);
        if (parts.Length == 0 || parts.Any(p => p.Equals(".git", StringComparison.OrdinalIgnoreCase))) return null;
        var name = parts[^1];
        if (MineCopy.Is(name) || name.EndsWith('~')
            || new[] { ".incoming", ".tmp", ".lock", ".swp" }.Any(x => name.EndsWith(x, StringComparison.OrdinalIgnoreCase))) return null;
        if (parts[0].Equals("flows", StringComparison.OrdinalIgnoreCase)) return SyncedKind.Flows;
        if (parts.Length > 1) return null;
        return name.ToLowerInvariant() switch
        {
            "settings.json" => SyncedKind.Settings,
            "profiles.md" => SyncedKind.Profiles,
            "ntfy.json" => SyncedKind.Ntfy,
            "projects.json" => SyncedKind.Projects,
            "last-open.json" => SyncedKind.LastOpen,
            _ => null,
        };
    }

    public void Dispose()
    {
        lock (_gate)
        {
            if (_disposed) return;
            _disposed = true;
        }
        _watcher?.Dispose();
        _timer.Dispose();
    }
}
