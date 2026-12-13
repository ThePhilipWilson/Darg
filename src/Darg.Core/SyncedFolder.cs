namespace Darg.Core.Sync;

/// <summary>The instance's <c>synced/</c> folder (PER-0001, plan <c>docs/design/per-user-settings-sync.md</c>): what is about
/// the person rather than a project or this machine, which a private settings repo will carry between machines. It holds
/// <see cref="AppSettings"/>' <c>settings.json</c> (theme, Optimise tokens), <see cref="ModelProfiles"/>' <c>profiles.md</c>,
/// <see cref="FlowStore"/>'s shared <c>flows/</c> and <see cref="LastProject"/>'s <c>last-open.json</c> (PER-0005: the
/// project and section open last, on whichever machine), and nothing else of this machine's: a setting about the machine goes in
/// a file outside it. A plain folder until the settings repo is connected.</summary>
public static class SyncedFolder
{
    public const string Name = "synced";

    /// <summary>The synced folder of an instance (this one's by default).</summary>
    public static string Path(string? instanceFolder = null) =>
        System.IO.Path.Combine(instanceFolder ?? InstanceConfig.Folder(), Name);

    /// <summary>A file or folder in it.</summary>
    public static string File(string name, string? instanceFolder = null) => System.IO.Path.Combine(Path(instanceFolder), name);

    /// <summary>What <see cref="Migrate"/> moves in from the instance folder, by name: files, then folders.</summary>
    public static readonly IReadOnlyList<string> Files = ["settings.json", "profiles.md"];
    public static readonly IReadOnlyList<string> Folders = ["flows"];

    /// <summary>Moves the settings files from the instance folder into <c>synced/</c>, once: run at start, before anything
    /// reads them. A file already in <c>synced/</c> is never overwritten: one with the same contents makes the old one
    /// go, one that differs stays and the old one goes beside it as its <see cref="MineCopy"/> (<c>settings.mine.json</c>),
    /// which no reader takes. A flows folder's <c>.starters</c> list is merged, not copied beside. Nothing is left behind,
    /// so a second run moves nothing. An entry held open stays for the next start. Returns what moved, in a line, or "".</summary>
    public static string Migrate(string? instanceFolder = null)
    {
        var instance = instanceFolder ?? InstanceConfig.Folder();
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

    /// <summary>Lines from <see cref="MigrateEarly"/> not yet taken, by instance folder.</summary>
    static readonly System.Collections.Concurrent.ConcurrentDictionary<string, string> Early = new(StringComparer.OrdinalIgnoreCase);

    /// <summary><see cref="Migrate"/> run before the app reads its first setting (the theme, as the app starts), keeping what
    /// it says for <see cref="TakeMigrated"/> to put in the footer once the main view model is made.</summary>
    public static void MigrateEarly(string? instanceFolder = null)
    {
        var instance = Full(instanceFolder);
        if (Migrate(instance) is { Length: > 0 } line) Early[instance] = line;
    }

    /// <summary>What moved, for the footer: any line <see cref="MigrateEarly"/> kept for this instance (taken, so it shows
    /// once), then <see cref="Migrate"/> again, which moves what it didn't (a held file, or an instance it never saw).</summary>
    public static string TakeMigrated(string? instanceFolder = null)
    {
        var instance = Full(instanceFolder);
        Early.TryRemove(instance, out var early);
        var now = Migrate(instance);
        return string.Join(" ", new[] { early ?? "", now }.Where(s => s.Length > 0));
    }

    static string Full(string? instanceFolder) => System.IO.Path.GetFullPath(instanceFolder ?? InstanceConfig.Folder()).TrimEnd('\\', '/');

    /// <summary>PER-0002: instance.json's <c>push</c> (the ntfy server, topic and token) into <c>synced/ntfy.json</c>, and out of
    /// instance.json. A different <c>ntfy.json</c> already there stays, the old setting beside it as its .mine copy.</summary>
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

    /// <summary>One file into place: moved when nothing is there, deleted when what's there is the same, else beside it as a
    /// .mine copy (numbered past any copy already there).</summary>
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

/// <summary>What a file in <c>synced/</c> is to the app (PER-0007), so a change arriving while it runs is applied by the one
/// part that reads it.</summary>
public enum SyncedKind
{
    /// <summary><c>settings.json</c>: theme, Optimise tokens, idle close.</summary>
    Settings,
    /// <summary><c>profiles.md</c>: read as each agent starts, so nothing to apply.</summary>
    Profiles,
    /// <summary>A file in <c>flows/</c>.</summary>
    Flows,
    /// <summary><c>ntfy.json</c>: phone notifications.</summary>
    Ntfy,
    /// <summary><c>projects.json</c>: the synced project list (PER-0003).</summary>
    Projects,
    /// <summary><c>last-open.json</c>: read only as Darg starts, never applied while it runs (PER-0005).</summary>
    LastOpen,
}

/// <summary>Watches an instance's <c>synced/</c> folder (PER-0007) and says, once changes have stopped for <see cref="Quiet"/>,
/// which kinds of setting changed (<see cref="SyncedWatch.KindOf"/>), on a pool thread, so the app can read the files there
/// and apply them on the UI thread. Darg's own saves come through too, which the app takes as nothing to do when what's in
/// the file is what it already shows. <c>last-open.json</c>, conflicts' <c>.mine</c> copies, git's folder and half-written
/// files are never reported. A watcher that loses track (its buffer overflowed) reports every kind.</summary>
public sealed class SyncedWatch : IDisposable
{
    /// <summary>How long the folder must be still before a change is reported: a pull writes several files at once.</summary>
    public static TimeSpan Quiet { get; set; } = TimeSpan.FromMilliseconds(400);

    readonly FileSystemWatcher? _watcher;
    readonly Timer _timer;
    readonly Action<IReadOnlySet<SyncedKind>> _changed;
    readonly object _gate = new();
    HashSet<SyncedKind> _pending = [];
    bool _disposed;

    /// <summary>Starts watching <paramref name="folder"/> (made if it isn't there, so a first pull is seen).</summary>
    public SyncedWatch(string folder, Action<IReadOnlySet<SyncedKind>> changed)
    {
        _changed = changed;
        _timer = new Timer(_ => Fire());
        try
        {
            Directory.CreateDirectory(folder);
            _watcher = new FileSystemWatcher(folder)
            {
                IncludeSubdirectories = true,
                NotifyFilter = NotifyFilters.FileName | NotifyFilters.DirectoryName | NotifyFilters.LastWrite | NotifyFilters.Size,
            };
            var root = folder;
            _watcher.Changed += (_, e) => Saw(root, e.FullPath);
            _watcher.Created += (_, e) => Saw(root, e.FullPath);
            _watcher.Deleted += (_, e) => Saw(root, e.FullPath);
            _watcher.Renamed += (_, e) => { Saw(root, e.OldFullPath); Saw(root, e.FullPath); };
            _watcher.Error += (_, _) => Note(Enum.GetValues<SyncedKind>().Where(k => k != SyncedKind.LastOpen));
            _watcher.EnableRaisingEvents = true;
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException or ArgumentException) { _watcher?.Dispose(); _watcher = null; }
    }

    /// <summary>Whether the folder is being watched (false when it couldn't be made or watched).</summary>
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

    /// <summary>What a path in <c>synced/</c> (relative to it, either slash) is, or null for one nothing reads: git's own
    /// folder, a conflict's <see cref="MineCopy"/>, a file being written (<c>.incoming</c>, <c>.tmp</c>, <c>.lock</c>, <c>~</c>),
    /// and anything else in there (chats, previews). The <c>flows</c> folder itself counts, for a pull that adds or removes it.</summary>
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
