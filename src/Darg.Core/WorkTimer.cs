using System.Globalization;
using System.Text.Json;
using System.Text.Json.Nodes;

namespace Darg.Core.Agents;

public sealed record WorkDay(TimeSpan Active, TimeSpan Busy, int Turns, int Sessions, bool Working, TimeSpan BreakAfter);

public sealed class WorkTimer
{
    public static readonly TimeSpan DayStartsAt = TimeSpan.FromHours(4);
    public static readonly TimeSpan OpenTurnCap = TimeSpan.FromHours(2);
    public static readonly TimeSpan DefaultBreak = TimeSpan.FromMinutes(5);

    readonly string _folder;
    readonly TimeSpan _break;
    readonly IFileStore _files;
    readonly Dictionary<string, (DateTime Written, List<Turn> Turns)> _cache = new(StringComparer.OrdinalIgnoreCase);

    public WorkTimer(string folder, TimeSpan breakAfter, IFileStore files) { _folder = folder; _break = breakAfter; _files = files; }

    public static WorkTimer? FromConfig(string home, IFileStore files)
    {
        var folder = Path.Combine(home, ".claude", "stats", "timings");
        var breakAfter = DefaultBreak;
        try
        {
            var config = Path.Combine(home, ".claude", "timer-config.json");
            if (files.Exists(config) && JsonNode.Parse(files.ReadAllText(config)) is JsonObject c)
            {
                if (c["timings_dir"] is JsonValue d && d.TryGetValue<string>(out var dir) && dir.Length > 0)
                    folder = dir.StartsWith('~') ? home + dir[1..] : dir;
                if (c["break_threshold_minutes"] is JsonValue b && b.TryGetValue<double>(out var mins) && mins > 0)
                    breakAfter = TimeSpan.FromMinutes(mins);
            }
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException or JsonException) { }
        return files.DirectoryExists(folder) ? new WorkTimer(folder, breakAfter, files) : null;
    }

    public static DateTimeOffset DayStart(DateTimeOffset now)
    {
        var local = now.ToLocalTime();
        var start = local.Date + DayStartsAt;
        if (local.DateTime < start) start = start.AddDays(-1);
        return new DateTimeOffset(start, TimeZoneInfo.Local.GetUtcOffset(start));
    }

    public WorkDay Today(DateTimeOffset now)
    {
        var from = DayStart(now);
        var turns = new List<Turn>();
        var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        var oldest = (from - OpenTurnCap).UtcDateTime;
        List<string> files;
        try { files = [.. _files.Files(_folder, "*.jsonl").Where(i => _files.LastWriteTime(i).ToUniversalTime() >= oldest)]; }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException) { files = []; }
        foreach (var f in files)
        {
            DateTime written;
            try { written = _files.LastWriteTime(f).ToUniversalTime(); } catch (Exception e) when (e is IOException or UnauthorizedAccessException) { continue; }
            if (written < oldest) continue;
            seen.Add(f);
            if (!_cache.TryGetValue(f, out var c) || c.Written != written)
                _cache[f] = c = (written, TurnsIn(ReadLines(f)));
            turns.AddRange(c.Turns);
        }
        foreach (var gone in _cache.Keys.Where(k => !seen.Contains(k)).ToList()) _cache.Remove(gone);
        return Measure(turns, from, now, _break);
    }

    IEnumerable<string> ReadLines(string file)
    {
        try { return _files.ReadAllLines(file); }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException) { return []; }
    }

    public sealed record Turn(string Session, DateTimeOffset Start, DateTimeOffset? End);

    public static List<Turn> TurnsIn(IEnumerable<string> lines)
    {
        var events = new List<(DateTimeOffset At, string Event, string Session)>();
        foreach (var raw in lines)
        {
            var line = raw.Trim().TrimStart('﻿');
            if (line.Length == 0) continue;
            try
            {
                if (JsonNode.Parse(line) is not JsonObject o) continue;
                if (o["ts"] is not JsonValue t || !t.TryGetValue<string>(out var ts)
                    || !DateTimeOffset.TryParse(ts, CultureInfo.InvariantCulture, DateTimeStyles.AssumeUniversal, out var at)) continue;
                if (o["event"] is not JsonValue e || !e.TryGetValue<string>(out var ev)) continue;
                var session = o["session_id"] is JsonValue s && s.TryGetValue<string>(out var sid) ? sid : "";
                events.Add((at, ev, session));
            }
            catch (JsonException) { }
        }
        events.Sort((a, b) => a.At.CompareTo(b.At));

        var turns = new List<Turn>();
        (DateTimeOffset At, string Session)? open = null;
        foreach (var (at, ev, session) in events)
        {
            if (ev == "prompt_submit")
            {
                if (open is { } o) turns.Add(new Turn(o.Session, o.At, at));
                open = (at, session);
            }
            else if (ev == "agent_stop" && open is { } o)
            {
                turns.Add(new Turn(o.Session, o.At, at));
                open = null;
            }
        }
        if (open is { } last) turns.Add(new Turn(last.Session, last.At, null));
        return turns;
    }

    public static WorkDay Measure(IEnumerable<Turn> turns, DateTimeOffset from, DateTimeOffset now, TimeSpan breakAfter)
    {
        var spans = new List<(DateTimeOffset S, DateTimeOffset E)>();
        int count = 0;
        var sessions = new HashSet<string>();
        var working = false;
        foreach (var t in turns)
        {
            var end = t.End ?? Min(now, t.Start + OpenTurnCap);
            if (t.End is null && t.Start + OpenTurnCap > now) working = true;
            var s = Max(t.Start, from);
            var e = Min(end, now);
            if (e <= s) continue;
            spans.Add((s, e));
            count++;
            sessions.Add(t.Session);
        }
        spans.Sort((a, b) => a.S.CompareTo(b.S));

        TimeSpan busy = TimeSpan.Zero, active = TimeSpan.Zero;
        DateTimeOffset? curS = null, curE = null;
        foreach (var (s, e) in spans)
        {
            if (curE is { } ce && s <= ce) { if (e > ce) curE = e; continue; }
            if (curS is { } cs && curE is { } pe)
            {
                busy += pe - cs;
                active += pe - cs;
                if (s - pe <= breakAfter) active += s - pe;
            }
            curS = s; curE = e;
        }
        if (curS is { } ls && curE is { } le) { busy += le - ls; active += le - ls; }
        return new WorkDay(active, busy, count, sessions.Count, working, breakAfter);
    }

    static DateTimeOffset Min(DateTimeOffset a, DateTimeOffset b) => a < b ? a : b;
    static DateTimeOffset Max(DateTimeOffset a, DateTimeOffset b) => a > b ? a : b;
}
