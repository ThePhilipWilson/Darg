using System.Text.Json;
using System.Text.Json.Serialization;
using Darg.Core.Agents.Adapters;

namespace Darg.Core.Agents;

public sealed class ItemRecord
{
    public string Kind { get; set; } = "";
    public string Text { get; set; } = "";
    public bool Bad { get; set; }
    public string? Name { get; set; }
    public string? Summary { get; set; }
    public string? ImagePath { get; set; }
    public string? Removed { get; set; }
    public string? Added { get; set; }
    public string? Preview { get; set; }
    public string? Result { get; set; }
    public List<string>? Images { get; set; }
    public string? ImageCopy { get; set; }
    public List<string?>? ImageCopies { get; set; }
    public MachineMark? Machine { get; set; }

    internal ItemRecord Copy() => (ItemRecord)MemberwiseClone();

    internal bool HasPictures => ImagePath is not null || Images is not null || ImageCopy is not null || ImageCopies is not null;

    internal ItemRecord MapPictures(Func<string, string> f)
    {
        var c = Copy();
        if (c.ImagePath is not null) c.ImagePath = f(c.ImagePath);
        if (c.Images is not null) c.Images = c.Images.Select(f).ToList();
        if (c.ImageCopy is not null) c.ImageCopy = f(c.ImageCopy);
        if (c.ImageCopies is not null) c.ImageCopies = c.ImageCopies.Select(x => x is null ? null : f(x)).ToList();
        return c;
    }
}

public static class AgentPurposes
{
    public const string Chat = "chat", Work = "work", Qa = "qa", Improve = "improve", Rework = "rework", Flow = "flow",
        Plan = "plan";
}

public sealed class AgentRecord
{
    public string Id { get; set; } = "";
    public string Name { get; set; } = "";
    public string Cwd { get; set; } = "";
    public string? CardId { get; set; }
    public string? Purpose { get; set; }
    public string? Project { get; set; }
    public string? Plan { get; set; }
    public string? SessionId { get; set; }
    public List<string> Args { get; set; } = [];
    public string? Model { get; set; }
    public string? Effort { get; set; }
    public string? Mode { get; set; }
    public bool ModelByHand { get; set; }
    public bool EffortByHand { get; set; }
    public bool NoHooks { get; set; }
    public bool NoMcp { get; set; }
    public DateTimeOffset? ContinueAt { get; set; }
    public bool AutoResumed { get; set; }
    public string? Pending { get; set; }
    public MachineMark? Machine { get; set; }
    public DateTimeOffset? TurnStarted { get; set; }
    public DateTime Created { get; set; }
    public DateTime Updated { get; set; }
    public List<ItemRecord> Items { get; set; } = [];

    public AgentRecord Clone()
    {
        var c = (AgentRecord)MemberwiseClone();
        c.Args = [.. Args];
        c.Items = [.. Items];
        return c;
    }
}

public static class AgentStore
{
    static readonly JsonSerializerOptions Json = new()
    {
        PropertyNamingPolicy = JsonNamingPolicy.CamelCase, WriteIndented = true, PropertyNameCaseInsensitive = true,
        DefaultIgnoreCondition = JsonIgnoreCondition.WhenWritingNull,
    };

    public const string AgentFile = "agent.json", ChatFile = "chat.json";
    public const string NoProject = "~bench";

    public sealed record Place(string Instance, string? ProjectId, bool Chats, string? Home = null);
    static readonly System.Collections.Concurrent.ConcurrentDictionary<string, Place> Places = new(StringComparer.OrdinalIgnoreCase);

    public static string Folder(string projectId, string instanceFolder, string? home, IFileStore? files = null)
    {
        var instance = instanceFolder;
        return Known(Path.Combine(ProjectData.Root(projectId, instance, files), "agents"), new Place(instance, projectId, false, home));
    }

    public static string ChatsFolder(string? projectId, string instanceFolder, string? home, IFileStore? files = null)
    {
        var instance = instanceFolder;
        var folder = projectId is null ? SyncedFolder.File("chats", instance) : Path.Combine(ProjectData.Root(projectId, instance, files), "chats");
        return Known(folder, new Place(instance, projectId, true, home));
    }

    public static List<string> ChatFolders(IEnumerable<string> projectIds, string instanceFolder, string? home)
    {
        var instance = instanceFolder;
        return projectIds.Select(id => ChatsFolder(id, instance, home)).Append(ChatsFolder(null, instance, home))
            .Distinct(StringComparer.OrdinalIgnoreCase).ToList();
    }

    public static List<AgentRecord> ListAll(IEnumerable<string> folders) =>
        folders.SelectMany(f => List(f)).GroupBy(r => r.Id).Select(g => g.First()).OrderByDescending(r => r.Updated).ToList();

    public static string LegacyFolder(string projectId, string instanceFolder) =>
        Path.Combine(instanceFolder, "agents", projectId);

    static string Known(string folder, Place place)
    {
        Places[Key(folder)] = place.Home is null && Places.TryGetValue(Key(folder), out var had) ? place with { Home = had.Home } : place;
        return folder;
    }

    static string Key(string folder) => Path.TrimEndingDirectorySeparator(Path.GetFullPath(folder));

    public static Place? PlaceOf(string folder) => Places.TryGetValue(Key(folder), out var p) ? p : null;

    static string FileName(string folder) =>
        PlaceOf(folder) is { } p ? (p.Chats ? ChatFile : AgentFile)
        : Path.GetFileName(Key(folder)) is "chats" or NoProject ? ChatFile : AgentFile;

    public static bool IsRecordChange(string folder, string path)
    {
        try
        {
            var full = Path.TrimEndingDirectorySeparator(Path.GetFullPath(path));
            var parent = Path.GetDirectoryName(full);
            if (string.Equals(parent, Key(folder), StringComparison.OrdinalIgnoreCase)) return true;
            return string.Equals(Path.GetFileName(full), FileName(folder), StringComparison.OrdinalIgnoreCase)
                && string.Equals(Path.GetDirectoryName(parent), Key(folder), StringComparison.OrdinalIgnoreCase);
        }
        catch (Exception e) when (e is ArgumentException or PathTooLongException or NotSupportedException) { return false; }
    }

    public static string AgentFolder(string folder, string id) => Path.Combine(folder, Safe(id));

    public static string PicturesFolder(string folder, string id) => AgentPictures.Folder(AgentFolder(folder, id));

    static IFileStore Disk(IFileStore? files) => files ?? AgentStoreSeams.Files;

    public static void Move(IFileStore files, string from, string to, AgentRecord r, bool now = false, IAgentStoreProbe? probe = null)
    {
        var (was, there) = (AgentFolder(from, r.Id), AgentFolder(to, r.Id));
        AgentPictures.Move(files, was, there);
        AgentPictures.Rebase(r, was, there);
        Save(to, r, files: files);
        if (now) DeleteNow(from, r.Id, probe, files); else Delete(from, r.Id, probe, files);
    }

    public static string PathOf(string folder, string id) => Path.Combine(AgentFolder(folder, id), FileName(folder));

    static string Safe(string id)
    {
        var s = FileNames.Safe(id).Replace('/', '_').Replace(Path.DirectorySeparatorChar, '_');
        return s is "" or "." or ".." ? "_" : s;
    }

    public static void Save(string folder, AgentRecord r, PathTokens? tokens = null, IAgentStoreProbe? probe = null, IFileStore? files = null)
    {
        files = Disk(files);
        var path = PathOf(folder, r.Id);
        tokens ??= PathTokens.ForStore(folder, PlaceOf(folder)?.Home, files);
        lock (Gate)
        {
            Waiting.Remove(path);
            Deleted.Remove(path);
            if (_inHand == path) { Queue(path, r, tokens, folder, probe, files); return; }
        }
        Write(files, path, r, tokens);
    }

    static void Write(IFileStore files, string path, AgentRecord r, PathTokens tokens)
    {
        Task? going;
        lock (Gate) going = Going.GetValueOrDefault(Path.GetFullPath(path));
        try { going?.Wait(); } catch (AggregateException) { }
        files.CreateDirectory(Path.GetDirectoryName(path)!);
        var tmp = path + ".tmp";
        files.WriteAllText(tmp, JsonSerializer.Serialize(tokens.Tokenise(r), Json));
        var full = Path.GetFullPath(path);
        if (FileStamp.Of(tmp, files) is { } stamp) Written[full] = (stamp, r.Clone());
        else Written.TryRemove(full, out _);
        files.Move(tmp, path, overwrite: true);
    }


    static readonly System.Collections.Concurrent.ConcurrentDictionary<string, (FileStamp Stamp, AgentRecord Record)> Written =
        new(StringComparer.OrdinalIgnoreCase);

    internal static AgentRecord? TakeWritten(string file, FileStamp stamp, DateTime now)
    {
        var key = Path.GetFullPath(file);
        if (!Written.TryGetValue(key, out var mine)) return null;
        if (mine.Stamp != stamp) { Written.TryRemove(KeyValuePair.Create(key, mine)); return null; }
        if (stamp.Settled(now)) Written.TryRemove(KeyValuePair.Create(key, mine));
        return mine.Record.Clone();
    }

    public static AgentRecord? Read(string file, PathTokens tokens, IAgentStoreProbe? probe = null, IFileStore? files = null)
    {
        probe?.Read(file);
        try { return JsonSerializer.Deserialize<AgentRecord>(Disk(files).ReadAllText(file), Json) is { Id.Length: > 0 } r ? tokens.Expand(r) : null; }
        catch (Exception e) when (e is JsonException or IOException or UnauthorizedAccessException) { return null; }
    }

    public static List<AgentRecord> List(string folder, PathTokens? tokens = null, StoreCache? cache = null, IAgentStoreProbe? probe = null, IFileStore? files = null)
    {
        files = Disk(files);
        Dictionary<string, AgentRecord> pending = new(StringComparer.OrdinalIgnoreCase);
        HashSet<string> deleted = new(StringComparer.OrdinalIgnoreCase);
        lock (Gate)
        {
            foreach (var (path, w) in Waiting) if (In(folder, path)) pending[Path.GetFullPath(path)] = w.Record;
            if (_inHand is { } p && _inHandRecord is { } h && In(folder, p) && !Deleted.Contains(p)) pending.TryAdd(Path.GetFullPath(p), h);
            foreach (var d in Deleted) if (In(folder, d)) deleted.Add(Path.GetFullPath(d));
            foreach (var d in Going.Keys) if (In(folder, d)) deleted.Add(d);
        }
        var list = pending.Values.Select(Copy).ToList();
        if (!files.DirectoryExists(folder)) return list.OrderByDescending(r => r.Updated).ToList();
        tokens ??= PathTokens.ForStore(folder, PlaceOf(folder)?.Home, files);
        var name = FileName(folder);
        var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        foreach (var dir in files.Folders(folder))
        {
            var full = Path.GetFullPath(Path.Combine(dir, name));
            seen.Add(full);
            if (pending.ContainsKey(full) || deleted.Contains(full) || !files.Exists(full)) continue;
            if ((cache is null ? Read(full, tokens, probe, files) : cache.Get(full, tokens)) is { } r) list.Add(r);
        }
        cache?.KeepOnly(folder, seen);
        return list.OrderByDescending(r => r.Updated).ToList();
    }

    public static void Delete(string folder, string id, IAgentStoreProbe? probe = null, IFileStore? files = null)
    {
        files = Disk(files);
        var path = PathOf(folder, id);
        var full = Path.GetFullPath(path);
        lock (Gate)
        {
            Waiting.Remove(path);
            if (_inHand == path) Deleted.Add(path);
            Task? delete = null;
            delete = Task.Factory.StartNew(() =>
            {
                try { DeleteFolder(files, path, probe: probe); }
                finally
                {
                    lock (Gate)
                    {
                        Deleting.Remove(delete!);
                        if (Going.TryGetValue(full, out var g) && g == delete) Going.Remove(full);
                    }
                }
            }, CancellationToken.None, TaskCreationOptions.LongRunning, TaskScheduler.Default);
            Deleting.Add(delete);
            Going[full] = delete;
        }
    }

    public static void DeleteNow(string folder, string id, IAgentStoreProbe? probe = null, IFileStore? files = null)
    {
        var path = PathOf(folder, id);
        lock (Gate)
        {
            Waiting.Remove(path);
            if (_inHand == path) Deleted.Add(path);
        }
        DeleteFolder(Disk(files), path, NowRetries, probe);
    }

    static readonly TimeSpan?[] NowRetries = [TimeSpan.FromMilliseconds(50), TimeSpan.FromMilliseconds(200),
        TimeSpan.FromMilliseconds(500), TimeSpan.FromSeconds(1), TimeSpan.FromSeconds(2), null];

    static readonly HashSet<Task> Deleting = [];

    static readonly Dictionary<string, Task> Going = new(StringComparer.OrdinalIgnoreCase);

    internal static bool IsGoing(string folder, string id)
    {
        lock (Gate) return Going.ContainsKey(Path.GetFullPath(PathOf(folder, id)));
    }

    public static List<string> RenumberCard(string folder, string from, string to, IFileStore? files = null)
    {
        files = Disk(files);
        var changed = new List<string>();
        lock (Gate)
            foreach (var (_, w) in Waiting)
                if (string.Equals(w.Record.CardId, from, StringComparison.OrdinalIgnoreCase)) w.Record.CardId = to;
        if (!files.DirectoryExists(folder)) return changed;
        foreach (var dir in files.Folders(folder))
        {
            var file = Path.Combine(dir, AgentFile);
            try
            {
                if (!files.Exists(file) || System.Text.Json.Nodes.JsonNode.Parse(files.ReadAllText(file)) is not System.Text.Json.Nodes.JsonObject json) continue;
                var key = json.Select(p => p.Key).FirstOrDefault(k => k.Equals("cardId", StringComparison.OrdinalIgnoreCase));
                if (key is null || !string.Equals((string?)json[key], from, StringComparison.OrdinalIgnoreCase)) continue;
                json[key] = to;
                var tmp = file + ".tmp";
                files.WriteAllText(tmp, json.ToJsonString(Json));
                files.Move(tmp, file, overwrite: true);
                changed.Add(file);
            }
            catch (Exception e) when (e is JsonException or IOException or UnauthorizedAccessException or InvalidOperationException) { }
        }
        return changed;
    }

    static void DeleteFolder(IFileStore files, string file, TimeSpan?[]? retries = null, IAgentStoreProbe? probe = null)
    {
        var dir = Path.GetDirectoryName(file)!;
        probe?.BeforeDelete(file);
        Written.TryRemove(Path.GetFullPath(file), out _);
        DargSync.Deleting(dir);
        foreach (var pause in retries ?? DeleteRetries)
        {
            try { if (files.DirectoryExists(dir)) files.DeleteTree(dir); return; }
            catch (Exception e) when (e is IOException or UnauthorizedAccessException)
            {
                if (pause is null) break;
                Pause(probe, pause.Value);
            }
        }
        try { if (files.Exists(file)) files.Delete(file); } catch (Exception e) when (e is IOException or UnauthorizedAccessException) { }
    }

    static void Pause(IAgentStoreProbe? probe, TimeSpan span) => Task.Delay(span, probe?.Clock ?? TimeProvider.System).Wait();

    static readonly TimeSpan?[] DeleteRetries = [TimeSpan.FromMilliseconds(50), TimeSpan.FromMilliseconds(200), TimeSpan.FromMilliseconds(500), null];

    internal static bool In(string folder, string path) =>
        string.Equals(Path.GetDirectoryName(Path.GetDirectoryName(Path.GetFullPath(path))), Key(folder), StringComparison.OrdinalIgnoreCase);

    static AgentRecord Copy(AgentRecord r) => r.Clone();


    static readonly object Gate = new();
    static readonly Dictionary<string, (AgentRecord Record, PathTokens? Tokens, string Folder, IAgentStoreProbe? Probe, IFileStore Files)> Waiting = [];
    static readonly HashSet<string> Deleted = new(StringComparer.OrdinalIgnoreCase);
    static Task _writer = Task.CompletedTask;
    static bool _writing;
    static string? _inHand;
    static AgentRecord? _inHandRecord;

    public static void SaveLater(string folder, AgentRecord r, PathTokens? tokens = null, IAgentStoreProbe? probe = null, IFileStore? files = null)
    {
        var path = PathOf(folder, r.Id);
        lock (Gate)
        {
            Deleted.Remove(path);
            Queue(path, r, tokens, folder, probe, Disk(files));
        }
    }

    static void Queue(string path, AgentRecord r, PathTokens? tokens, string folder, IAgentStoreProbe? probe, IFileStore files)
    {
        Waiting[path] = (r, tokens, folder, probe, files);
        if (_writing) return;
        _writing = true;
        _writer = Task.Factory.StartNew(WriteWaiting, CancellationToken.None, TaskCreationOptions.LongRunning, TaskScheduler.Default);
    }

    static void WriteWaiting()
    {
        try { WriteAll(); }
        catch (Exception)
        {
            lock (Gate)
            {
                _inHand = null; _inHandRecord = null;
                if (Waiting.Count == 0) _writing = false;
                else _writer = Task.Factory.StartNew(WriteWaiting, CancellationToken.None, TaskCreationOptions.LongRunning, TaskScheduler.Default);
            }
        }
    }

    static PathTokens Tokens(string folder, IAgentStoreProbe? probe, IFileStore files)
    {
        probe?.Tokens(folder);
        return PathTokens.ForStore(folder, PlaceOf(folder)?.Home, files);
    }

    static void WriteTrying(IFileStore files, string path, AgentRecord r, PathTokens tokens, IAgentStoreProbe? probe)
    {
        foreach (var pause in WriteRetries)
        {
            try { probe?.BeforeAttempt(path); Write(files, path, r, tokens); return; }
            catch (Exception e) when (e is IOException or UnauthorizedAccessException)
            {
                if (pause is null) return;
                Pause(probe, pause.Value);
            }
            catch (Exception) { return; }
        }
    }

    static readonly TimeSpan?[] WriteRetries = [TimeSpan.FromMilliseconds(50), TimeSpan.FromMilliseconds(200), TimeSpan.FromMilliseconds(500), TimeSpan.FromSeconds(1), TimeSpan.FromSeconds(2), null];

    static void WriteAll()
    {
        while (true)
        {
            AgentRecord r;
            PathTokens? tokens;
            string path, folder;
            IAgentStoreProbe? probe;
            IFileStore files;
            lock (Gate)
            {
                if (Waiting.Count == 0) { _writing = false; _inHand = null; _inHandRecord = null; return; }
                (path, (r, tokens, folder, probe, files)) = Waiting.First();
                Waiting.Remove(path);
                _inHand = path;
                _inHandRecord = r;
            }
            probe?.BeforeWrite(path);
            bool dropped;
            lock (Gate) dropped = Deleted.Contains(path);
            if (!dropped) WriteTrying(files, path, r, tokens ?? Tokens(folder, probe, files), probe);
            while (true)
            {
                bool deleted;
                lock (Gate)
                {
                    deleted = Deleted.Remove(path);
                    if (!deleted) { _inHand = null; _inHandRecord = null; }
                }
                if (!deleted) break;
                DeleteFolder(files, path, probe: probe);
            }
        }
    }

    public static void Flush(TimeSpan? timeout = null)
    {
        SessionCarry.Flush(timeout);
        var clock = System.Diagnostics.Stopwatch.StartNew();
        var limit = timeout ?? TimeSpan.FromSeconds(10);
        while (true)
        {
            Task writer;
            lock (Gate) writer = _writer;
            var wait = limit - clock.Elapsed;
            if (wait <= TimeSpan.Zero) break;
            try { if (!writer.Wait(wait)) break; } catch (AggregateException) { }
            lock (Gate) if (ReferenceEquals(writer, _writer)) break;
        }
        var left = limit - clock.Elapsed;
        if (left > TimeSpan.Zero) FlushDeletes(left);
    }

    public static bool FlushDeletes(TimeSpan? timeout = null)
    {
        Task[] deletes;
        lock (Gate) deletes = [.. Deleting];
        try { return deletes.Length == 0 || Task.WaitAll(deletes, timeout ?? TimeSpan.FromSeconds(10)); }
        catch (AggregateException) { return true; }
    }
}

public readonly record struct FileStamp(long Length, DateTime WrittenUtc)
{
    public bool Settled(DateTime nowUtc) => nowUtc - WrittenUtc > CardFileCache.Racy;

    public static FileStamp? Of(string path, IFileStore? files = null)
    {
        files ??= AgentStoreSeams.Files;
        try
        {
            if (!files.Exists(path)) return null;
            var (length, ticks) = files.Stamp(path);
            return new FileStamp(length, new DateTime(ticks, DateTimeKind.Utc));
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException or ArgumentException or NotSupportedException) { return null; }
    }
}

public sealed class StoreCache(IAgentStoreProbe? probe = null, IFileStore? files = null, TimeProvider? clock = null)
{
    readonly object _gate = new();
    readonly Dictionary<string, (FileStamp Stamp, bool Trusted, AgentRecord Record)> _files = new(StringComparer.OrdinalIgnoreCase);

    internal AgentRecord? Get(string file, PathTokens tokens)
    {
        if (FileStamp.Of(file, files) is not { } stamp)
        {
            lock (_gate) _files.Remove(file);
            return null;
        }
        var now = (clock ?? TimeProvider.System).GetUtcNow().UtcDateTime;
        var r = AgentStore.TakeWritten(file, stamp, now);
        if (r is null)
        {
            lock (_gate)
                if (_files.TryGetValue(file, out var c) && c.Stamp == stamp && c.Trusted) return c.Record.Clone();
            r = AgentStore.Read(file, tokens, probe, files);
        }
        lock (_gate)
        {
            if (r is null) { _files.Remove(file); return null; }
            _files[file] = (stamp, stamp.Settled(now), r);
        }
        return r.Clone();
    }

    internal void KeepOnly(string folder, HashSet<string> seen)
    {
        lock (_gate)
            foreach (var f in _files.Keys.Where(f => AgentStore.In(folder, f) && !seen.Contains(f)).ToList()) _files.Remove(f);
    }
}

public interface IAgentStoreProbe
{
    TimeProvider Clock => TimeProvider.System;
    void Read(string file) { }
    void BeforeWrite(string path) { }
    void BeforeDelete(string file) { }
    void Tokens(string folder) { }
    void BeforeAttempt(string path) { }
}