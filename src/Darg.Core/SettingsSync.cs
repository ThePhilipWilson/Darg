using System.Text.Json;
using System.Text.Json.Nodes;

namespace Darg.Core.Sync;

public static class SettingsSync
{
    public const string Key = "~settings";

    public static readonly TimeSpan Quiet = TimeSpan.FromSeconds(5);

    public static readonly TimeSpan StartWait = TimeSpan.FromSeconds(3);

    public static SyncRequest? Request(string instanceFolder, IHubCli hub, MachineMark machine, IFileStore store)
    {
        var folder = SyncedFolder.Path(instanceFolder);
        if (SettingsRepo.Read(instanceFolder) is not { } c || !DiskProjectData.IsSynced(folder)) return null;
        var head = CardTravel.Git(folder, "symbolic-ref", "--short", "HEAD");
        var branch = head.Code == 0 && head.Output.Trim() is { Length: > 0 } b ? b : "main";
        if (CardTravel.Git(folder, "config", "user.email").Output.Trim().Length == 0)
        {
            CardTravel.Git(folder, "config", "user.name", "Darg");
            CardTravel.Git(folder, "config", "user.email", "darg@localhost");
        }
        return new SyncRequest(folder, machine, hub, branch, "origin", c.Account) { Describe = changes => Message(folder, changes, store) };
    }

    public static SyncResult Round(string instanceFolder, IHubCli hub, MachineMark machine, IFileStore store) =>
        Request(instanceFolder, hub, machine, store) is { } r ? SyncRound.Run(r) : new SyncResult(SyncState.Off("the settings repo isn't connected"), null, [], [], false);

    public static string Message(string folder, IEnumerable<(char Status, string Path)> changes, IFileStore store)
    {
        var settings = new List<string>();
        bool profiles = false, starters = false, ntfy = false, projects = false, lastOpen = false, record = false;
        var flows = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        var chats = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        var mine = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        var files = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        foreach (var (status, raw) in changes)
        {
            var path = raw.Replace('\\', '/');
            var seg = path.Split('/');
            if (MineCopy.Is(path)) { mine.Add(path); continue; }
            switch (seg[0].ToLowerInvariant())
            {
                case "settings.json" when seg.Length == 1:
                    foreach (var s in SettingsChanged(folder, status, store)) if (!settings.Contains(s)) settings.Add(s);
                    break;
                case "profiles.md" when seg.Length == 1: profiles = true; break;
                case "ntfy.json" when seg.Length == 1: ntfy = true; break;
                case "projects.json" when seg.Length == 1: projects = true; break;
                case "last-open.json" when seg.Length == 1: lastOpen = true; break;
                case "flows" when seg.Length > 1:
                    if (path.EndsWith(".md", StringComparison.OrdinalIgnoreCase)) flows.Add(path); else starters = true;
                    break;
                case "chats" when seg.Length > 1: chats.Add(seg[1]); break;
                case "sync": record = true; break;
                default: files.Add(path); break;
            }
        }
        var parts = new List<string>(settings);
        if (profiles) parts.Add("model profiles");
        if (flows.Count > 0) parts.Add(Count(flows.Count, "flow"));
        else if (starters) parts.Add("flow starters");
        if (ntfy) parts.Add("phone notifications");
        if (projects) parts.Add("project list");
        if (lastOpen) parts.Add("last open");
        if (chats.Count > 0) parts.Add(Count(chats.Count, "chat"));
        if (record) parts.Add("conflict record");
        if (mine.Count > 0) parts.Add(mine.Count == 1 ? "1 conflict copy" : $"{mine.Count} conflict copies");
        if (files.Count > 0) parts.Add(Count(files.Count, "file"));
        return "Darg settings: " + (parts.Count == 0 ? "nothing changed" : string.Join(", ", parts));
    }

    static IEnumerable<string> SettingsChanged(string folder, char status, IFileStore store)
    {
        if (status == 'D') return ["settings file"];
        var shown = status == 'A' ? (Code: 0, Output: "{}") : CardTravel.Git(folder, "show", "HEAD:settings.json");
        var before = shown.Code == 0 ? Read(shown.Output) : null;
        JsonObject? after;
        try { after = Read(store.ReadAllText(Path.Combine(folder, "settings.json"))); }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException) { after = null; }
        if (before is null || after is null) return ["settings file"];
        var changed = before.Select(p => p.Key).Union(after.Select(p => p.Key))
            .Where(k => !JsonNode.DeepEquals(before[k], after[k]))
            .Select(k => SettingNames.GetValueOrDefault(k, "other settings")).Distinct().ToList();
        return changed.Count == 0 ? ["settings file"] : changed;
    }

    static JsonObject? Read(string? text)
    {
        if (text is null) return null;
        try { return JsonNode.Parse(text, documentOptions: new JsonDocumentOptions { AllowTrailingCommas = true, CommentHandling = JsonCommentHandling.Skip }) as JsonObject; }
        catch (JsonException) { return null; }
    }

    static readonly Dictionary<string, string> SettingNames = new()
    {
        ["theme"] = "theme",
        ["optimiseTokens"] = "Optimise tokens",
        ["idleCloseMinutes"] = "idle close",
        ["installedRebuildMinutes"] = "installed rebuild",
    };

    internal static readonly string[] Words =
    [
        "settings", "theme", "optimise", "tokens", "idle", "close", "installed", "rebuild", "model", "profiles", "flow", "flows",
        "starters", "phone", "notifications", "project", "list", "last", "open", "chat", "chats", "conflict", "record", "copy",
        "copies", "file", "files", "nothing", "changed", "connected",
    ];

    static string Count(int n, string what) => $"{n} {what}{(n == 1 ? "" : "s")}";
}
