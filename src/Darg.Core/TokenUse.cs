using System.Globalization;
using System.Text.Json;
using System.Text.Json.Nodes;
using System.Text.Json.Serialization;

namespace Darg.Core.Agents;

/// <summary>Tokens one model used, and what they would cost on the API (WOR-0249). A result line's <c>modelUsage</c>
/// gives these per model, counted from the start of the claude process (measured on 2.1.326, 2026-11-30: a second turn's
/// numbers include the first's), so a turn's own share is the difference from the turn before (<see cref="TokenTally"/>).</summary>
public sealed record ModelTokens(
    [property: JsonPropertyName("model")] string Model,
    [property: JsonPropertyName("in")] long Input,
    [property: JsonPropertyName("out")] long Output,
    [property: JsonPropertyName("cacheRead")] long CacheRead,
    [property: JsonPropertyName("cacheWrite")] long CacheWrite,
    [property: JsonPropertyName("cost")] double Cost)
{
    [JsonIgnore] public long Total => Input + Output + CacheRead + CacheWrite;

    /// <summary>A result line's <c>modelUsage</c>, one per model; empty when it has none (an older CLI, fake claude's old lines).</summary>
    public static IReadOnlyList<ModelTokens> FromModelUsage(JsonNode? n)
    {
        var list = new List<ModelTokens>();
        foreach (var (model, v) in n as JsonObject ?? [])
            if (v is JsonObject u)
                list.Add(new(model, Long(u["inputTokens"]), Long(u["outputTokens"]), Long(u["cacheReadInputTokens"]),
                    Long(u["cacheCreationInputTokens"]), Num(u["costUSD"])));
        return list;
    }

    static long Long(JsonNode? n) => n is JsonValue v && v.TryGetValue<double>(out var d) && double.IsFinite(d) && d > 0 ? (long)d : 0;
    static double Num(JsonNode? n) => n is JsonValue v && v.TryGetValue<double>(out var d) && double.IsFinite(d) && d > 0 ? d : 0;
}

/// <summary>A claude process's running totals, so each turn's own use can be told from them (WOR-0249). One per
/// <see cref="AgentSession"/>. A resumed process doesn't count from nothing: it carries on from the conversation file's
/// last <c>cost-state</c> line, which the CLI writes only when its process exits cleanly (measured on 2.1.326,
/// 2026-11-30: a resume after a clean exit reported the conversation's totals plus its own turn; one after Darg closed,
/// with no line written since, reported the last line's totals plus its turn, however many turns had come since). So a
/// resume starts its tally from that line (<see cref="CarryOn"/>, <see cref="CostState"/>), never from what Darg saw.</summary>
public sealed class TokenTally
{
    readonly Dictionary<string, ModelTokens> _seen = new(StringComparer.Ordinal);

    /// <summary>Starts from the totals a resumed process carries on from (<see cref="CostState"/>): what it reports again
    /// is not this turn's.</summary>
    public void CarryOn(IEnumerable<ModelTokens> totals)
    {
        lock (_seen)
            foreach (var t in totals) _seen[t.Model] = t;
    }

    /// <summary>The totals a <c>--resume</c> of a conversation carries on from: its file's last <c>cost-state</c> line's
    /// <c>modelUsage</c>. Empty with no such line (no process of it has exited cleanly yet: the resume counts from nothing),
    /// no file, or one that can't be read.</summary>
    public static IReadOnlyList<ModelTokens> CostState(string? conversationFile)
    {
        if (conversationFile is null) return [];
        try
        {
            IReadOnlyList<ModelTokens> last = [];
            using var f = new FileStream(conversationFile, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete);
            using var r = new StreamReader(f);
            for (var line = r.ReadLine(); line is not null; line = r.ReadLine())
            {
                if (!line.Contains("\"cost-state\"", StringComparison.Ordinal)) continue; // most lines: not parsed at all
                try
                {
                    if (JsonNode.Parse(line) is JsonObject n && (string?)n["type"] == "cost-state") last = ModelTokens.FromModelUsage(n["modelUsage"]);
                }
                catch (Exception e) when (e is JsonException or InvalidOperationException) { } // half written: the one before stands
            }
            return last;
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException) { return []; }
    }

    /// <summary>What this turn used, from the process's totals as it ended: each model's totals less what the turn before
    /// ended on. A total that went down (a process counting afresh, as one that didn't carry the base it was given on
    /// would) is taken whole. Models with nothing new are left out.</summary>
    public IReadOnlyList<ModelTokens> Turn(IReadOnlyList<ModelTokens> totals)
    {
        var used = new List<ModelTokens>();
        lock (_seen)
            foreach (var t in totals)
            {
                var d = _seen.TryGetValue(t.Model, out var was) && !Fell(was, t)
                    ? new ModelTokens(t.Model, t.Input - was.Input, t.Output - was.Output, t.CacheRead - was.CacheRead,
                        t.CacheWrite - was.CacheWrite, Math.Max(0, t.Cost - was.Cost))
                    : t;
                _seen[t.Model] = t;
                if (d.Total > 0 || d.Cost > 0) used.Add(d);
            }
        return used;
    }

    static bool Fell(ModelTokens was, ModelTokens now) =>
        now.Input < was.Input || now.Output < was.Output || now.CacheRead < was.CacheRead || now.CacheWrite < was.CacheWrite;
}

/// <summary>One agent turn's use, as the ledger keeps it: who used it (project, agent, its kind, card and queue) and what.</summary>
public sealed record TokenEntry
{
    [JsonPropertyName("at")] public DateTimeOffset At { get; init; }
    /// <summary>The project's id; empty for a Fettle chat of no project.</summary>
    [JsonPropertyName("project")] public string Project { get; init; } = "";
    [JsonPropertyName("projectName")] public string? ProjectName { get; init; }
    [JsonPropertyName("agent")] public string Agent { get; init; } = "";
    [JsonPropertyName("agentName")] public string? AgentName { get; init; }
    /// <summary>What the agent was for (<see cref="AgentPurposes"/>, or <c>fettle</c>).</summary>
    [JsonPropertyName("kind")] public string? Kind { get; init; }
    [JsonPropertyName("card")] public string? Card { get; init; }
    /// <summary>The queue that started its card, if one did.</summary>
    [JsonPropertyName("queue")] public string? Queue { get; init; }
    [JsonPropertyName("models")] public List<ModelTokens> Models { get; init; } = [];

    [JsonIgnore] public long Tokens => Models.Sum(m => m.Total);
    [JsonIgnore] public double Cost => Models.Sum(m => m.Cost);
}

/// <summary>Where Darg's agents' tokens went (WOR-0249): a line per agent turn in <c>token-use.jsonl</c> beside
/// instance.json, written as each turn ends, read by the usage bar's breakdown and the API's <c>token-use</c>. Only Darg's
/// own agents are in it, as only they feed the usage bar; use in a terminal, and Haiku's one-line answers (model picks,
/// titles), aren't. Entries older than <see cref="Keep"/> are dropped as the file is attached.</summary>
public sealed class TokenLedger
{
    public const string FileName = "token-use.jsonl";
    /// <summary>How long entries are kept: past the week the bar's longest window covers.</summary>
    public static readonly TimeSpan Keep = TimeSpan.FromDays(8);

    /// <summary>The one the app writes. Until <see cref="Attach"/> it keeps entries in memory only, so tests that run
    /// sessions don't write into a real instance.</summary>
    public static TokenLedger Shared { get; } = new();

    readonly object _lock = new();
    readonly List<TokenEntry> _memory = [];
    string? _file;
    // writes go one after another, off the caller's thread (a turn ends on the UI thread)
    Task _tail = Task.CompletedTask;

    public static string PathFor(string? instanceFolder = null) => Path.Combine(instanceFolder ?? InstanceConfig.Folder(), FileName);

    static readonly JsonSerializerOptions Json = new() { DefaultIgnoreCondition = JsonIgnoreCondition.WhenWritingNull };

    /// <summary>Writes to the instance's file from here on, dropping entries past <see cref="Keep"/> once (off the caller's thread).</summary>
    public void Attach(string? instanceFolder = null, DateTimeOffset? now = null)
    {
        var path = PathFor(instanceFolder);
        var cutoff = (now ?? DateTimeOffset.Now) - Keep;
        lock (_lock)
        {
            _file = path;
            _memory.Clear();
            _tail = _tail.ContinueWith(_ => Prune(path, cutoff), TaskScheduler.Default);
        }
    }

    static void Prune(string path, DateTimeOffset cutoff)
    {
        try
        {
            if (!File.Exists(path)) return;
            var lines = File.ReadAllLines(path);
            var kept = lines.Where(l => Parse(l) is { } e && e.At >= cutoff).ToList();
            if (kept.Count < lines.Length) File.WriteAllLines(path, kept);
        }
        catch (IOException) { }
        catch (UnauthorizedAccessException) { }
    }

    /// <summary>Notes a turn's use (nothing when it used none). Safe from any thread: the line is appended in the background, in order.</summary>
    public void Add(TokenEntry e)
    {
        if (e.Models.Count == 0) return;
        lock (_lock)
        {
            if (_file is null) { _memory.Add(e); return; }
            var file = _file;
            var line = JsonSerializer.Serialize(e, Json) + "\n";
            _tail = _tail.ContinueWith(_ => Append(file, line), TaskScheduler.Default);
        }
    }

    static void Append(string file, string line)
    {
        try
        {
            Directory.CreateDirectory(Path.GetDirectoryName(file)!);
            File.AppendAllText(file, line);
        }
        catch (IOException) { } // a missed line only leaves that turn out of the breakdown
        catch (UnauthorizedAccessException) { }
    }

    /// <summary>Every entry at or after <paramref name="since"/>, oldest first, once the writes asked for so far are done.
    /// Reads the file: call it off the UI thread.</summary>
    public List<TokenEntry> Since(DateTimeOffset since)
    {
        string? file;
        Task tail;
        lock (_lock)
        {
            if (_file is null) return _memory.Where(e => e.At >= since).ToList();
            file = _file;
            tail = _tail;
        }
        tail.Wait();
        var list = new List<TokenEntry>();
        try
        {
            if (!File.Exists(file)) return list;
            using var stream = new FileStream(file, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete);
            using var reader = new StreamReader(stream);
            while (reader.ReadLine() is { } line)
                if (Parse(line) is { } e && e.At >= since) list.Add(e);
        }
        catch (IOException) { }
        catch (UnauthorizedAccessException) { }
        return list;
    }

    static TokenEntry? Parse(string line)
    {
        if (string.IsNullOrWhiteSpace(line)) return null;
        try { return JsonSerializer.Deserialize<TokenEntry>(line, Json); }
        catch (JsonException) { return null; } // a line cut short by a crash
    }
}

/// <summary>The periods the breakdown covers, and the ways it groups (WOR-0249).</summary>
public static class TokenBreakdown
{
    public const string Window = "window", Today = "today", Week = "week";
    public const string ByProject = "project", ByAgent = "agent", ByQueue = "queue", ByCard = "card", ByKind = "kind", ByModel = "model";
    public static readonly string[] Groupings = [ByProject, ByAgent, ByQueue, ByCard, ByKind, ByModel];

    /// <summary>Where a period starts: the 5-hour window's start (its reset less 5 hours, else 5 hours ago), 04:00 today as
    /// the work timer's day does, or the week's (its reset less 7 days, else 7 days ago).</summary>
    public static DateTimeOffset Start(string period, DateTimeOffset now, UsageMeter? meter = null)
    {
        meter ??= UsageMeter.Shared;
        return period switch
        {
            Today => WorkTimer.DayStart(now),
            Week => meter.Window(UsageWindow.Week)?.ResetsAt is { } w && w > now ? w - TimeSpan.FromDays(7) : now - TimeSpan.FromDays(7),
            _ => meter.Window(UsageWindow.FiveHour)?.ResetsAt is { } r && r > now ? r - TimeSpan.FromHours(5) : now - TimeSpan.FromHours(5),
        };
    }

    /// <summary>The entries grouped one way, heaviest first by API-equivalent cost (which weighs models and token kinds as
    /// usage roughly does; tokens alone are mostly cheap cache reads), then tokens. Shares are of the whole. Entries with
    /// nothing to group by (no card, no queue) go in one row named for that, so the shares still add up.</summary>
    public static List<TokenRow> Group(IEnumerable<TokenEntry> entries, string by)
    {
        var all = entries.ToList();
        var rows = by == ByModel
            ? all.SelectMany(e => e.Models).GroupBy(m => m.Model)
                .Select(g => new TokenRow(g.Key, g.Key, null, g.Sum(m => m.Cost), g.Sum(m => m.Total), g.Count())).ToList()
            : all.GroupBy(e => KeyOf(e, by) ?? "")
                .Select(g => new TokenRow(g.Key, LabelOf(g.ToList(), by, g.Key), DetailOf(g.ToList(), by), g.Sum(e => e.Cost), g.Sum(e => e.Tokens), g.Count())
                    { Project = g.Last().Project, Kind = g.Last().Kind })
                .ToList();
        var cost = rows.Sum(r => r.Cost);
        var tokens = rows.Sum(r => r.Tokens);
        return rows
            .Select(r => r with { Share = cost > 0 ? r.Cost / cost : tokens > 0 ? (double)r.Tokens / tokens : 0 })
            .OrderBy(r => r.Key.Length == 0) // "none" last, whatever its size
            .ThenByDescending(r => r.Cost).ThenByDescending(r => r.Tokens)
            .ToList();
    }

    /// <summary>The API's <c>token-use</c> (WOR-0249): {period?: window|today|week, by?: one grouping, top?: rows per group
    /// (default 10)}. Reads the ledger: call it off the UI thread.</summary>
    public static JsonObject Report(ApiArgs a, TokenLedger? ledger = null, UsageMeter? meter = null, DateTimeOffset? at = null)
    {
        var period = a.Get("period")?.Trim().ToLowerInvariant() ?? Window;
        if (period is not (Window or Today or Week)) throw new ApiError($"period takes window, today or week, not \"{period}\".");
        var by = a.Get("by")?.Trim().ToLowerInvariant();
        if (by is not null && !Groupings.Contains(by)) throw new ApiError($"by takes {string.Join(", ", Groupings)}, not \"{by}\".");
        var top = int.TryParse(a.Get("top"), NumberStyles.Integer, CultureInfo.InvariantCulture, out var t) && t > 0 ? t : 10;
        var now = at ?? DateTimeOffset.Now;
        var since = Start(period, now, meter);
        var entries = (ledger ?? TokenLedger.Shared).Since(since);
        var groups = new JsonObject();
        foreach (var g in by is null ? Groupings : [by])
        {
            var rows = Group(entries, g);
            groups[g] = new JsonArray(rows.Take(top).Select(r => (JsonNode)new JsonObject
            {
                ["key"] = r.Key, ["label"] = r.Label, ["detail"] = r.Detail, ["share"] = Math.Round(r.Share, 4),
                ["tokens"] = r.Tokens, ["turns"] = r.Turns, ["cost"] = Math.Round(r.Cost, 4),
            }).ToArray());
            if (rows.Count > top) groups[g + "More"] = rows.Count - top;
        }
        return new JsonObject
        {
            ["period"] = period, ["since"] = since.ToString("o", CultureInfo.InvariantCulture), ["turns"] = entries.Count,
            ["tokens"] = entries.Sum(e => e.Tokens), ["cost"] = Math.Round(entries.Sum(e => e.Cost), 4),
            ["note"] = "Darg's own agents only, by cost at API prices (a stand-in for usage weight). Terminal use and Haiku one-shots aren't counted.",
            ["groups"] = groups,
        };
    }

    static string? KeyOf(TokenEntry e, string by) => by switch
    {
        ByProject => e.Project,
        ByAgent => e.Agent,
        ByQueue => e.Queue,
        ByCard => e.Card,
        ByKind => e.Kind ?? AgentPurposes.Chat,
        _ => null,
    };

    // the newest name it went by (an agent is retitled after its first turn; a Fettle chat's entries carry no project name)
    static string LabelOf(List<TokenEntry> g, string by, string key) => by switch
    {
        ByProject => key.Length == 0 ? "No project (Fettle)" : g.Select(e => e.ProjectName).LastOrDefault(n => n is { Length: > 0 }) ?? key,
        ByAgent => g.Select(e => e.AgentName).LastOrDefault(n => n is { Length: > 0 }) ?? (key.Length == 0 ? "Unnamed agent" : key),
        ByQueue => key.Length == 0 ? "Not started by a queue" : key,
        // a card agent is named for its card ("WOR-0249 Click the usage bar…"), which gives the card's title too
        ByCard => key.Length == 0 ? "No card (chats, Fettle, planners)"
            : g.Select(e => e.AgentName).LastOrDefault(n => n is not null && n.StartsWith(key + " ", StringComparison.OrdinalIgnoreCase)) ?? key,
        ByKind => KindLabel(key),
        _ => key,
    };

    /// <summary>A short second line: for an agent, its project, kind and card; for a card, its project and agents; for a
    /// queue or project, how many agents.</summary>
    static string? DetailOf(List<TokenEntry> g, string by)
    {
        var last = g[^1];
        var agents = g.Select(e => e.Agent).Distinct().Count();
        string AgentCount() => agents == 1 ? "1 agent" : $"{agents} agents";
        return by switch
        {
            ByAgent => string.Join(" · ", new[] { last.ProjectName ?? NullIfEmpty(last.Project), KindLabel(last.Kind ?? AgentPurposes.Chat).ToLowerInvariant(), last.Card }.OfType<string>()),
            ByCard when last.Card is not null => string.Join(" · ", new[] { last.ProjectName, AgentCount() }.OfType<string>()),
            ByProject or ByQueue or ByCard or ByKind => AgentCount(),
            _ => null,
        };
    }

    static string? NullIfEmpty(string s) => s.Length == 0 ? null : s;

    public static string KindLabel(string kind) => kind switch
    {
        AgentPurposes.Work => "Card work",
        AgentPurposes.Rework => "Rework",
        AgentPurposes.Qa => "QA",
        AgentPurposes.Improve => "Improve",
        AgentPurposes.Flow => "Flow stage",
        AgentPurposes.Plan => "Planner",
        "fettle" => "Fettle",
        _ => "Chat",
    };

    /// <summary>A token count as the breakdown shows it: "950", "12.3k", "4.1M".</summary>
    public static string Count(long n) =>
        n >= 1_000_000 ? (n / 1_000_000d).ToString(n >= 10_000_000 ? "0" : "0.0", CultureInfo.InvariantCulture) + "M"
        : n >= 1_000 ? (n / 1_000d).ToString(n >= 10_000 ? "0" : "0.0", CultureInfo.InvariantCulture) + "k"
        : n.ToString(CultureInfo.InvariantCulture);
}

/// <summary>One row of the breakdown: what it is, what it used, and its share of the whole (0 to 1).</summary>
public sealed record TokenRow(string Key, string Label, string? Detail, double Cost, long Tokens, int Turns)
{
    public double Share { get; init; }
    /// <summary>The project of the newest entry in it (an agent's or card's own), so a row can open what it names.</summary>
    public string? Project { get; init; }
    /// <summary>The kind of the newest entry in it (an agent's own: <c>fettle</c> for a Fettle chat).</summary>
    public string? Kind { get; init; }
}
