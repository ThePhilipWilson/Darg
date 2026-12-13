using System.Collections.Concurrent;
using System.Text.Json;
using System.Text.Json.Serialization;

namespace Darg.Core.Agents;

/// <summary>One agent that was running (WOR-0259): enough to say what it was and to start it again when its own record is
/// gone (a task agent's record goes once it stops, WOR-0183), kept in <see cref="RunningAgents"/>.</summary>
public sealed class RunningEntry
{
    public string Id { get; set; } = "";
    /// <summary>The project's id, and its name as it showed.</summary>
    public string Project { get; set; } = "";
    public string ProjectName { get; set; } = "";
    public string Name { get; set; } = "";
    public string? Card { get; set; }
    public string? Purpose { get; set; }
    /// <summary>Claude's session id: what a restart resumes.</summary>
    public string? Session { get; set; }
    public string Cwd { get; set; } = "";
    /// <summary>What it was first asked, cut to <see cref="RunningAgents.PromptLength"/> characters.</summary>
    public string Prompt { get; set; } = "";
    /// <summary>When it was first seen running in that run of Darg.</summary>
    public DateTimeOffset Since { get; set; }
    /// <summary>Its record as it was then, with no transcript but its first message: what a restart lists again when the
    /// agent's own file is gone. Paths in it are this machine's (the file is in the instance folder, which is this machine's).</summary>
    public AgentRecord? Record { get; set; }
    /// <summary>When it was seen running again after the stop it is listed for (resumed by Darg as a cut-off card agent, or
    /// carried on by a message): from then on it is no longer one to restart, whether it is still running or has finished
    /// (a finished task agent's record goes, WOR-0183, and Restart would send a finished card "carry on").</summary>
    public DateTimeOffset? CarriedOn { get; set; }
}

/// <summary>Which agents are running, kept on disk as they start and stop (WOR-0259): after Darg crashed on 2026-12-01 the
/// Agents list was empty in every project, because a card agent's record is deleted once it stops (WOR-0183) and nothing
/// else said what had been running. <c>running-agents.json</c> in the instance folder holds this run's running agents; a
/// crash or close leaves it as it was, so when Darg starts again (<see cref="Start"/>) what it holds is moved into
/// <c>was-running.json</c>, which each project's Agents view lists with Restart until dismissed. Written off the caller's
/// thread by one <see cref="BurstWriter"/>, once per burst of changes (WOR-0326), whole each time (a temp file moved over),
/// so a crash leaves the last complete write.</summary>
public sealed class RunningAgents
{
    public const string FileName = "running-agents.json", WasFileName = "was-running.json";
    /// <summary>How much of an agent's first message is kept.</summary>
    public const int PromptLength = 2000;

    static readonly JsonSerializerOptions Json = new()
    {
        PropertyNamingPolicy = JsonNamingPolicy.CamelCase, WriteIndented = true, PropertyNameCaseInsensitive = true,
        DefaultIgnoreCondition = JsonIgnoreCondition.WhenWritingNull,
    };
    static readonly ConcurrentDictionary<string, RunningAgents> Opened = new(StringComparer.OrdinalIgnoreCase);

    readonly string _folder;
    readonly object _gate = new();
    readonly Dictionary<string, RunningEntry> _now = new(StringComparer.Ordinal);
    readonly List<RunningEntry> _was;
    bool _frozen;
    readonly BurstWriter _writer;
    /// <summary>What each file was last written with (null: deleted), so a burst that ends as it began writes nothing.
    /// Touched only by the writer (and the constructor, before it exists).</summary>
    string? _runningText, _wasText;
    int _runningWrites, _wasWrites;

    RunningAgents(string folder, List<RunningEntry> was, string? wasText, TimeSpan? quiet)
    {
        _folder = folder;
        _was = was;
        _wasText = wasText;
        _writer = new BurstWriter(WriteNow, quiet);
    }

    /// <summary>How many times this run has written each file (WOR-0326: once per burst, not once per change).</summary>
    public int RunningWrites => Volatile.Read(ref _runningWrites);
    public int WasWrites => Volatile.Read(ref _wasWrites);

    public string RunningFile => Path.Combine(_folder, FileName);
    public string WasFile => Path.Combine(_folder, WasFileName);

    static string Key(string? instanceFolder) => Path.TrimEndingDirectorySeparator(Path.GetFullPath(instanceFolder ?? InstanceConfig.Folder()));

    /// <summary>Darg is starting: what the last run left in the running file (it crashed or closed with them running) joins
    /// those not yet seen to, and this run's record starts empty.</summary>
    public static RunningAgents Start(string? instanceFolder = null, TimeSpan? quiet = null)
    {
        var folder = Key(instanceFolder);
        if (Opened.TryGetValue(folder, out var old)) old.Freeze(); // a reopen in the same process: the old one writes no more
        var was = Read(Path.Combine(folder, WasFileName));
        foreach (var e in Read(Path.Combine(folder, FileName)))
        {
            was.RemoveAll(w => w.Id == e.Id); // the newer run's account of it stands
            was.Add(e);
        }
        var wasText = Text(was);
        try
        {
            Directory.CreateDirectory(folder);
            WriteFile(Path.Combine(folder, WasFileName), wasText);
            File.Delete(Path.Combine(folder, FileName));
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException) { }
        var log = new RunningAgents(folder, was, wasText, quiet);
        Opened[folder] = log;
        return log;
    }

    /// <summary>This run's record for the instance, started on first use.</summary>
    public static RunningAgents For(string? instanceFolder = null)
    {
        var folder = Key(instanceFolder);
        return Opened.TryGetValue(folder, out var log) ? log : Start(folder);
    }

    /// <summary>An agent is running (at work, waiting on the person mid-turn, or waiting on a background task of its own).
    /// Keeps <see cref="RunningEntry.Since"/> from its first note; writes only when what is kept changes.</summary>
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

    /// <summary>It stopped (its turn ended, it was closed or forgotten): no longer running.</summary>
    public void Stopped(string id)
    {
        lock (_gate)
        {
            if (_frozen || !_now.Remove(id)) return;
        }
        WriteLater();
    }

    /// <summary>Darg is closing: what is running now stays in the file, as a crash leaves it, so the next start lists it.
    /// Agents ending as the app goes no longer take themselves off.</summary>
    public void Freeze()
    {
        lock (_gate) _frozen = true;
        Flush();
    }

    /// <summary>The agents running now, as the file has them.</summary>
    public IReadOnlyList<RunningEntry> Now() { lock (_gate) return [.. _now.Values]; }

    /// <summary>What a project had running when Darg last stopped and hasn't been seen to, oldest first.</summary>
    public IReadOnlyList<RunningEntry> WasRunning(string projectId)
    {
        lock (_gate) return _was.Where(e => e.Project == projectId).OrderBy(e => e.Since).ToList();
    }

    /// <summary>A project's agent listed as was running is running here again: marked once, kept on disk, so its row stops
    /// offering Restart once it finishes, after a reopen too. True when this marked it.</summary>
    public bool CarriedOn(string projectId, string id, DateTimeOffset? at = null)
    {
        lock (_gate)
        {
            var e = _was.FirstOrDefault(w => w.Project == projectId && w.Id == id);
            if (_frozen || e is null || e.CarriedOn is not null) return false; // frozen: a reopen's new record owns the file
            e.CarriedOn = at ?? DateTimeOffset.Now;
        }
        WriteLater();
        return true;
    }

    /// <summary>Seen to: restarted, or dismissed. Null <paramref name="id"/>: every one of the project's.</summary>
    public void Dismiss(string projectId, string? id = null)
    {
        lock (_gate)
        {
            if (_was.RemoveAll(e => e.Project == projectId && (id is null || e.Id == id)) == 0) return;
        }
        WriteLater();
    }

    /// <summary>Write what has been asked for now and wait for it (closing, and tests).</summary>
    public void Flush(TimeSpan? timeout = null) => _writer.Flush(timeout);

    /// <summary>Waits until no burst loop is left running, so nothing already asked for is about to be written by it (tests).</summary>
    public bool WaitSettled(TimeSpan timeout) => _writer.WaitSettled(timeout);

    /// <summary>WOR-0326: a change is written with the rest of its burst by the one writer (every Running and Idle flip of
    /// every agent used to rewrite both files, five writes per agent per turn).</summary>
    void WriteLater() => _writer.Ask();

    void WriteNow()
    {
        string? now, was;
        lock (_gate) { now = Text(_now.Values.OrderBy(e => e.Since)); was = Text(_was); }
        try
        {
            Directory.CreateDirectory(_folder);
            if (now != _runningText) { WriteFile(RunningFile, now); _runningText = now; Interlocked.Increment(ref _runningWrites); }
            if (was != _wasText) { WriteFile(WasFile, was); _wasText = was; Interlocked.Increment(ref _wasWrites); }
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException)
        {
            // WOR-0379: "the next write tries again" was only so if something else changed, so a write that failed (a
            // scanner or indexer holding the new file a moment) left the file without the change for good. Ask again,
            // a few times in a row at most, so a folder that can't be written isn't tried for ever.
            if (++_failedInARow <= RetryWrites) _writer.Ask();
            return;
        }
        _failedInARow = 0;
    }

    /// <summary>How many writes in a row that fail are asked for again.</summary>
    const int RetryWrites = 8;
    /// <summary>Touched only by the writer.</summary>
    int _failedInARow;

    /// <summary>A file's text for these entries; null for none, which deletes the file.</summary>
    static string? Text(IEnumerable<RunningEntry> entries) =>
        entries.ToList() is { Count: > 0 } list ? JsonSerializer.Serialize(list, Json) : null;

    static void WriteFile(string path, string? text)
    {
        if (text is null) { if (File.Exists(path)) File.Delete(path); return; }
        var tmp = path + ".tmp";
        for (var attempt = 1; ; attempt++)
        {
            try
            {
                File.WriteAllText(tmp, text);
                File.Move(tmp, path, overwrite: true); // never a half-written file
                return;
            }
            catch (IOException) when (attempt < 4)
            {
                Thread.Sleep(25 * attempt); // WOR-0379: a file another program opens a moment (a scanner, an indexer) is let go soon
            }
        }
    }

    /// <summary>The entries in a file; none when it's missing or won't read (a half-written one never replaces a whole one).</summary>
    public static List<RunningEntry> Read(string path)
    {
        try
        {
            return File.Exists(path) && JsonSerializer.Deserialize<List<RunningEntry>>(File.ReadAllText(path), Json) is { } list
                ? list.Where(e => e.Id.Length > 0).ToList() : [];
        }
        catch (Exception e) when (e is JsonException or IOException or UnauthorizedAccessException) { return []; }
    }

    /// <summary>A first message as kept: whole up to <see cref="PromptLength"/>, then cut with an ellipsis.</summary>
    public static string Clip(string? prompt) =>
        prompt is null ? "" : prompt.Length <= PromptLength ? prompt : prompt[..PromptLength] + "…";
}
