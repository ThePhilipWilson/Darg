using System.Text.Json;
using System.Text.Json.Serialization;

namespace Darg.Core.Projects;

public sealed record LastOpen(
    [property: JsonPropertyName("project")] string Project,
    [property: JsonPropertyName("section")] string? Section,
    [property: JsonPropertyName("machine")] string? Machine,
    [property: JsonPropertyName("time")] DateTime At)
{
    public bool SamePlace(LastOpen? other) => other is not null
        && string.Equals(Project, other.Project, StringComparison.OrdinalIgnoreCase) && string.Equals(Section, other.Section, StringComparison.Ordinal);
}

public static class LastProject
{
    public static string FilePath(string instanceFolder) => Path.Combine(instanceFolder, "last-project");

    public const string SyncedName = "last-open.json";

    public static string SyncedPath(string instanceFolder) => SyncedFolder.File(SyncedName, instanceFolder);

    static readonly JsonSerializerOptions Json = new() { WriteIndented = true };

    public static LastOpen? ReadHere(IFileStore files, string instanceFolder)
    {
        try
        {
            var path = FilePath(instanceFolder);
            if (!files.Exists(path)) return null;
            var lines = files.ReadAllLines(path).Select(l => l.Trim()).ToList();
            if (lines.Count == 0 || lines[0].Length == 0) return null;
            var section = lines.Count > 1 && lines[1].Length > 0 ? lines[1] : null;
            return new LastOpen(lines[0], section, null, files.LastWriteTime(path).ToUniversalTime());
        }
        catch (IOException) { return null; }
        catch (UnauthorizedAccessException) { return null; }
    }

    public static LastOpen? ReadSynced(IFileStore files, string instanceFolder)
    {
        try
        {
            var path = SyncedPath(instanceFolder);
            if (!files.Exists(path)) return null;
            var read = JsonSerializer.Deserialize<LastOpen>(files.ReadAllText(path), Json);
            return read is { Project.Length: > 0 } ? read with { At = read.At.ToUniversalTime() } : null;
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException or JsonException or NotSupportedException) { return null; }
    }

    public static LastOpen? Newest(IFileStore files, string instanceFolder)
    {
        var here = ReadHere(files, instanceFolder);
        var synced = ReadSynced(files, instanceFolder);
        if (here is null) return synced;
        if (synced is null) return here;
        return synced.At >= here.At ? synced : here;
    }

    public static string? Read(IFileStore files, string instanceFolder) => Newest(files, instanceFolder)?.Project;

    public static void Write(IFileStore files, string? projectId, string instanceFolder) => WritePlace(files, projectId, null, instanceFolder);

    public static void WritePlace(IFileStore files, string? projectId, string? section, string instanceFolder)
    {
        if (string.IsNullOrWhiteSpace(projectId)) return;
        try
        {
            var path = FilePath(instanceFolder);
            var text = section is { Length: > 0 } ? projectId + "\n" + section : projectId;
            files.WriteAllText(path, text);
        }
        catch (IOException) { }
        catch (UnauthorizedAccessException) { }
    }

    public static bool WriteSynced(IFileStore files, LastOpen place, string instanceFolder)
    {
        try
        {
            var path = SyncedPath(instanceFolder);
            var temp = path + ".tmp";
            files.WriteAllText(temp, JsonSerializer.Serialize(place with { At = place.At.ToUniversalTime() }, Json));
            files.Move(temp, path, overwrite: true);
            return true;
        }
        catch (IOException) { return false; }
        catch (UnauthorizedAccessException) { return false; }
    }

    public static T? Pick<T>(IReadOnlyList<T> projects, Func<T, string> id, IFileStore files, string instanceFolder) where T : class =>
        Find(projects, id, Read(files, instanceFolder)) ?? projects.FirstOrDefault();

    public static T? Find<T>(IReadOnlyList<T> projects, Func<T, string> id, string? projectId) where T : class =>
        projectId is null ? null : projects.FirstOrDefault(p => string.Equals(id(p), projectId, StringComparison.OrdinalIgnoreCase));
}

public sealed class LastOpenSaver : IDisposable
{
    public static readonly TimeSpan DefaultEvery = TimeSpan.FromSeconds(30);

    readonly IFileStore _files;
    readonly TimeProvider _time;
    readonly string _instance;
    readonly string _machine;
    readonly object _lock = new();
    readonly ITimer _timer;
    LastOpen? _written;
    LastOpen? _waiting;
    DateTime _lastWrite = DateTime.MinValue;
    bool _disposed;

    public TimeSpan Every { get; }

    public int Writes { get; private set; }

    public LastOpenSaver(IFileStore files, TimeProvider time, LastOpen? startedOn, string instanceFolder, string machineName, TimeSpan? every = null)
    {
        _files = files;
        _time = time;
        _instance = instanceFolder;
        _machine = machineName;
        _written = startedOn;
        Every = every ?? DefaultEvery;
        _timer = time.CreateTimer(_ => WriteWaiting(), null, Timeout.InfiniteTimeSpan, Timeout.InfiniteTimeSpan);
    }

    public void Note(string? projectId, string? section)
    {
        if (string.IsNullOrWhiteSpace(projectId)) return;
        LastProject.WritePlace(_files, projectId, section, _instance);
        var place = new LastOpen(projectId, section, _machine, _time.GetUtcNow().UtcDateTime);
        lock (_lock)
        {
            if (_disposed) return;
            if (place.SamePlace(_waiting ?? _written)) return;
            var due = _lastWrite + Every - _time.GetUtcNow().UtcDateTime;
            if (due <= TimeSpan.Zero) { _waiting = null; Write(place); return; }
            var wasWaiting = _waiting is not null;
            _waiting = place.SamePlace(_written) ? null : place;
            if (_waiting is not null && !wasWaiting) _timer.Change(due, Timeout.InfiniteTimeSpan);
        }
    }

    public void Flush()
    {
        lock (_lock) { if (!_disposed) WriteWaiting(); }
    }

    void WriteWaiting()
    {
        lock (_lock)
        {
            if (_disposed || _waiting is not { } place) return;
            _waiting = null;
            Write(place);
        }
    }

    void Write(LastOpen place)
    {
        if (!LastProject.WriteSynced(_files, place, _instance))
        {
            _waiting = place;
            _timer.Change(Every, Timeout.InfiniteTimeSpan);
            return;
        }
        _written = place;
        _lastWrite = _time.GetUtcNow().UtcDateTime;
        Writes++;
    }

    public void Dispose()
    {
        lock (_lock) { _disposed = true; _waiting = null; }
        _timer.Dispose();
    }
}
