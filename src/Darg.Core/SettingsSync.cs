using System.Text.Json;
using System.Text.Json.Nodes;

namespace Darg.Core.Sync;

/// <summary>Keeping the settings repo synced (PER-0009, plan <c>docs/design/per-user-settings-sync.md</c>): once
/// <see cref="SettingsRepo.Connect"/> has made <c>synced/</c> a clone, each round is the Auto-sync engine's
/// (<see cref="SyncRound.Run"/>) on that folder, its branch and <c>origin</c>, signed in as the connection's account, with a
/// commit message made from what changed (<see cref="Message"/>: "Darg settings: theme, 2 flows"), which the engine's
/// check (<see cref="SyncRound.Refuses"/>) passes or refuses like any other. The app runs it as one more Auto-sync target
/// (<see cref="Key"/>). Blocking: off the UI thread.</summary>
public static class SettingsSync
{
    /// <summary>The settings repo's key among Auto-sync's targets (a project's id never starts with <c>~</c>).</summary>
    public const string Key = "~settings";

    /// <summary>How long after the last change in <c>synced/</c> the round runs: "a few seconds", not a project's 30.</summary>
    public static readonly TimeSpan Quiet = TimeSpan.FromSeconds(5);

    /// <summary>How long opening waits for the first pull, before the last project and section are picked from what it
    /// brought; past it Darg opens with what it has and the round carries on.</summary>
    public static readonly TimeSpan StartWait = TimeSpan.FromSeconds(3);

    /// <summary>The round asked for an instance whose settings repo is connected; null when it isn't (no connection kept,
    /// or <c>synced/</c> isn't a clone).</summary>
    public static SyncRequest? Request(string instanceFolder, IHubCli hub, MachineMark machine)
    {
        var folder = SyncedFolder.Path(instanceFolder);
        if (SettingsRepo.Read(instanceFolder) is not { } c || !DiskProjectData.IsSynced(folder)) return null;
        var head = CardTravel.Git(folder, "symbolic-ref", "--short", "HEAD");
        var branch = head.Code == 0 && head.Output.Trim() is { Length: > 0 } b ? b : "main";
        // the engine commits with git's own identity; a machine with none set still commits, as Connect does
        if (CardTravel.Git(folder, "config", "user.email").Output.Trim().Length == 0)
        {
            CardTravel.Git(folder, "config", "user.name", "Darg");
            CardTravel.Git(folder, "config", "user.email", "darg@localhost");
        }
        return new SyncRequest(folder, machine, hub, branch, "origin", c.Account) { Describe = changes => Message(folder, changes) };
    }

    /// <summary>One round for the instance's settings repo; off, saying so, when it isn't connected.</summary>
    public static SyncResult Round(string instanceFolder, IHubCli hub, MachineMark machine) =>
        Request(instanceFolder, hub, machine) is { } r ? SyncRound.Run(r) : new SyncResult(SyncState.Off("the settings repo isn't connected"), null, [], [], false);

    /// <summary>A commit message for these changes in <c>synced/</c> (git's status letter and the path relative to it): what
    /// changed, named by what it is to the person and counted, never a file's or a flow's own name, so nothing from the
    /// never-commit list can get in: "Darg settings: theme, Optimise tokens, model profiles, 2 flows". Which settings in
    /// <c>settings.json</c> changed is read against the last commit's copy.</summary>
    public static string Message(string folder, IEnumerable<(char Status, string Path)> changes)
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
                    foreach (var s in SettingsChanged(folder, status)) if (!settings.Contains(s)) settings.Add(s);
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

    /// <summary>The settings in <c>settings.json</c> whose value differs from the last commit's, as the person knows them;
    /// "other settings" for a key Darg doesn't name here, "settings file" for one deleted, rewritten the same or unreadable.</summary>
    static IEnumerable<string> SettingsChanged(string folder, char status)
    {
        if (status == 'D') return ["settings file"];
        var shown = status == 'A' ? (Code: 0, Output: "{}") : CardTravel.Git(folder, "show", "HEAD:settings.json");
        var before = shown.Code == 0 ? Read(shown.Output) : null;
        JsonObject? after;
        try { after = Read(File.ReadAllText(Path.Combine(folder, "settings.json"))); }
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

    /// <summary><c>settings.json</c>'s keys (<see cref="AppSettings"/>) as a commit message names them.</summary>
    static readonly Dictionary<string, string> SettingNames = new()
    {
        ["theme"] = "theme",
        ["optimiseTokens"] = "Optimise tokens",
        ["idleCloseMinutes"] = "idle close",
        ["installedRebuildMinutes"] = "installed rebuild",
    };

    /// <summary>Every word <see cref="Message"/> and <see cref="SettingsRepo.Connect"/>'s commit can use, for the engine's
    /// check (<see cref="SyncRound.Words"/>).</summary>
    internal static readonly string[] Words =
    [
        "settings", "theme", "optimise", "tokens", "idle", "close", "installed", "rebuild", "model", "profiles", "flow", "flows",
        "starters", "phone", "notifications", "project", "list", "last", "open", "chat", "chats", "conflict", "record", "copy",
        "copies", "file", "files", "nothing", "changed", "connected",
    ];

    static string Count(int n, string what) => $"{n} {what}{(n == 1 ? "" : "s")}";
}
