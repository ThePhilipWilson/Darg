using System.Globalization;
using System.Text.Json;
using System.Text.Json.Serialization;

namespace Darg.Core.Agents;

public sealed record UsageWindow(
    [property: JsonPropertyName("kind")] string Kind,
    [property: JsonPropertyName("used")] double Used,
    [property: JsonPropertyName("resetsAt")] DateTimeOffset? ResetsAt,
    [property: JsonPropertyName("status")] string Status)
{
    public const string FiveHour = "five_hour", Week = "seven_day";

    public double UsedAt(DateTimeOffset now) => ResetsAt is { } r && r <= now ? 0 : Math.Clamp(Used, 0, 1);
}

public sealed class UsageMeter
{
    public static UsageMeter Shared { get; } = new();

    readonly object _lock = new();
    readonly BurstWriter _writer;
    string? _file;IFileStore? _files;
    Snapshot _now = new([], null);

    public UsageMeter(TimeProvider? clock = null)
    {
        _clock = clock ?? TimeProvider.System;
        _writer = new BurstWriter(Save, clock: _clock);
    }
    readonly TimeProvider _clock;

    public event Action? Changed;

    public IReadOnlyList<UsageWindow> Windows { get { lock (_lock) return _now.Windows; } }
    public DateTimeOffset? SeenAt { get { lock (_lock) return _now.SeenAt; } }
    public UsageWindow? Window(string kind) => Windows.FirstOrDefault(w => w.Kind == kind);

    public static string FilePath(string instanceFolder) => Path.Combine(instanceFolder, "usage.json");

    public void Forget()
    {
        lock (_lock) { _now = new([], null); _file = null; _files = null; }
        Changed?.Invoke();
    }

    public void Attach(string instanceFolder, IFileStore files)
    {
        var path = FilePath(instanceFolder);
        Snapshot? saved = null;
        try { if (files.Exists(path)) saved = JsonSerializer.Deserialize<Snapshot>(files.ReadAllText(path)); }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException or JsonException) { }
        lock (_lock)
        {
            _file = path; _files = files;
            if (saved is { Windows: not null } s && (_now.SeenAt is null || s.SeenAt > _now.SeenAt)) _now = s;
        }
        Changed?.Invoke();
    }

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

    public void Flush(TimeSpan? timeout = null) => _writer.Flush(timeout);

    public int Writes => _writer.Writes;

    public bool WaitForWrites(int count, TimeSpan timeout) => _writer.WaitForWrites(count, timeout);

    void Save()
    {
        string? path; Snapshot s; IFileStore? files;
        lock (_lock) { path = _file; s = _now; files = _files; }
        if (path is null || files is null || s.SeenAt is null) return;
        try
        {
            files.CreateDirectory(Path.GetDirectoryName(path)!);
            var tmp = path + ".tmp";
            files.WriteAllText(tmp, JsonSerializer.Serialize(s));
            files.Move(tmp, path, overwrite: true);
        }
        catch (IOException) { }
        catch (UnauthorizedAccessException) { }
    }

    public static string Countdown(DateTimeOffset resetsAt, DateTimeOffset now) =>
        resetsAt - now is var left && left <= TimeSpan.Zero ? "now" : Span(left);

    public static string Span(TimeSpan t)
    {
        if (t.TotalDays >= 1) return $"{(int)t.TotalDays}d {t.Hours}h";
        if (t.TotalHours >= 1) return $"{(int)t.TotalHours}h {t.Minutes:00}m";
        return t.TotalMinutes >= 1 ? $"{(int)t.TotalMinutes}m" : "<1m";
    }

    public static string Ago(DateTimeOffset then, DateTimeOffset now)
    {
        var d = now - then;
        if (d.TotalMinutes < 1) return "just now";
        if (d.TotalHours < 1) return $"{(int)d.TotalMinutes} min ago";
        if (d.TotalDays < 1) return $"{(int)d.TotalHours} h ago";
        return (int)d.TotalDays == 1 ? "a day ago" : $"{(int)d.TotalDays} days ago";
    }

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
