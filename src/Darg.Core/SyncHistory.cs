using System.Globalization;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;

namespace Darg.Core.Sync;

/// <summary>One sync round as this machine ran it (AUT-0007, the Sync panel's last syncs): when it ended, the state it ended in
/// (its words and reason), what came in (the files the merge changed, counted by kind: "2 cards, 1 report"), what went out
/// (this round's commit counts, "1 card changed", and whether it was pushed), and how many conflicts it met.</summary>
public sealed record SyncHistoryEntry(DateTimeOffset When, SyncKind Kind, string Text, string Reason, string In, string Out, bool Pushed, int Met)
{
    /// <summary>Rounds this entry stands for: rounds that moved nothing and ended alike are one entry (the timer's every 5
    /// minutes would otherwise push every round that did something out of the last 50).</summary>
    public int Times { get; init; } = 1;

    /// <summary>When the first of <see cref="Times"/> rounds ended.</summary>
    public DateTimeOffset? Since { get; init; }

    /// <summary>Nothing came in or went out and no conflict was met.</summary>
    public bool Idle => In.Length == 0 && Out.Length == 0 && Met == 0;

    /// <summary>A later round is folded into this one: both moved nothing and ended in the same words.</summary>
    public bool Folds(SyncHistoryEntry later) => Idle && later.Idle && Kind == later.Kind && Text == later.Text && Reason == later.Reason;

    /// <summary>A failed round: the remote unreachable, or refusing, or the round unable to commit or merge.</summary>
    public bool Failed => Kind is SyncKind.Offline or SyncKind.CantPush;

    /// <summary>The round in a line, without its time: "in 2 cards · out 1 card changed" or "nothing to sync", and the failure
    /// or the conflicts when there were any.</summary>
    public string Line
    {
        get
        {
            var parts = new List<string>();
            if (In.Length > 0) parts.Add($"in: {In}");
            if (Out.Length > 0) parts.Add($"out: {Out}{(Pushed ? "" : ", not pushed")}");
            if (Met > 0) parts.Add(Met == 1 ? "1 conflict met, both sides kept" : $"{Met} conflicts met, both sides kept");
            if (Failed) parts.Add(Reason.Length > 0 && Kind == SyncKind.Offline ? $"offline: {Reason}" : Text);
            else if (Kind is SyncKind.Off or SyncKind.NoRemote or SyncKind.Syncing) parts.Add(Reason.Length > 0 ? $"{Text}: {Reason}" : Text);
            if (parts.Count == 0) parts.Add("nothing to sync");
            if (Times > 1) parts.Add($"{Times} rounds alike since {(Since ?? When).ToLocalTime():HH:mm}");
            return string.Join(" · ", parts);
        }
    }

    public JsonObject ToJson() => new()
    {
        ["when"] = When.ToString("o", CultureInfo.InvariantCulture),
        ["kind"] = Kind.ToString(),
        ["text"] = Text,
        ["reason"] = Reason,
        ["in"] = In,
        ["out"] = Out,
        ["pushed"] = Pushed,
        ["met"] = Met,
        ["times"] = Times,
        ["since"] = Since?.ToString("o", CultureInfo.InvariantCulture),
    };

    public static SyncHistoryEntry? From(JsonNode? n)
    {
        if (n is not JsonObject o) return null;
        if (!DateTimeOffset.TryParse((string?)o["when"], CultureInfo.InvariantCulture, DateTimeStyles.None, out var when)) return null;
        if (!Enum.TryParse<SyncKind>((string?)o["kind"], out var kind)) return null;
        return new SyncHistoryEntry(when, kind, (string?)o["text"] ?? "", (string?)o["reason"] ?? "", (string?)o["in"] ?? "",
            (string?)o["out"] ?? "", o["pushed"] is JsonValue p && p.TryGetValue<bool>(out var pb) && pb,
            o["met"] is JsonValue m && m.TryGetValue<int>(out var mi) ? mi : 0)
        {
            Times = o["times"] is JsonValue tv && tv.TryGetValue<int>(out var ti) && ti > 1 ? ti : 1,
            Since = DateTimeOffset.TryParse((string?)o["since"], CultureInfo.InvariantCulture, DateTimeStyles.None, out var since) ? since : null,
        };
    }
}

/// <summary>The last <see cref="Keep"/> sync rounds of each project on this machine (AUT-0007), kept in the instance folder
/// (<c>sync-history/&lt;project&gt;.json</c>), never in <c>.darg</c>, which would then always have a change to commit.
/// Newest first.</summary>
public static class SyncHistory
{
    public const int Keep = 50;

    static readonly object Gate = new();
    static readonly JsonSerializerOptions Indented = new() { WriteIndented = true };

    public static string FileFor(string projectId, string? instanceFolder = null) =>
        Path.Combine(instanceFolder ?? InstanceConfig.Folder(), "sync-history", ProjectData.Safe(projectId) + ".json");

    /// <summary>A round's result as an entry. What came in leaves out the conflict record and copies the round wrote here
    /// for the conflicts it met, which "1 conflict met" already says.</summary>
    public static SyncHistoryEntry Of(SyncResult r)
    {
        var ours = r.Conflicts.SelectMany(c => c.MineFiles).ToHashSet(StringComparer.OrdinalIgnoreCase);
        var pulled = r.Conflicts.Count == 0 ? r.Pulled
            : r.Pulled.Where(p => !ours.Contains(p) && !p.StartsWith("sync/", StringComparison.OrdinalIgnoreCase)).ToList();
        return new(r.State.When, r.State.Kind, r.State.Text, r.State.Reason,
            Summary(pulled), Outgoing(r.Committed), r.Pushed, r.Conflicts.Count);
    }

    /// <summary>A commit message (or several joined with "; ") without its "Darg: " prefixes; "" for none.</summary>
    static string Outgoing(string? committed) =>
        committed is null ? "" : string.Join(", ", committed.Split("; ").Select(m => m.StartsWith("Darg: ", StringComparison.Ordinal) ? m[6..] : m).Where(m => m.Length > 0));

    /// <summary>Files counted by kind, as the commit messages count them: "2 cards, 1 report"; "" for none.</summary>
    public static string Summary(IEnumerable<string> paths)
    {
        var list = paths.ToList();
        if (list.Count == 0) return "";
        var message = SyncRound.Message(list.Select(p => ('M', p)));
        return message["Darg: ".Length..].Replace(" changed", "", StringComparison.Ordinal);
    }

    /// <summary>The project's rounds, newest first; none when there is no file or it doesn't read.</summary>
    public static List<SyncHistoryEntry> Read(string projectId, string? instanceFolder = null)
    {
        var file = FileFor(projectId, instanceFolder);
        lock (Gate)
        {
            try
            {
                if (!File.Exists(file)) return [];
                return JsonNode.Parse(File.ReadAllText(file))?["rounds"] is JsonArray a
                    ? a.Select(SyncHistoryEntry.From).OfType<SyncHistoryEntry>().OrderByDescending(e => e.When).ToList()
                    : [];
            }
            catch (Exception e) when (e is IOException or UnauthorizedAccessException or JsonException) { return []; }
        }
    }

    /// <summary>Add a round, keeping the newest <see cref="Keep"/>; one that moved nothing and ended as the newest did is
    /// folded into it (<see cref="SyncHistoryEntry.Folds"/>). Answers the list as written, newest first.</summary>
    public static List<SyncHistoryEntry> Add(string projectId, SyncHistoryEntry entry, string? instanceFolder = null)
    {
        var file = FileFor(projectId, instanceFolder);
        lock (Gate)
        {
            var list = Read(projectId, instanceFolder);
            if (list.Count > 0 && list[0].Folds(entry))
                list[0] = entry with { Times = list[0].Times + 1, Since = list[0].Since ?? list[0].When };
            else list.Insert(0, entry);
            list = list.OrderByDescending(e => e.When).Take(Keep).ToList();
            try
            {
                Directory.CreateDirectory(Path.GetDirectoryName(file)!);
                var json = new JsonObject { ["rounds"] = new JsonArray(list.Select(e => (JsonNode)e.ToJson()).ToArray()) }.ToJsonString(Indented);
                var tmp = file + ".tmp";
                File.WriteAllText(tmp, json, new UTF8Encoding(false));
                File.Move(tmp, file, overwrite: true);
            }
            catch (Exception e) when (e is IOException or UnauthorizedAccessException) { }
            return list;
        }
    }
}
