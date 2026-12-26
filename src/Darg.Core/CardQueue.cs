using System.Text.Json;
using System.Text.Json.Serialization;
using System.Text.RegularExpressions;

namespace Darg.Core.Boards;

public sealed class CardQueue
{
    public string Name { get; set; } = "";
    public List<string> Cards { get; set; } = [];
    public bool Paused { get; set; } = true;
    public string? Why { get; set; }
    public string? PausedOn { get; set; }
    public bool CutShort { get; set; }
    public List<string> Started { get; set; } = [];
    public List<string> Released { get; set; } = [];
    public Dictionary<string, QaGate> Gates { get; set; } = new(StringComparer.OrdinalIgnoreCase);

    public int Batch { get; set; } = 1;
    public const int MaxBatch = 50;
    public const int DefaultBatch = 5;

    public string? Profile { get; set; }
    public string? Flow { get; set; }

    [JsonIgnore] public bool HasRun => Started.Count > 0 || Why is not null;

    public bool Has(string id) => Cards.Contains(id, StringComparer.OrdinalIgnoreCase);
    public bool IsStarted(string id) => Started.Contains(id, StringComparer.OrdinalIgnoreCase);
    public bool IsReleased(string id) => Released.Contains(id, StringComparer.OrdinalIgnoreCase);
    public void Release(string id) { if (!IsReleased(id)) Released.Add(id); }
}

public sealed record QaGate(bool Blocking, string Next, string Why);

public abstract record QueueStep
{
    public sealed record Start(string Id) : QueueStep;
    public sealed record CheckQa(string Id, string Next) : QueueStep;
    public sealed record Pause(string Id, string Why) : QueueStep;
    public sealed record Wait(string Why) : QueueStep;
    public sealed record Held(string Why) : QueueStep;
    public sealed record Hold(IReadOnlyList<string> Ids, string Why) : QueueStep;
    public sealed record Finished : QueueStep;
}

public enum QueueAgent { None, Working, Asking, Failed, Stopped, OutOfUsage, CutShort }

public readonly record struct QueueAgentFacts(bool Live, bool Asking, bool CarriesOn, DateTime Created, bool Failed,
    bool Limited = false, bool CutShort = false);

public static class QueueAgents
{
    public static QueueAgent Of(IReadOnlyCollection<QueueAgentFacts> on)
    {
        if (on.Any(a => a.Live))
            return on.Any(a => a.Asking) ? QueueAgent.Asking
                : on.Where(a => a.Live).All(a => a.Limited) ? QueueAgent.OutOfUsage : QueueAgent.Working;
        if (on.Any(a => a.CarriesOn)) return QueueAgent.Working;
        if (on.Count == 0) return QueueAgent.None;
        var newest = on.MaxBy(a => a.Created);
        return newest.CutShort ? QueueAgent.CutShort : newest.Failed ? QueueAgent.Failed : QueueAgent.Stopped;
    }
}

public static class QueueRun
{
    public static QueueStep Next(CardQueue q, Func<string, BoardCard?> find, Func<string, QueueAgent> agent,
        IReadOnlyDictionary<string, BoardCard> index, Func<string, string?>? detail = null)
    {
        string More(string id) => detail?.Invoke(id) is { Length: > 0 } d ? $": {d}" : "";
        if (q.Paused) return new QueueStep.Held(HeldText(q));
        if (q.Batch > 1) return NextBatch(q, find, agent, index, More);
        foreach (var id in q.Started.ToList())
        {
            if (q.IsReleased(id)) continue;
            if (!q.Has(id) || find(id) is not { } c || c.Done) { q.Release(id); continue; }
            var a = agent(id);
            if (a == QueueAgent.Asking || c.InAttention) { q.Release(id); continue; }
            if (a == QueueAgent.Working) return new QueueStep.Wait($"{id} is being worked on{More(id)}.");
            if (a == QueueAgent.OutOfUsage) return new QueueStep.Wait($"{id} waits for the usage limit to reset{More(id)}.");
            if (c.InQa)
            {
                var next = NextCard(q, find, agent, index, adopt: false, out _);
                if (next is null) { q.Release(id); continue; }
                if (q.Gates.TryGetValue(id, out var gate) && gate.Next.Equals(next, StringComparison.OrdinalIgnoreCase))
                {
                    if (!gate.Blocking) { q.Release(id); continue; }
                    return new QueueStep.Wait($"{id} is in QA and {next} waits for it to be done: {gate.Why}");
                }
                return new QueueStep.CheckQa(id, next);
            }
            var how = detail?.Invoke(id) is { Length: > 0 } d ? $" ({d})" : "";
            if (a == QueueAgent.CutShort) return new QueueStep.Hold([id], CutShortText([id], how));
            return a == QueueAgent.Failed
                ? new QueueStep.Pause(id, $"{id}'s agent failed with the card in {c.Column}{how}.")
                : new QueueStep.Pause(id, $"{id}'s agent stopped with the card still in {c.Column}{how}.");
        }
        var start = NextCard(q, find, agent, index, adopt: true, out var waiting);
        if (start is not null)
            return q.IsStarted(start) ? Next(q, find, agent, index, detail) : new QueueStep.Start(start);
        return waiting.Count > 0
            ? new QueueStep.Wait("The rest wait on blockers: " + string.Join("; ", waiting.Select(w => $"{w.Id} on {w.On}")) + ".")
            : new QueueStep.Finished();
    }

    static QueueStep NextBatch(CardQueue q, Func<string, BoardCard?> find, Func<string, QueueAgent> agent,
        IReadOnlyDictionary<string, BoardCard> index, Func<string, string> more)
    {
        var at = new List<string>();
        var cut = new List<string>();
        var limited = false;
        foreach (var id in q.Started.ToList())
        {
            if (q.IsReleased(id)) continue;
            var a = q.Has(id) && find(id) is { Done: false, InAttention: false, InQa: false } ? agent(id) : QueueAgent.None;
            if (a is QueueAgent.Working or QueueAgent.OutOfUsage) { at.Add(id); limited |= a == QueueAgent.OutOfUsage; }
            else if (a == QueueAgent.CutShort) cut.Add(id);
            else q.Release(id);
        }
        var working = at.Count;
        var which = working == 0 ? "" : " (" + string.Join("; ", at.Select(id => id + more(id))) + ")";
        if (cut.Count > 0)
            return new QueueStep.Hold(cut, CutShortText(cut, cut.Count == 1 && more(cut[0]) is { Length: > 2 } m ? $" ({m[2..]})" : ""));
        if (working >= q.Batch) return new QueueStep.Wait($"{working} of {q.Batch} at work{which}.");
        if (limited) return new QueueStep.Wait($"{working} at work{which}; nothing more starts until the usage limit resets.");
        var start = NextCard(q, find, agent, index, adopt: true, out var waiting);
        if (start is not null)
            return q.IsStarted(start) ? NextBatch(q, find, agent, index, more) : new QueueStep.Start(start);
        var blocked = waiting.Count > 0 ? "the rest wait on blockers: " + string.Join("; ", waiting.Select(w => $"{w.Id} on {w.On}")) + "." : "no more to start.";
        if (working > 0) return new QueueStep.Wait($"{working} at work{which}; {blocked}");
        return waiting.Count > 0 ? new QueueStep.Wait("The rest wait on blockers: " + string.Join("; ", waiting.Select(w => $"{w.Id} on {w.On}")) + ".") : new QueueStep.Finished();
    }

    static string? NextCard(CardQueue q, Func<string, BoardCard?> find, Func<string, QueueAgent> agent,
        IReadOnlyDictionary<string, BoardCard> index, bool adopt, out List<(string Id, string On)> waiting)
    {
        waiting = [];
        foreach (var id in q.Cards)
        {
            if (q.IsStarted(id) || q.IsReleased(id)) continue;
            if (find(id) is not { } c || c.Done || c.InQa || c.InAttention) continue;
            if (agent(id) is QueueAgent.Working or QueueAgent.Asking or QueueAgent.OutOfUsage)
            {
                if (adopt) q.Started.Add(id);
                return id;
            }
            var open = Blockers.Open(c.Card, index);
            if (open.Count > 0) { waiting.Add((id, string.Join(", ", open.Select(b => b.Short)))); continue; }
            return id;
        }
        return null;
    }

    public static bool AllDone(CardQueue q, Func<string, BoardCard?> find) =>
        q.Cards.Count > 0 && q.Cards.All(id => find(id) is { Done: true });

    public static void Started(CardQueue q, string id) { if (!q.IsStarted(id)) q.Started.Add(id); }

    public static void Pause(CardQueue q, string why, string? on = null) { q.Paused = true; q.Why = why; q.PausedOn = on; q.CutShort = false; }

    public static void Hold(CardQueue q, string why) { q.Paused = true; q.Why = why; q.PausedOn = null; q.CutShort = true; }

    public static void Resume(CardQueue q, Func<string, QueueAgent>? agent = null)
    {
        if (q.PausedOn is { } failed) { Started(q, failed); q.Release(failed); }
        if (agent is not null)
            foreach (var id in q.Started.Where(id => !q.IsReleased(id) && agent(id) == QueueAgent.CutShort).ToList())
            {
                q.Started.RemoveAll(s => s.Equals(id, StringComparison.OrdinalIgnoreCase));
                q.Gates.Remove(id);
            }
        q.Paused = false; q.Why = null; q.PausedOn = null; q.CutShort = false;
    }

    public static bool Reopened(CardQueue q, Func<string, BoardCard?> find, Func<string, QueueAgent> agent,
        IReadOnlyDictionary<string, BoardCard> index, Func<string, string?>? detail = null)
    {
        if (q.Paused || !q.HasRun) return false;
        switch (Next(q, find, agent, index, detail))
        {
            case QueueStep.Finished: return false;
            case QueueStep.Pause p: Pause(q, p.Why, p.Id); return true;
        }
        var active = q.Started.Where(id => !q.IsReleased(id) && q.Has(id) && find(id) is { Done: false }).ToList();
        var cut = active.Where(id => agent(id) == QueueAgent.CutShort).ToList();
        var going = active.Where(id => agent(id) is QueueAgent.Working or QueueAgent.OutOfUsage or QueueAgent.Asking).ToList();
        var text = "Waiting for you: Darg closed while this queue ran";
        if (cut.Count > 0) text += $"; {Join(cut)} {(cut.Count == 1 ? "was" : "were")} cut short";
        if (going.Count > 0) text += $"; {Join(going)} {(going.Count == 1 ? "carries" : "carry")} on by itself";
        Hold(q, text + ". ▶ Resume " + (cut.Count > 0 ? $"starts {Join(cut)} again and " : "") + "goes on through the rest.");
        return true;
    }

    static string Join(IReadOnlyList<string> ids) =>
        ids.Count == 1 ? ids[0] : string.Join(", ", ids.Take(ids.Count - 1)) + " and " + ids[^1];

    static string CutShortText(IReadOnlyList<string> ids, string how) =>
        $"Waiting for you: {Join(ids)}'s work was cut short{how}. ▶ Resume starts {(ids.Count == 1 ? "it" : "them")} again and goes on through the rest.";

    public static string HeldText(CardQueue q) =>
        q.Why is null ? "Not running yet: press Run to start it."
        : q.CutShort ? q.Why
        : q.PausedOn is { } on ? $"Paused: {q.Why} ▶ Resume moves on past {on}."
        : q.Why;

    public const string StoppedHere = "stopped, paused";
    public const string CutShortHere = "cut short";
    public const string OutOfUsage = "out of usage";

    public static string StateOf(CardQueue q, string id, BoardCard? c, QueueAgent a)
    {
        if (c is null) return "not on a board";
        if (c.Done) return "done";
        if (a == QueueAgent.Working) return "working";
        if (a == QueueAgent.Asking) return "waits on you";
        if (a == QueueAgent.OutOfUsage) return OutOfUsage;
        if (q.PausedOn?.Equals(id, StringComparison.OrdinalIgnoreCase) == true)
            return a == QueueAgent.Stopped || (a == QueueAgent.None && q.IsStarted(id)) ? StoppedHere : "failed";
        if (c.InAttention) return "waits on you";
        if (c.InQa) return q.Gates.TryGetValue(id, out var g) ? g.Blocking ? "in QA, next waits" : "in QA" : "in QA";
        if (a == QueueAgent.CutShort && q.IsStarted(id) && !q.IsReleased(id)) return CutShortHere;
        if (q.IsReleased(id)) return a == QueueAgent.Failed ? "failed" : a == QueueAgent.Stopped ? "stopped" : "moved on";
        return q.IsStarted(id) ? "stopped" : "queued";
    }
}

public static class QueueWith
{
    public const string Default = "Default agent";
    const string ProfilePrefix = "Profile ", FlowPrefix = "Flow ";

    public static string Label(string? profile, string? flow) =>
        flow is { Length: > 0 } ? FlowPrefix + flow : profile is { Length: > 0 } ? ProfilePrefix + profile : Default;

    public static string Label(CardQueue q) => Label(q.Profile, q.Flow);

    public static List<string> Choices(IEnumerable<string> profiles, IEnumerable<string> flows) =>
        [Default, .. profiles.Select(p => ProfilePrefix + p), .. flows.Select(f => FlowPrefix + f)];

    public static (string? Profile, string? Flow)? Parse(string? choice)
    {
        var c = choice?.Trim() ?? "";
        if (c.Length == 0 || c.Equals(Default, StringComparison.OrdinalIgnoreCase)) return (null, null);
        if (c.StartsWith(ProfilePrefix, StringComparison.OrdinalIgnoreCase) && c.Length > ProfilePrefix.Length) return (c[ProfilePrefix.Length..].Trim(), null);
        if (c.StartsWith(FlowPrefix, StringComparison.OrdinalIgnoreCase) && c.Length > FlowPrefix.Length) return (null, c[FlowPrefix.Length..].Trim());
        return null;
    }

    public static string? Resolve(string? profile, string? flow, IEnumerable<string> profiles, IEnumerable<string> flows, out string? useProfile, out string? useFlow)
    {
        useProfile = useFlow = null;
        profile = string.IsNullOrWhiteSpace(profile) ? null : profile.Trim();
        flow = string.IsNullOrWhiteSpace(flow) ? null : flow.Trim();
        if (profile is not null && flow is not null) return "A queue runs a profile or a flow, not both.";
        if (profile is not null)
        {
            useProfile = profiles.FirstOrDefault(p => p.Equals(profile, StringComparison.OrdinalIgnoreCase));
            if (useProfile is null) return $"No profile \"{profile}\". Profiles: {Names(profiles)}.";
        }
        if (flow is not null)
        {
            useFlow = flows.FirstOrDefault(f => f.Equals(flow, StringComparison.OrdinalIgnoreCase));
            if (useFlow is null) return $"No flow \"{flow}\". Flows: {Names(flows)}.";
        }
        return null;
    }

    static string Names(IEnumerable<string> names) => names.Any() ? string.Join(", ", names) : "none";
}

public static class QueueOrder
{
    public static bool Open(BoardCard c) => !c.Done && !c.InQa && !c.InAttention;

    public static List<string> ForBoard(string board, IReadOnlyList<BoardCard> cards)
    {
        var index = Blockers.Index(cards);
        var ids = cards.Where(c => c.Board.Equals(board, StringComparison.OrdinalIgnoreCase) && Open(c)).Select(c => c.Card.Id);
        return Sort(WithBlockers(ids, index), index);
    }

    public static List<string> WithBlockers(IEnumerable<string> ids, IReadOnlyDictionary<string, BoardCard> index)
    {
        var asked = ids.Where(index.ContainsKey).Select(id => index[id].Card.Id).Distinct(StringComparer.OrdinalIgnoreCase).ToList();
        var askedSet = asked.ToHashSet(StringComparer.OrdinalIgnoreCase);
        var all = new List<string>();
        var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        void Pull(BoardCard c)
        {
            foreach (var b in c.Card.BlockedBy)
            {
                if (askedSet.Contains(b) || !index.TryGetValue(b, out var bc) || !Open(bc) || !seen.Add(bc.Card.Id)) continue;
                Pull(bc);
                all.Add(bc.Card.Id);
            }
        }
        foreach (var id in asked)
        {
            Pull(index[id]);
            if (seen.Add(id)) all.Add(id);
        }
        return Sort(all, index);
    }

    public static List<string> Sort(IReadOnlyList<string> ids, IReadOnlyDictionary<string, BoardCard> index)
    {
        var set = new HashSet<string>(ids, StringComparer.OrdinalIgnoreCase);
        var waits = ids.ToDictionary(id => id, id => (index.TryGetValue(id, out var c) ? c.Card.BlockedBy : [])
            .Where(b => set.Contains(b) && !b.Equals(id, StringComparison.OrdinalIgnoreCase)).ToHashSet(StringComparer.OrdinalIgnoreCase),
            StringComparer.OrdinalIgnoreCase);
        var done = new List<string>();
        var placed = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        while (done.Count < ids.Count)
        {
            var next = ids.FirstOrDefault(id => !placed.Contains(id) && waits[id].All(placed.Contains));
            next ??= ids.First(id => !placed.Contains(id));
            placed.Add(next);
            done.Add(next);
        }
        return done;
    }

    public static List<string> Add(CardQueue q, IEnumerable<string> ids, IReadOnlyDictionary<string, BoardCard> index)
    {
        var added = WithBlockers(ids, index).Where(id => !q.Has(id)).ToList();
        foreach (var id in added) Forget(q, id);
        q.Cards.AddRange(added);
        return added;
    }

    public static bool Remove(CardQueue q, string id)
    {
        var gone = q.Cards.RemoveAll(c => c.Equals(id, StringComparison.OrdinalIgnoreCase)) > 0;
        Forget(q, id);
        return gone;
    }

    static void Forget(CardQueue q, string id)
    {
        q.Started.RemoveAll(c => c.Equals(id, StringComparison.OrdinalIgnoreCase));
        q.Released.RemoveAll(c => c.Equals(id, StringComparison.OrdinalIgnoreCase));
        q.Gates.Remove(id);
        foreach (var k in q.Gates.Where(g => g.Value.Next.Equals(id, StringComparison.OrdinalIgnoreCase)).Select(g => g.Key).ToList())
            q.Gates.Remove(k);
        if (q.PausedOn?.Equals(id, StringComparison.OrdinalIgnoreCase) == true) q.PausedOn = null;
    }

    public static bool MoveBefore(CardQueue q, IEnumerable<string> ids, string? before)
    {
        var moving = ids.Select(i => q.Cards.FirstOrDefault(c => c.Equals(i, StringComparison.OrdinalIgnoreCase))).OfType<string>().Distinct().ToList();
        if (moving.Count == 0) return false;
        var old = q.Cards.ToList();
        var rest = old.Where(c => !moving.Contains(c)).ToList();
        var at = before is null ? -1 : rest.FindIndex(c => c.Equals(before, StringComparison.OrdinalIgnoreCase));
        rest.InsertRange(at < 0 ? rest.Count : at, moving);
        if (rest.SequenceEqual(old)) return false;
        q.Cards.Clear(); q.Cards.AddRange(rest);
        return true;
    }

    public static bool Shift(CardQueue q, string id, int by)
    {
        var at = q.Cards.FindIndex(c => c.Equals(id, StringComparison.OrdinalIgnoreCase));
        var to = at + by;
        if (at < 0 || to < 0 || to >= q.Cards.Count) return false;
        (q.Cards[at], q.Cards[to]) = (q.Cards[to], q.Cards[at]);
        return true;
    }
}

public static class QueueCheck
{
    public static readonly TimeSpan Timeout = TimeSpan.FromSeconds(90);

    public static string Prompt(Card card, string cardText, Card next, string nextText) =>
        $"""
        A queue of tickets runs one at a time. Ticket {card.Id} has been worked on and is waiting for a person to check it (QA).
        The next ticket in the queue is {next.Id}. Decide whether work on {next.Id} should wait until {card.Id}'s QA check has passed.

        It is BLOCKING when {next.Id} builds on, changes or depends on what {card.Id} did in a way that a failed QA check would
        undo or change (the same code, screen or behaviour, or something {card.Id}'s How to check says is not yet verified).
        It is NOT BLOCKING when {next.Id} is separate work that would stand whatever the QA check finds.

        Reply with exactly one line: BLOCKING or NOT BLOCKING, then a colon and at most 15 words saying why.

        ===== {card.Id} (in QA) =====
        {Cut(cardText)}

        ===== {next.Id} (next) =====
        {Cut(nextText)}
        """;

    static string Cut(string text) => text.Length <= 6000 ? text : text[..6000] + "\n…";

    const string Marks = @"[\s*_`""'“”‘’#>]";

    static readonly Regex Answer = new($@"^(?<verdict>not[\s\-_]*blocking|non[\s\-_]*blocking|blocking)\b{Marks}*(?:[:\-–—.,]{Marks}*)?(?<why>.*)$",
        RegexOptions.IgnoreCase | RegexOptions.CultureInvariant);

    public static (bool Blocking, string Why)? Parse(string? reply)
    {
        if (string.IsNullOrWhiteSpace(reply)) return null;
        var line = reply.Replace("\r", "").Split('\n').Select(l => l.Trim()).FirstOrDefault(l => l.Length > 0) ?? "";
        line = Regex.Replace(line, $"^{Marks}+", "");
        line = Regex.Replace(line, $@"^(answer|verdict|reply){Marks}*:{Marks}*", "", RegexOptions.IgnoreCase);
        var m = Answer.Match(line);
        if (!m.Success) return null;
        var verdict = m.Groups["verdict"].Value.ToLowerInvariant();
        var why = Regex.Replace(m.Groups["why"].Value, $@"({Marks}|\.)+$", "");
        why = Regex.Replace(why, @"\*\*|`", "");
        return (verdict.StartsWith("blocking", StringComparison.Ordinal), why.Length > 0 ? why : "no reason given");
    }
}

public static class QueueStore
{
    public const string FileName = "queues.json";

    static readonly JsonSerializerOptions Options = new() { WriteIndented = true, PropertyNamingPolicy = JsonNamingPolicy.CamelCase };

    sealed class Saved { public List<CardQueue> Queues { get; set; } = []; }

    public static string PathFor(string projectId, string instanceFolder) =>
        System.IO.Path.Combine(ProjectData.Root(projectId, instanceFolder), FileName);

    public static List<CardQueue> Load(IFileStore files, string file)
    {
        try
        {
            if (!files.Exists(file)) return [];
            var queues = JsonSerializer.Deserialize<Saved>(files.ReadAllText(file), Options)?.Queues ?? [];
            foreach (var q in queues) q.Gates = new Dictionary<string, QaGate>(q.Gates ?? [], StringComparer.OrdinalIgnoreCase);
            return queues;
        }
        catch (Exception e) when (e is IOException or JsonException or UnauthorizedAccessException) { return []; }
    }

    public static void Save(IFileStore files, string file, IEnumerable<CardQueue> queues)
    {
        var tmp = file + ".tmp";
        files.WriteAllText(tmp, JsonSerializer.Serialize(new Saved { Queues = queues.ToList() }, Options));
        files.Move(tmp, file, overwrite: true);
    }

    public static string NameFor(string? wanted, IEnumerable<CardQueue> queues)
    {
        var name = string.IsNullOrWhiteSpace(wanted) ? "Queue" : wanted.Trim();
        var taken = queues.Select(q => q.Name).ToHashSet(StringComparer.OrdinalIgnoreCase);
        if (!taken.Contains(name)) return name;
        for (var n = 2; ; n++) if (!taken.Contains($"{name} {n}")) return $"{name} {n}";
    }

    public static string? Rename(CardQueue q, string? wanted, IEnumerable<CardQueue> queues)
    {
        var name = wanted?.Trim() ?? "";
        if (name.Length == 0) return "A queue needs a name.";
        if (queues.Any(o => o != q && o.Name.Equals(name, StringComparison.OrdinalIgnoreCase))) return $"There's a queue called {name} already.";
        q.Name = name;
        return null;
    }

    public static bool Move(List<CardQueue> queues, int from, int to)
    {
        if (from < 0 || from >= queues.Count) return false;
        to = Math.Clamp(to, 0, queues.Count - 1);
        if (from == to) return false;
        var q = queues[from];
        queues.RemoveAt(from);
        queues.Insert(to, q);
        return true;
    }
}

public enum LaneMark { None, Finished, NeedsWork }

public static class LaneMarks
{
    public static LaneMark Of(BoardCard? c)
    {
        if (c is null) return LaneMark.None;
        if (c.Done) return LaneMark.Finished;
        if (c.InQa || c.InAttention) return LaneMark.None;
        if (BoardColumns.IsRework(c.Column) || CardIndex.QaNotesOf(c.Card.Sections).Length > 0) return LaneMark.NeedsWork;
        return LaneMark.None;
    }
}
