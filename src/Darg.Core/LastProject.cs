using System.Text.Json;
using System.Text.Json.Serialization;

namespace Darg.Core.Projects;

/// <summary>Where the person was last: a project and its section (PER-0005), the machine it was on and when.</summary>
public sealed record LastOpen(
    [property: JsonPropertyName("project")] string Project,
    [property: JsonPropertyName("section")] string? Section,
    [property: JsonPropertyName("machine")] string? Machine,
    [property: JsonPropertyName("time")] DateTime At)
{
    /// <summary>The same place, whoever was there and whenever.</summary>
    public bool SamePlace(LastOpen? other) => other is not null
        && string.Equals(Project, other.Project, StringComparison.OrdinalIgnoreCase) && string.Equals(Section, other.Section, StringComparison.Ordinal);
}

/// <summary>The project and section that were on screen last, so the app opens to them again, on this machine or the other
/// (PER-0005). This machine's is <c>last-project</c> in the instance folder (the project's id, then the section on a line of
/// its own; a file from before PER-0005 has only the id), written on every change and kept out of instance.json, which
/// people and Fettle edit: switching tabs shouldn't rewrite their file under them. The one that travels is
/// <c>synced/last-open.json</c> (project, section, machine name, time), written by <see cref="LastOpenSaver"/> at most once
/// every 30 seconds and on close, so tab flicking doesn't make commits. At start the newer of the two wins; it is never
/// applied while the app runs.</summary>
public static class LastProject
{
    public static string FilePath(string instanceFolder) => Path.Combine(instanceFolder, "last-project");

    /// <summary>The synced file's name in <see cref="SyncedFolder"/>.</summary>
    public const string SyncedName = "last-open.json";

    public static string SyncedPath(string instanceFolder) => SyncedFolder.File(SyncedName, instanceFolder);

    static readonly JsonSerializerOptions Json = new() { WriteIndented = true };

    /// <summary>This machine's last place, timed by the file's last write; null when there is none or it can't be read.</summary>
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

    /// <summary>The synced file's place; null when there is none, it can't be read or names no project.</summary>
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

    /// <summary>The newer of this machine's place and the synced one (the synced one on a tie); null with neither.</summary>
    public static LastOpen? Newest(IFileStore files, string instanceFolder)
    {
        var here = ReadHere(files, instanceFolder);
        var synced = ReadSynced(files, instanceFolder);
        if (here is null) return synced;
        if (synced is null) return here;
        return synced.At >= here.At ? synced : here;
    }

    /// <summary>The project id of <see cref="Newest"/>, or null.</summary>
    public static string? Read(IFileStore files, string instanceFolder) => Newest(files, instanceFolder)?.Project;

    /// <summary>Notes this machine's project, with no section.</summary>
    public static void Write(IFileStore files, string? projectId, string instanceFolder) => WritePlace(files, projectId, null, instanceFolder);

    /// <summary>Notes this machine's place. The file's write time is when the person got there, so a place the file
    /// already holds is stamped now too: else coming back to it after a start opened the other machine's place would leave
    /// this one looking older than it is.</summary>
    public static void WritePlace(IFileStore files, string? projectId, string? section, string instanceFolder)
    {
        if (string.IsNullOrWhiteSpace(projectId)) return;
        try
        {
            var path = FilePath(instanceFolder);
            var text = section is { Length: > 0 } ? projectId + "\n" + section : projectId;
            files.WriteAllText(path, text); // writing a place the file already holds too is what stamps it now
        }
        catch (IOException) { } // a missed save only means opening on another project next time
        catch (UnauthorizedAccessException) { }
    }

    /// <summary>Writes the synced file. False when it couldn't be written.</summary>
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

    /// <summary>The project among <paramref name="projects"/> that was on screen last (<see cref="Newest"/>; ids compare
    /// ignoring case), else the first one; null when there are none.</summary>
    public static T? Pick<T>(IReadOnlyList<T> projects, Func<T, string> id, IFileStore files, string instanceFolder) where T : class =>
        Find(projects, id, Read(files, instanceFolder)) ?? projects.FirstOrDefault();

    /// <summary>The project with this id (ignoring case), or null.</summary>
    public static T? Find<T>(IReadOnlyList<T> projects, Func<T, string> id, string? projectId) where T : class =>
        projectId is null ? null : projects.FirstOrDefault(p => string.Equals(id(p), projectId, StringComparison.OrdinalIgnoreCase));
}

/// <summary>Writes <c>synced/last-open.json</c> as the place changes (PER-0005): the first change at once, then at most once
/// every <see cref="Every"/> (a change meanwhile waits for the time to come round, and only the last one is written), and
/// what is still waiting on <see cref="Flush"/> (the app closing). This machine's <c>last-project</c> is written on every
/// change, as before. Thread-safe: a waiting write is made on a timer thread.</summary>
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

    /// <summary>How many times the synced file has been written.</summary>
    public int Writes { get; private set; }

    /// <param name="startedOn">Where the app opened: not a change, so not written until the person moves.</param>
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

    /// <summary>The person is now on this project and section.</summary>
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
            _waiting = place.SamePlace(_written) ? null : place; // back where the file already says: nothing to write
            if (_waiting is not null && !wasWaiting) _timer.Change(due, Timeout.InfiniteTimeSpan);
        }
    }

    /// <summary>Writes what is waiting now (the app is closing).</summary>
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
            // Held (a sync round, a virus scan): tried again a period on, at the next change or on close, whichever first.
            _waiting = place;
            _timer.Change(Every, Timeout.InfiniteTimeSpan);
            return;
        }
        _written = place;
        _lastWrite = _time.GetUtcNow().UtcDateTime;
        Writes++;
    }

    /// <summary>Stops the timer without writing (call <see cref="Flush"/> first to keep what waits).</summary>
    public void Dispose()
    {
        lock (_lock) { _disposed = true; _waiting = null; }
        _timer.Dispose();
    }
}
