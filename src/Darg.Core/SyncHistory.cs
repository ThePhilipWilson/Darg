using System.Globalization;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;

namespace Darg.Core.Sync;

public sealed record SyncHistoryEntry(DateTimeOffset When, SyncKind Kind, string Text, string Reason, string In, string Out, bool Pushed, int Met)
{
    public int Times { get; init; } = 1;

    public DateTimeOffset? Since { get; init; }

    public bool Idle => In.Length == 0 && Out.Length == 0 && Met == 0;

    public bool Folds(SyncHistoryEntry later) => Idle && later.Idle && Kind == later.Kind && Text == later.Text && Reason == later.Reason;

    public bool Failed => Kind is SyncKind.Offline or SyncKind.CantPush;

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

public static class SyncHistory
{
    public const int Keep = 50;

    static readonly object Gate = new();
    static readonly JsonSerializerOptions Indented = new() { WriteIndented = true };

    public static string FileFor(string projectId, string instanceFolder) =>
        Path.Combine(instanceFolder, "sync-history", ProjectData.Safe(projectId) + ".json");

    public static SyncHistoryEntry Of(SyncResult r)
    {
        var ours = r.Conflicts.SelectMany(c => c.MineFiles).ToHashSet(StringComparer.OrdinalIgnoreCase);
        var pulled = r.Conflicts.Count == 0 ? r.Pulled
            : r.Pulled.Where(p => !ours.Contains(p) && !p.StartsWith("sync/", StringComparison.OrdinalIgnoreCase)).ToList();
        return new(r.State.When, r.State.Kind, r.State.Text, r.State.Reason,
            Summary(pulled), Outgoing(r.Committed), r.Pushed, r.Conflicts.Count);
    }

    static string Outgoing(string? committed) =>
        committed is null ? "" : string.Join(", ", committed.Split("; ").Select(m => m.StartsWith("Darg: ", StringComparison.Ordinal) ? m[6..] : m).Where(m => m.Length > 0));

    public static string Summary(IEnumerable<string> paths)
    {
        var list = paths.ToList();
        if (list.Count == 0) return "";
        var message = SyncRound.Message(list.Select(p => ('M', p)));
        return message["Darg: ".Length..].Replace(" changed", "", StringComparison.Ordinal);
    }

    public static List<SyncHistoryEntry> Read(string projectId, string instanceFolder)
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

    public static List<SyncHistoryEntry> Add(string projectId, SyncHistoryEntry entry, string instanceFolder)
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
