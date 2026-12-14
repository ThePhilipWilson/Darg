using System.Globalization;
using System.Text.Json;
using System.Text.Json.Serialization;

namespace Darg.Core.Agents;

/// <summary>One usage window on a Claude subscription, as a rate_limit_event's unifiedWindows gives it:
/// "five_hour" or "seven_day", how much of it is used (0 to 1), when it resets, and "allowed" or "rejected".</summary>
public sealed record UsageWindow(
    [property: JsonPropertyName("kind")] string Kind,
    [property: JsonPropertyName("used")] double Used,
    [property: JsonPropertyName("resetsAt")] DateTimeOffset? ResetsAt,
    [property: JsonPropertyName("status")] string Status)
{
    public const string FiveHour = "five_hour", Week = "seven_day";

    /// <summary>The share used as it stands at <paramref name="now"/>: none once the window has reset, since
    /// what was said before then no longer holds.</summary>
    public double UsedAt(DateTimeOffset now) => ResetsAt is { } r && r <= now ? 0 : Math.Clamp(Used, 0, 1);
}

/// <summary>The latest word on usage (WOR-0069), for the bar and timer in the header. Every agent turn
/// brings a rate_limit_event carrying both windows, so the meter is as fresh as the last turn any of
/// Darg's agents took; it is kept in <c>usage.json</c> beside instance.json so the header has something
/// to show when the app opens, before any agent has spoken.</summary>
public sealed class UsageMeter
{
    /// <summary>The one the app shows. AgentSession reports to it; until <see cref="Attach"/> it keeps what it
    /// hears in memory only, so tests that run sessions don't write into a real instance.</summary>
    public static UsageMeter Shared { get; } = new();

    readonly object _lock = new();
    readonly BurstWriter _writer;
    string? _file;
    Snapshot _now = new([], null);

    public UsageMeter(TimeProvider? clock = null)
    {
        _clock = clock ?? TimeProvider.System;
        _writer = new BurstWriter(Save, clock: _clock);
    }
    readonly TimeProvider _clock;

    /// <summary>Raised (on whatever thread the agent's output is read on) when the windows change.</summary>
    public event Action? Changed;

    public IReadOnlyList<UsageWindow> Windows { get { lock (_lock) return _now.Windows; } }
    /// <summary>When the windows were last heard of; null when never.</summary>
    public DateTimeOffset? SeenAt { get { lock (_lock) return _now.SeenAt; } }
    public UsageWindow? Window(string kind) => Windows.FirstOrDefault(w => w.Kind == kind);

    public static string FilePath(string? instanceFolder = null) => Path.Combine(instanceFolder ?? InstanceConfig.Folder(), "usage.json");

    /// <summary>Forgets what it has heard and stops saving, as a new process starts: the integration tests start each app
    /// this way, since <see cref="Shared"/> outlives a test (one test's reading showed the bar in every later test's header).</summary>
    public void Forget()
    {
        lock (_lock) { _now = new([], null); _file = null; }
        Changed?.Invoke();
    }

    /// <summary>Reads what was saved last and saves from here on.</summary>
    public void Attach(string? instanceFolder = null)
    {
        var path = FilePath(instanceFolder);
        Snapshot? saved = null;
        try { if (File.Exists(path)) saved = JsonSerializer.Deserialize<Snapshot>(File.ReadAllText(path)); }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException or JsonException) { }
        lock (_lock)
        {
            _file = path;
            if (saved is { Windows: not null } s && (_now.SeenAt is null || s.SeenAt > _now.SeenAt)) _now = s;
        }
        Changed?.Invoke();
    }

    /// <summary>Takes in a rate_limit_event. One with windows replaces them all; an older CLI's, with only a
    /// status, still marks its window full when it says the limit was hit.</summary>
    public void Report(UsageLimited e, DateTimeOffset? now = null)
    {
        var at = now ?? _clock.GetLocalNow();
        Snapshot next;
        lock (_lock)
        {
            if (e.Windows.Count > 0) next = new(e.Windows.ToList(), at);
            else if (e.Rejected && e.Kind is { Length: > 0 } kind)
                next = new(_now.Windows.Where(w => w.Kind != kind).Append(new UsageWindow(kind, 1, e.ResetsAt, e.Status)).ToList(), at);
            else return;
            _now = next;
        }
        _writer.Ask();
        Changed?.Invoke();
    }

    /// <summary>Write the latest reading now and wait for it (closing, and tests).</summary>
    public void Flush(TimeSpan? timeout = null) => _writer.Flush(timeout);

    /// <summary>How many times usage.json has been written.</summary>
    public int Writes => _writer.Writes;

    /// <summary>Waits until usage.json has been written <paramref name="count"/> times (tests).</summary>
    public bool WaitForWrites(int count, TimeSpan timeout) => _writer.WaitForWrites(count, timeout);

    /// <summary>WOR-0326: every agent's reader thread reports each rate_limit_event, and each used to write the file there and
    /// then, straight over it, so ten agents raced on it and a reader could find it torn. Now the one writer writes the latest
    /// reading once per burst, through a temp file moved over.</summary>
    void Save()
    {
        string? path; Snapshot s;
        lock (_lock) { path = _file; s = _now; }
        if (path is null || s.SeenAt is null) return; // forgotten, or nothing heard since
        try
        {
            Directory.CreateDirectory(Path.GetDirectoryName(path)!);
            var tmp = path + ".tmp";
            File.WriteAllText(tmp, JsonSerializer.Serialize(s));
            File.Move(tmp, path, overwrite: true);
        }
        catch (IOException) { } // a missed save only means an older reading on the next start
        catch (UnauthorizedAccessException) { }
    }

    /// <summary>Time left until a reset, short enough for the header: "2h 14m", "45m", "3d 4h", "<1m".</summary>
    public static string Countdown(DateTimeOffset resetsAt, DateTimeOffset now) =>
        resetsAt - now is var left && left <= TimeSpan.Zero ? "now" : Span(left);

    /// <summary>A length of time as the header shows it: "3d 4h", "2h 14m", "45m", "<1m".</summary>
    public static string Span(TimeSpan t)
    {
        if (t.TotalDays >= 1) return $"{(int)t.TotalDays}d {t.Hours}h";
        if (t.TotalHours >= 1) return $"{(int)t.TotalHours}h {t.Minutes:00}m";
        return t.TotalMinutes >= 1 ? $"{(int)t.TotalMinutes}m" : "<1m";
    }

    /// <summary>How long ago, for "as of": "just now", "12 min ago", "3 h ago", "2 days ago".</summary>
    public static string Ago(DateTimeOffset then, DateTimeOffset now)
    {
        var d = now - then;
        if (d.TotalMinutes < 1) return "just now";
        if (d.TotalHours < 1) return $"{(int)d.TotalMinutes} min ago";
        if (d.TotalDays < 1) return $"{(int)d.TotalHours} h ago";
        return (int)d.TotalDays == 1 ? "a day ago" : $"{(int)d.TotalDays} days ago";
    }

    /// <summary>A reset time as a person reads it: "18:30" today, "Sat 00:00" within the week, else "20 Nov 17:00".</summary>
    public static string When(DateTimeOffset at, DateTimeOffset now)
    {
        var local = at.ToLocalTime();
        var today = now.ToLocalTime().Date;
        return local.Date == today ? local.ToString("HH:mm", CultureInfo.InvariantCulture)
            : local.Date < today.AddDays(7) ? local.ToString("ddd HH:mm", CultureInfo.InvariantCulture)
            : local.ToString("d MMM HH:mm", CultureInfo.InvariantCulture);
    }

    sealed record Snapshot(
        [property: JsonPropertyName("windows")] List<UsageWindow> Windows,
        [property: JsonPropertyName("seenAt")] DateTimeOffset? SeenAt);
}
