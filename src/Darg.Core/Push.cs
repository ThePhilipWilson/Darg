using System.Globalization;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
using System.Text.Json.Serialization;
using Darg.Core.Platform;

namespace Darg.Core.Remote;

public sealed class PushConfig
{
    public const string DefaultServer = "https://ntfy.sh";
    public string Server { get; set; } = DefaultServer;
    public string Topic { get; set; } = "";
    public string? Token { get; set; }

    [JsonIgnore] public bool On => Topic.Trim().Length > 0;
    [JsonIgnore] public string Base => (Server.Trim().Length > 0 ? Server.Trim() : DefaultServer).TrimEnd('/');
    [JsonIgnore] public string ReplyTopic => Topic.Trim() + "-reply";

    public static string NewTopic() => "darg-" + Convert.ToHexString(RandomNumberGenerator.GetBytes(12)).ToLowerInvariant();
}

public static class NtfySettings
{
    static readonly JsonSerializerOptions Json = new()
    {
        PropertyNamingPolicy = JsonNamingPolicy.CamelCase, WriteIndented = true,
        PropertyNameCaseInsensitive = true, DefaultIgnoreCondition = JsonIgnoreCondition.WhenWritingNull,
    };

    public static string FilePath(string instanceFolder) => SyncedFolder.File("ntfy.json", instanceFolder);

    public static PushConfig? Load(IFileStore files, string instanceFolder)
    {
        try
        {
            var path = FilePath(instanceFolder);
            if (!files.Exists(path)) return null;
            return JsonSerializer.Deserialize<PushConfig>(files.ReadAllText(path), Json) is { On: true } c ? c : null;
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException or JsonException) { return null; }
    }

    public static void Save(IFileStore files, PushConfig? config, string instanceFolder)
    {
        var path = FilePath(instanceFolder);
        if (config is not { On: true }) { if (files.Exists(path)) files.Delete(path); return; }
        files.WriteAllText(path, JsonSerializer.Serialize(config, Json));
    }
}

public sealed record PushPending(string Key, string Project, string Card, List<string> Labels, DateTime Sent, string? Sequence = null)
{
    [System.Text.Json.Serialization.JsonIgnore] public string Notification => Sequence ?? PushStore.SequenceId(Project, Card);
}

public sealed record PushAnswer(string Key, string Project, string Card, string Label);

public sealed class PushStore
{
    public const int MaxActions = 3;
    public const int MaxMessage = 1500, MaxTitle = 200;
    public static readonly TimeSpan Keep = TimeSpan.FromDays(7);
    public const string ReplyWord = "darg";

    readonly IFileStore _files;
    readonly string _file;
    readonly object _lock = new();
    State _state;

    sealed class State
    {
        [JsonPropertyName("since")] public string? Since { get; set; }
        [JsonPropertyName("pending")] public List<PushPending> Pending { get; set; } = [];
    }

    static readonly JsonSerializerOptions Json = new() { WriteIndented = true, PropertyNamingPolicy = JsonNamingPolicy.CamelCase };

    public PushStore(IFileStore files, string instanceFolder)
    {
        _files = files;
        _file = Path.Combine(instanceFolder, "push.json");
        try { _state = _files.Exists(_file) ? JsonSerializer.Deserialize<State>(_files.ReadAllText(_file), Json) ?? new() : new(); }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException or JsonException) { _state = new(); }
    }

    public string? Since { get { lock (_lock) return _state.Since; } }

    public IReadOnlyList<PushPending> Pending { get { lock (_lock) return _state.Pending.ToList(); } }

    public PushPending Add(string project, string card, IEnumerable<string> labels, DateTime now)
    {
        var p = new PushPending(Convert.ToHexString(RandomNumberGenerator.GetBytes(16)).ToLowerInvariant(), project, card, labels.ToList(), now);
        lock (_lock)
        {
            if (_state.Pending.FirstOrDefault(x => Same(x, project, card))?.Sequence is { } kept) p = p with { Sequence = kept };
            _state.Pending.RemoveAll(x => Same(x, project, card) || now - x.Sent > Keep);
            _state.Pending.Add(p);
            Save();
        }
        return p;
    }

    public bool Forget(string project, string card) => Withdraw(project, card) is not null;

    public PushPending? Withdraw(string project, string card)
    {
        lock (_lock)
        {
            var had = _state.Pending.FirstOrDefault(x => Same(x, project, card));
            if (_state.Pending.RemoveAll(x => Same(x, project, card)) > 0) Save();
            return had;
        }
    }

    public bool Renumber(string project, string from, string to)
    {
        lock (_lock)
        {
            var any = false;
            for (var i = 0; i < _state.Pending.Count; i++)
                if (Same(_state.Pending[i], project, from))
                {
                    _state.Pending[i] = _state.Pending[i] with { Card = to, Sequence = _state.Pending[i].Notification };
                    any = true;
                }
            if (any) Save();
            return any;
        }
    }

    public PushAnswer? Take(string? id, string message)
    {
        lock (_lock)
        {
            if (id is { Length: > 0 }) _state.Since = id;
            PushAnswer? answer = null;
            if (ParseReply(message) is { } r && _state.Pending.FirstOrDefault(x => x.Key == r.Key) is { } p && r.Index >= 0 && r.Index < p.Labels.Count)
            {
                _state.Pending.Remove(p);
                answer = new PushAnswer(p.Key, p.Project, p.Card, p.Labels[r.Index]);
            }
            Save();
            return answer;
        }
    }

    static bool Same(PushPending x, string project, string card) =>
        x.Project.Equals(project, StringComparison.OrdinalIgnoreCase) && x.Card.Equals(card, StringComparison.OrdinalIgnoreCase);

    void Save()
    {
        try
        {
            _files.WriteAllText(_file, JsonSerializer.Serialize(_state, Json));
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException) {  }
    }

    public static (string Key, int Index)? ParseReply(string message)
    {
        var parts = message.Trim().Split(' ', StringSplitOptions.RemoveEmptyEntries);
        return parts.Length == 3 && parts[0] == ReplyWord && parts[1].Length >= 16 && int.TryParse(parts[2], out var n) ? (parts[1], n) : null;
    }

    public static List<DecisionOption> Buttons(CardDecision d) =>
        d.Options.OrderByDescending(o => o.Recommended).Take(MaxActions).ToList();

    public static string SequenceId(string project, string card) =>
        new string($"{project}-{card}".ToLowerInvariant().Select(c => char.IsAsciiLetterOrDigit(c) || c is '-' or '_' ? c : '-').ToArray());

    static string Cut(string s, int max) => s.Length > max ? s[..(max - 1)] + "…" : s;

    public static JsonObject DecisionMessage(PushConfig config, PushPending pending, string projectName, string title, CardDecision d)
    {
        var buttons = Buttons(d);
        var text = new StringBuilder(d.Question);
        if (d.Context.Trim().Length > 0) text.Append("\n\n").Append(d.Context.Trim());
        if (d.Options.Count > buttons.Count) text.Append("\n\n").Append(CultureInfo.InvariantCulture, $"Also: {string.Join(", ", d.Options.Except(buttons).Select(o => o.Label))} (answer on the desktop).");
        var actions = new JsonArray();
        foreach (var o in buttons)
        {
            var action = new JsonObject
            {
                ["action"] = "http", ["label"] = Cut(o.Label + (o.Recommended ? " ★" : ""), 40),
                ["url"] = $"{config.Base}/{config.ReplyTopic}", ["method"] = "POST",
                ["body"] = $"{ReplyWord} {pending.Key} {pending.Labels.IndexOf(o.Label)}", ["clear"] = true,
            };
            if (config.Token is { Length: > 0 } t) action["headers"] = new JsonObject { ["Authorization"] = "Bearer " + t };
            actions.Add(action);
        }
        return new JsonObject
        {
            ["topic"] = config.Topic.Trim(), ["sequence_id"] = pending.Notification,
            ["title"] = Cut($"{projectName}: {pending.Card} {title}", MaxTitle), ["message"] = Cut(text.ToString(), MaxMessage),
            ["priority"] = 4, ["tags"] = new JsonArray("question"), ["actions"] = actions,
        };
    }

    public static JsonObject PlainMessage(PushConfig config, string title, string detail, bool urgent, string tag) => new()
    {
        ["topic"] = config.Topic.Trim(), ["title"] = Cut(title, MaxTitle), ["message"] = Cut(detail.Trim().Length > 0 ? detail.Trim() : title, MaxMessage),
        ["priority"] = urgent ? 4 : 3, ["tags"] = new JsonArray(tag),
    };
}

public sealed class PushClient : IDisposable
{
    readonly PushConfig _config;
    readonly PushStore _store;
    readonly INtfyTransport _net;
    readonly CancellationTokenSource _stop = new();
    readonly CancellationToken _token;
    Task? _listening;

    public event Action<PushAnswer>? Answered;
    public event Action<string>? Problem;

    public TimeSpan Retry { get; init; } = TimeSpan.FromSeconds(10);

    public TimeSpan RequestTimeout { get => _net.RequestTimeout; init => _net.RequestTimeout = value; }

    public PushClient(PushConfig config, PushStore store, INtfyTransport net, TimeProvider time) { _config = config; _store = store; _net = net; _time = time; _token = _stop.Token; }
    readonly TimeProvider _time;

    public PushStore Store => _store;
    public PushConfig Config => _config;

    public async Task<string?> Send(JsonObject message)
    {
        try
        {
            var res = await _net.Post(_config.Base + "/", message.ToJsonString(), _config.Token, _token);
            if (res.Ok) return null;
            var why = $"ntfy refused a notification: {res.Status} {Cut(res.Body)}";
            Problem?.Invoke(why);
            return why;
        }
        catch (Exception e) when (e is HttpRequestException or TaskCanceledException or OperationCanceledException)
        {
            var why = $"Couldn't reach ntfy at {_config.Base}: {e.Message}";
            Problem?.Invoke(why);
            return why;
        }
    }

    static string Cut(string s) => s.Length > 200 ? s[..200] + "…" : s.Trim();

    public Task<string?> SendDecision(string project, string projectName, string card, string title, CardDecision d)
    {
        var pending = _store.Add(project, card, d.Options.Select(o => o.Label), _time.GetLocalNow().DateTime);
        return Send(PushStore.DecisionMessage(_config, pending, projectName, title, d));
    }

    public async Task Settled(string project, string card)
    {
        if (_store.Withdraw(project, card) is not { } pending) return;
        try
        {
            await _net.Delete($"{_config.Base}/{_config.Topic.Trim()}/{pending.Notification}", _config.Token, _token);
        }
        catch (Exception e) when (e is HttpRequestException or TaskCanceledException or OperationCanceledException) {  }
    }

    public void Listen() => _listening ??= Task.Run(ListenLoop);

    async Task ListenLoop()
    {
        string? lastProblem = null;
        while (!_stop.IsCancellationRequested)
        {
            try
            {
                var since = _store.Since is { } s ? "?since=" + Uri.EscapeDataString(s) : "";
                await foreach (var line in _net.Stream($"{_config.Base}/{_config.ReplyTopic}/json{since}", _config.Token, _token))
                {
                    lastProblem = null;
                    if (Read(line) is { } answer) Answered?.Invoke(answer);
                }
            }
            catch (OperationCanceledException) when (_stop.IsCancellationRequested) { return; }
            catch (Exception e) when (e is HttpRequestException or IOException or OperationCanceledException)
            {
                var why = $"Not hearing phone answers from {_config.Base}: {e.Message}";
                if (why != lastProblem) Problem?.Invoke(why);
                lastProblem = why;
            }
            try { await Task.Delay(Retry, _time, _token); } catch (OperationCanceledException) { return; }
        }
    }

    PushAnswer? Read(string line)
    {
        try
        {
            if (JsonNode.Parse(line) is not JsonObject o || (string?)o["event"] != "message") return null;
            return _store.Take((string?)o["id"], (string?)o["message"] ?? "");
        }
        catch (JsonException) { return null; }
    }

    public void Dispose()
    {
        _stop.Cancel();
        _stop.Dispose();
    }
}
