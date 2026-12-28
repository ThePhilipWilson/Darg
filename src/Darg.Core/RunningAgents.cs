using System.Collections.Concurrent;
using System.Text.Json;
using System.Text.Json.Serialization;

namespace Darg.Core.Agents;

public sealed class RunningEntry
{
    public string Id { get; set; } = "";
    public string Project { get; set; } = "";
    public string ProjectName { get; set; } = "";
    public string Name { get; set; } = "";
    public string? Card { get; set; }
    public string? Purpose { get; set; }
    public string? Session { get; set; }
    public string Cwd { get; set; } = "";
    public string Prompt { get; set; } = "";
    public DateTimeOffset Since { get; set; }
    public AgentRecord? Record { get; set; }
    public DateTimeOffset? CarriedOn { get; set; }
}

public sealed class RunningAgents
{
    public const string FileName = "running-agents.json", WasFileName = "was-running.json";
    public const int PromptLength = 2000;

    static readonly JsonSerializerOptions Json = new()
    {
        PropertyNamingPolicy = JsonNamingPolicy.CamelCase, WriteIndented = true, PropertyNameCaseInsensitive = true,
        DefaultIgnoreCondition = JsonIgnoreCondition.WhenWritingNull,
    };
    static readonly ConcurrentDictionary<string, RunningAgents> Opened = new(StringComparer.OrdinalIgnoreCase);

    readonly string _folder;
    readonly IFileStore _files;
    readonly object _gate = new();
    readonly Dictionary<string, RunningEntry> _now = new(StringComparer.Ordinal);
    readonly List<RunningEntry> _was;
    bool _frozen;
    readonly BurstWriter _writer;
    string? _runningText, _wasText;
    int _runningWrites, _wasWrites;

    RunningAgents(string folder, IFileStore files, List<RunningEntry> was, string? wasText, TimeSpan? quiet, TimeProvider? clock)
    {
        _folder = folder;
        _files = files;
        _was = was;
        _wasText = wasText;
        _writer = new BurstWriter(WriteNow, quiet, clock);
    }

    public int RunningWrites => Volatile.Read(ref _runningWrites);
    public int WasWrites => Volatile.Read(ref _wasWrites);

    public string RunningFile => Path.Combine(_folder, FileName);
    public string WasFile => Path.Combine(_folder, WasFileName);

    static string Key(string instanceFolder) => Path.TrimEndingDirectorySeparator(Path.GetFullPath(instanceFolder));

    public static RunningAgents Start(string instanceFolder, IFileStore files, TimeSpan? quiet = null, TimeProvider? clock = null)
    {
        var folder = Key(instanceFolder);
        if (Opened.TryGetValue(folder, out var old)) old.Freeze();
        var was = Read(files, Path.Combine(folder, WasFileName));
        foreach (var e in Read(files, Path.Combine(folder, FileName)))
        {
            was.RemoveAll(w => w.Id == e.Id);
            was.Add(e);
        }
        var wasText = Text(was);
        try
        {
            files.CreateDirectory(folder);
            WriteFile(files, Path.Combine(folder, WasFileName), wasText);
            files.Delete(Path.Combine(folder, FileName));
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException) { }
        var log = new RunningAgents(folder, files, was, wasText, quiet, clock);
        Opened[folder] = log;
        return log;
    }

    public static RunningAgents For(string instanceFolder, IFileStore files)
    {
        var folder = Key(instanceFolder);
        return Opened.TryGetValue(folder, out var log) ? log : Start(folder, files);
    }

    public void Running(RunningEntry e)
    {
        lock (_gate)
        {
            if (_frozen) return;
            if (_now.TryGetValue(e.Id, out var had))
            {
                e.Since = had.Since;
                if (had.Session == e.Session && had.Name == e.Name && had.Cwd == e.Cwd && had.Card == e.Card) return;
            }
            _now[e.Id] = e;
        }
        WriteLater();
    }

    public void Stopped(string id)
    {
        lock (_gate)
        {
            if (_frozen || !_now.Remove(id)) return;
        }
        WriteLater();
    }

    public void Freeze()
    {
        lock (_gate) _frozen = true;
        Flush();
    }

    public IReadOnlyList<RunningEntry> Now() { lock (_gate) return [.. _now.Values]; }

    public IReadOnlyList<RunningEntry> WasRunning(string projectId)
    {
        lock (_gate) return _was.Where(e => e.Project == projectId).OrderBy(e => e.Since).ToList();
    }

    public bool CarriedOn(string projectId, string id, DateTimeOffset? at = null, TimeProvider? clock = null)
    {
        lock (_gate)
        {
            var e = _was.FirstOrDefault(w => w.Project == projectId && w.Id == id);
            if (_frozen || e is null || e.CarriedOn is not null) return false;
            e.CarriedOn = at ?? (clock ?? TimeProvider.System).GetLocalNow();
        }
        WriteLater();
        return true;
    }

    public void Dismiss(string projectId, string? id = null)
    {
        lock (_gate)
        {
            if (_was.RemoveAll(e => e.Project == projectId && (id is null || e.Id == id)) == 0) return;
        }
        WriteLater();
    }

    public void Flush(TimeSpan? timeout = null) => _writer.Flush(timeout);

    public bool WaitSettled(TimeSpan timeout) => _writer.WaitSettled(timeout);

    void WriteLater() => _writer.Ask();

    void WriteNow()
    {
        string? now, was;
        lock (_gate) { now = Text(_now.Values.OrderBy(e => e.Since)); was = Text(_was); }
        try
        {
            _files.CreateDirectory(_folder);
            if (now != _runningText) { WriteFile(_files, RunningFile, now); _runningText = now; Interlocked.Increment(ref _runningWrites); }
            if (was != _wasText) { WriteFile(_files, WasFile, was); _wasText = was; Interlocked.Increment(ref _wasWrites); }
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException)
        {
            if (++_failedInARow <= RetryWrites) _writer.Ask();
            return;
        }
        _failedInARow = 0;
    }

    const int RetryWrites = 8;
    int _failedInARow;

    static string? Text(IEnumerable<RunningEntry> entries) =>
        entries.ToList() is { Count: > 0 } list ? JsonSerializer.Serialize(list, Json) : null;

    static void WriteFile(IFileStore files, string path, string? text)
    {
        if (text is null) { if (files.Exists(path)) files.Delete(path); return; }
        var tmp = path + ".tmp";
        for (var attempt = 1; ; attempt++)
        {
            try
            {
                files.WriteAllText(tmp, text);
                files.Move(tmp, path, true);
                return;
            }
            catch (IOException) when (attempt < 4)
            {
                Thread.Sleep(25 * attempt);
            }
        }
    }

    public static List<RunningEntry> Read(IFileStore files, string path)
    {
        try
        {
            return files.Exists(path) && JsonSerializer.Deserialize<List<RunningEntry>>(files.ReadAllText(path), Json) is { } list
                ? list.Where(e => e.Id.Length > 0).ToList() : [];
        }
        catch (Exception e) when (e is JsonException or IOException or UnauthorizedAccessException) { return []; }
    }

    public static string Clip(string? prompt) =>
        prompt is null ? "" : prompt.Length <= PromptLength ? prompt : prompt[..PromptLength] + "…";
}
