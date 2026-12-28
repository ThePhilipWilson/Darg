using System.Globalization;
using System.Text.Json.Nodes;

namespace Darg.Core.Agents;

public sealed record StartStage(string Name, DateTimeOffset At, TimeSpan Since, string? Note);

public sealed class StartStages
{
    public const string Accepted = "accepted", Waiting = "waiting on the cap", Released = "released", Prepared = "worktree or checkout",
        Launched = "launched", FirstOutput = "first output";

    readonly TimeProvider _time;
    readonly object _lock = new();
    readonly List<StartStage> _stages = [];
    readonly DateTimeOffset _origin;
    string? _reason;
    DateTimeOffset? _waitFrom;
    TimeSpan _waited;

    public StartStages(TimeProvider time)
    {
        _time = time;
        _origin = time.GetUtcNow();
        Mark(Accepted);
    }

    public IReadOnlyList<StartStage> All { get { lock (_lock) return [.. _stages]; } }

    public string? WaitReason { get { lock (_lock) return _reason; } }

    public TimeSpan Waited { get { lock (_lock) return _waited + (_waitFrom is { } f ? _time.GetUtcNow() - f : TimeSpan.Zero); } }

    public bool Has(string name) { lock (_lock) return _stages.Exists(s => s.Name == name); }

    public void Mark(string name, string? note = null)
    {
        lock (_lock)
        {
            if (_stages.Exists(s => s.Name == name)) return;
            var now = _time.GetUtcNow();
            _stages.Add(new StartStage(name, now, now - _origin, note));
        }
    }

    public void Wait(string reason, int place = 0)
    {
        lock (_lock)
        {
            _reason = reason;
            var note = place > 0 ? $"{reason} (place {place} in line)" : reason;
            var now = _time.GetUtcNow();
            _waitFrom ??= now;
            var at = _stages.FindIndex(s => s.Name == Waiting);
            if (at < 0) _stages.Add(new StartStage(Waiting, now, now - _origin, note));
            else _stages[at] = _stages[at] with { Note = note };
        }
    }

    public void Release()
    {
        lock (_lock)
        {
            if (_waitFrom is not { } from) return;
            var now = _time.GetUtcNow();
            _waited += now - from;
            _waitFrom = null;
            if (!_stages.Exists(s => s.Name == Released)) _stages.Add(new StartStage(Released, now, now - _origin, $"waited {Seconds(_waited)}"));
        }
    }

    static string Seconds(TimeSpan t) => t.TotalSeconds.ToString("0.00", CultureInfo.InvariantCulture) + " s";

    public string Text()
    {
        var stages = All;
        var wait = WaitReason is { } r ? $"waited {Seconds(Waited)}: {r}" : "no wait";
        return $"Start: {string.Join(" → ", stages.Select(s => $"{s.Name} +{Seconds(s.Since)}"))} · {wait}";
    }

    public JsonObject ToJson() => new()
    {
        ["stages"] = new JsonArray(All.Select(s => (JsonNode?)new JsonObject
        {
            ["stage"] = s.Name, ["at"] = s.At.ToString("o", CultureInfo.InvariantCulture), ["ms"] = (long)s.Since.TotalMilliseconds, ["note"] = s.Note,
        }).ToArray()),
        ["waitReason"] = WaitReason,
        ["waitedMs"] = (long)Waited.TotalMilliseconds,
        ["text"] = Text(),
    };
}
