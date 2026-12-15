using System.Text.Json;
using System.Text.Json.Nodes;
using System.Text.Json.Serialization;

namespace Darg.Core.Projects;

/// <summary>One install's settings: which projects it includes. Each instance has its own folder and
/// sees nothing of any other (the work PC's instance knows nothing of home's).</summary>
public sealed class InstanceConfig
{
    public string Name { get; set; } = "home";
    public List<ProjectConfig> Projects { get; set; } = [];
    /// <summary>This machine's local tools (Forge, ComfyUI, Ollama, Pinokio…); the usual four when not set.</summary>
    public List<ToolConfig>? Tools { get; set; }
    /// <summary>The shell a new console opens (a name from <see cref="Shells"/>, e.g. "Git Bash"); the
    /// platform's usual one when not set or not installed here. The last one picked from the console menu.</summary>
    public string? Shell { get; set; }
    /// <summary>Phone access (AND-0002, <see cref="RemoteServer"/>): false leaves it out of this instance altogether (a
    /// work machine), so nothing listens and no phone can pair. Not set means allowed: it still listens only once a phone is paired.</summary>
    public bool? Remote { get; set; }
    /// <summary>The port phone access listens on instead of <see cref="RemoteAccess.PreferredPort"/> (0: any free one; WOR-0497,
    /// in place of the tests' static port hook). Not set: DARG_REMOTE_PORT, else the preferred port.</summary>
    public int? RemotePort { get; set; }
    /// <summary>True keeps phone access on 127.0.0.1 (the tests: no firewall prompt); not set: every network address.</summary>
    public bool? RemoteLoopback { get; set; }
    /// <summary>The size in GB past which a project's agent worktrees (<see cref="AgentWorktrees"/>, WOR-0275) are warned
    /// about, in Setup and the footer: this machine's disk, so it lives here. Not set: <see cref="AgentWorktrees.DefaultWarnGb"/>;
    /// 0: never.</summary>
    public double? WorktreeWarnGb { get; set; }
    public List<ToolConfig> ToolsOrDefaults() => Tools is { Count: > 0 } t ? t : ToolConfig.Defaults();

    static readonly JsonSerializerOptions Json = new()
    {
        PropertyNamingPolicy = JsonNamingPolicy.CamelCase, WriteIndented = true,
        PropertyNameCaseInsensitive = true, // a hand-edited "github" or "GitHub" reads the same
        ReadCommentHandling = JsonCommentHandling.Skip, AllowTrailingCommas = true,
        DefaultIgnoreCondition = JsonIgnoreCondition.WhenWritingNull,
    };

    /// <summary>The instance's folder: DARG_HOME, else the user's app data folder / Darg / the
    /// instance name (DARG_INSTANCE, default "home").</summary>
    public static string Folder(IEnvironment env)
    {
        var home = Env(env, "DARG_HOME");
        if (home is not null) return home;
        var name = Env(env, "DARG_INSTANCE") ?? "home";
        return FolderIn(env.AppDataFolder, name);
    }

    static readonly object FolderGate = new();
    static readonly HashSet<string> Migrated = new(StringComparer.OrdinalIgnoreCase);
    static readonly Dictionary<string, string> Found = new(StringComparer.OrdinalIgnoreCase);

    /// <summary><see cref="Folder"/> under <paramref name="appData"/>. The Workbench move is tried once per process for each
    /// app data folder, and the answer is kept once Darg's own folder is there (WOR-0339: Folder is asked for on every path,
    /// and its <see cref="MigrateFromWorkbench"/> listing plus two folder checks held the UI thread 416 s on a busy drive).
    /// A move an old copy held open is tried again at the next start; until then the old folder is used, looked for each time.</summary>
    internal static string FolderIn(string appData, string name)
    {
        var key = Path.Combine(appData, name);
        lock (FolderGate)
            if (Found.TryGetValue(key, out var known)) return known;
        bool first;
        lock (FolderGate) first = Migrated.Add(appData);
        if (first) MigrateFromWorkbench(appData);
        var folder = Path.Combine(appData, "Darg", name);
        if (Directory.Exists(folder))
        {
            lock (FolderGate) Found[key] = folder; // Darg's folder never goes back to the old name
            return folder;
        }
        // the move can fail while an old copy still has the folder open: carry on from where the data is
        var old = Path.Combine(appData, "Workbench", name);
        return Directory.Exists(old) ? old : folder;
    }

    /// <summary>A setting by its Darg name, else its old Workbench name (the app was renamed, WOR-0055).</summary>
    static string? Env(IEnvironment env, string name)
    {
        var v = env.Variable(name);
        if (string.IsNullOrWhiteSpace(v)) v = env.Variable("WORKBENCH_" + name["DARG_".Length..]);
        return string.IsNullOrWhiteSpace(v) ? null : v;
    }

    /// <summary>The app was called Workbench: its data folder moves to Darg the first time, and a link at
    /// the old name points at the new one so paths saved in agents (artifact folders) still resolve. If the
    /// move fails (an old copy has files open) nothing changes and the old folder is used until it can.
    /// When Darg's folder is there already (the dictation model is downloaded into Darg/models, and was,
    /// before any instance had moved: WOR-0196), each instance folder moves in on its own, linked the same way.</summary>
    public static void MigrateFromWorkbench(string appData)
    {
        var old = Path.Combine(appData, "Workbench");
        var now = Path.Combine(appData, "Darg");
        if (!Directory.Exists(old) || IsLink(old)) return;
        if (!Directory.Exists(now))
        {
            if (Move(old, now)) Link(old, now);
            return;
        }
        string[] inside;
        try { inside = Directory.GetDirectories(old); } catch (Exception) { return; }
        foreach (var dir in inside)
        {
            var to = Path.Combine(now, Path.GetFileName(dir));
            if (IsLink(dir) || Directory.Exists(to) || File.Exists(to)) continue; // moved already, or Darg has its own
            if (Move(dir, to)) Link(dir, to);
        }
    }

    static bool IsLink(string dir)
    {
        try { return new DirectoryInfo(dir).LinkTarget is not null; } catch (Exception) { return true; } // unreadable: leave it be
    }

    static bool Move(string from, string to)
    {
        try { Directory.Move(from, to); return true; } catch (Exception) { return false; }
    }

    static void Link(string link, string target)
    {
        try { Directory.CreateSymbolicLink(link, target); } // a junction would need cmd; a symlink needs developer mode
        catch (Exception) { TryJunction(link, target); }
    }

    static void TryJunction(string link, string target)
    {
        if (!OperatingSystem.IsWindows()) return;
        try
        {
            using var p = System.Diagnostics.Process.Start(new System.Diagnostics.ProcessStartInfo("cmd.exe", $"/c mklink /J \"{link}\" \"{target}\"")
                { CreateNoWindow = true, UseShellExecute = false, RedirectStandardOutput = true });
            p?.WaitForExit(5000);
        }
        catch (Exception swallowed) when (swallowed is System.InvalidOperationException or System.ComponentModel.Win32Exception or System.NotSupportedException or System.IO.IOException) { }
    }

    public static string FilePath(string folder) => Path.Combine(folder, "instance.json");

    /// <summary>The instance's settings, or an empty instance (written out, so there is a file to edit)
    /// when there are none yet. Each project's own settings come from <c>.darg/project.json</c> in its first repo here
    /// (PRO-0002, <see cref="ProjectData.ReadSettings"/>), winning over any left in instance.json; a project with no file
    /// (or one that won't read) is as instance.json has it. With the first repo not on this machine, the copy of its project.json
    /// kept in the instance folder when it was last read stands in for it (PRO-0009, <see cref="ProjectData.KeptCopy"/>).</summary>
    public static InstanceConfig Load(string folder)
    {
        var path = FilePath(folder);
        if (!File.Exists(path))
        {
            var fresh = new InstanceConfig();
            fresh.Save(folder);
            return fresh;
        }
        var config = JsonSerializer.Deserialize<InstanceConfig>(File.ReadAllText(path), Json) ?? new InstanceConfig();
        var instance = Path.GetDirectoryName(Path.GetFullPath(path))!;
        foreach (var p in config.Projects) ProjectData.ReadSettings(p, instance);
        return config;
    }

    /// <summary>The one write path: a project whose first repo is here has its own settings written to its project.json
    /// (<see cref="ProjectData.WriteSettings"/>) and only what is about this machine kept in instance.json; one with no repo
    /// here, or whose project.json couldn't be written, stays whole in instance.json. The first time a project is split
    /// out, the instance.json before it is kept as instance.json.bak (if there isn't one).</summary>
    public void Save(string folder)
    {
        var path = FilePath(folder);
        Directory.CreateDirectory(Path.GetDirectoryName(path)!);
        var instance = Path.GetDirectoryName(Path.GetFullPath(path))!;
        var node = JsonSerializer.SerializeToNode(this, Json)!.AsObject();
        var split = new List<string>();
        if (node["projects"] is JsonArray entries)
            for (var i = 0; i < Projects.Count && i < entries.Count; i++)
                if (entries[i] is JsonObject entry && ProjectData.WriteSettings(Projects[i], instance))
                {
                    foreach (var key in ProjectData.SharedKeys) entry.Remove(key);
                    split.Add(Projects[i].Id);
                }
        if (split.Count > 0) KeepBackup(path, split);
        File.WriteAllText(path, node.ToJsonString(Json));
    }

    /// <summary>Copies instance.json to instance.json.bak before a project's settings first leave it: when the file on disk
    /// still holds a shared setting for one of <paramref name="split"/> and there is no backup yet.</summary>
    static void KeepBackup(string path, List<string> split)
    {
        var backup = path + ".bak";
        try
        {
            if (File.Exists(backup) || !File.Exists(path)) return;
            var disk = JsonNode.Parse(File.ReadAllText(path), null,
                new JsonDocumentOptions { CommentHandling = JsonCommentHandling.Skip, AllowTrailingCommas = true });
            if (disk?["projects"] is not JsonArray old) return;
            var unsplit = old.OfType<JsonObject>().Any(e =>
                e.FirstOrDefault(k => string.Equals(k.Key, "id", StringComparison.OrdinalIgnoreCase)).Value is JsonValue v
                && v.TryGetValue<string>(out var id) && split.Contains(id, StringComparer.OrdinalIgnoreCase)
                && e.Any(k => ProjectData.SharedKeys.Contains(k.Key, StringComparer.OrdinalIgnoreCase)));
            if (unsplit) File.Copy(path, backup);
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException or JsonException) { }
    }
}

/// <summary>A project: where its boards and repos are, and which features it uses.</summary>
public sealed class ProjectConfig
{
    public string Id { get; set; } = "";
    public string Name { get; set; } = "";
    /// <summary>Tab colour, as #rrggbb.</summary>
    public string Color { get; set; } = "#e0a84a";
    /// <summary>The folder holding the project's boards, one subfolder per board.</summary>
    public string? Boards { get; set; }
    /// <summary>The notes wall's folder; by default "notes" beside the boards folder.</summary>
    public string? Notes { get; set; }
    public List<string> Repos { get; set; } = [];
    /// <summary>The project's docs folder (in the Obsidian vault, usually).</summary>
    public string? Docs { get; set; }
    /// <summary>The gh account this project's GitHub calls sign in as (null: gh's active account).</summary>
    public string? GitHub { get; set; }
    /// <summary>Commands the project runs often (dev servers, tests, a stack's "up"): one click opens a console running one.</summary>
    public List<SavedCommand> Commands { get; set; } = [];
    /// <summary>The dev server the Preview section shows; when not set, one is looked for in the repos.</summary>
    public PreviewConfig? Preview { get; set; }
    /// <summary>Commit and push rules per folder (a repo, or the vault the boards are in): folder to
    /// "push", "commit", "ask" or "never" (<see cref="Core.Projects.Commits"/>). A folder with no rule is never committed
    /// by Fettle; a card agent there follows the repo's own CLAUDE.md.</summary>
    public Dictionary<string, string>? Commits { get; set; }
    /// <summary>Favour Sonnet (WOR-0289, <see cref="ModelProfiles.ByBias"/>): the automatic model pick holds the project's agents
    /// to the Sonnet profile unless a card clearly needs the dearer one. Null or false: the pick is as before. Shared in project.json.</summary>
    public bool? FavourSonnet { get; set; }
    /// <summary>The MCP servers its agents start (WOR-0208, <see cref="McpServers"/>): those ticked on its Context page, with
    /// their definitions kept, and those on by default it unticked. Not set: only the ones on by default.</summary>
    public McpChoice? Mcp { get; set; }
    /// <summary>The most agents of this project at work at once (WOR-0245, <see cref="AgentCap"/>): one more waits, pending,
    /// and starts by itself once one stops. Null or 0: no cap.</summary>
    public int? MaxAgents { get; set; }
    /// <summary>The flow a card runs when it is started without one (WOR-0268: Work on, Work All, the API's work-on): a flow's
    /// name, <see cref="FlowStore.NoFlow"/> for the plain card agent, null for <see cref="FlowStore.FullSweepName"/>.
    /// A flow or profile named when starting still wins.</summary>
    public string? DefaultFlow { get; set; }
    /// <summary>Auto-continue (WOR-0271): an agent of this project whose turn stops on the usage limit carries on by itself
    /// once the limit resets (<see cref="UsageLimit.CarriesOnByItself"/>), as though Continue after reset had been pressed.
    /// Null or false: it waits for the person.</summary>
    public bool? AutoContinue { get; set; }
    /// <summary>A picture an agent's transcript shows that another machine won't have is kept with the agent whole, not as
    /// a thumbnail (AGE-0004, <see cref="AgentPictures"/>): for a project that commits its .darg through git LFS. Null or
    /// false: a thumbnail.</summary>
    public bool? FullPictures { get; set; }
    /// <summary>Whether Darg syncs the project's <c>.darg</c> branch by itself (AUT-0004, the Auto-sync plan's Question: on for
    /// every project with a <c>darg</c> branch, a switch per project in Setup). Null or true: on; false: never synced.</summary>
    public bool? Sync { get; set; }

    /// <summary>Auto-sync is on for it (<see cref="Sync"/> not switched off).</summary>
    [System.Text.Json.Serialization.JsonIgnore] public bool Syncs => Sync != false;

    public string? NotesFolder() => Notes ?? (Boards is null ? null : Path.Combine(Path.GetDirectoryName(Path.GetFullPath(Boards))!, "notes"));
    /// <summary>Features this project uses; an empty list means all of them.</summary>
    public List<string> Features { get; set; } = [];

    public bool Uses(string feature) => Features.Count == 0 || Features.Contains(feature, StringComparer.OrdinalIgnoreCase);

    /// <summary>Plugin folders (HOM-0001, <see cref="PluginStore"/>): each a section on the rail, its page and command owned by
    /// whichever repo holds the folder. Null when it has none, so other projects' entries stay as they were.</summary>
    public List<string>? Plugins { get; set; }

    /// <summary>Where agents and terminals start: the first repo, else the boards folder, else home.</summary>
    public string WorkingFolder(string home) =>
        Repos.FirstOrDefault(Directory.Exists) ?? (Boards is not null && Directory.Exists(Boards) ? Boards
            : home);

    /// <summary>The repos that are on this machine, in the order set.</summary>
    public List<string> ExistingRepos() => Repos.Where(Directory.Exists).ToList();

    /// <summary>A repo's short name: its folder's name ("Site", "Workspace").</summary>
    public static string RepoName(string repo) => Path.GetFileName(repo.TrimEnd('\\', '/'));

    /// <summary>The repo with this folder name, or this full path; null when there isn't one here.</summary>
    public string? RepoNamed(string name)
    {
        name = name.Trim().Trim('`', '"', '\'').TrimEnd('\\', '/');
        if (name.Length == 0) return null;
        return ExistingRepos().FirstOrDefault(r => string.Equals(RepoName(r), name, StringComparison.OrdinalIgnoreCase)
            || string.Equals(Path.GetFullPath(r).TrimEnd('\\', '/'), Path.IsPathRooted(name) ? Path.GetFullPath(name).TrimEnd('\\', '/') : null,
                StringComparison.OrdinalIgnoreCase));
    }

    /// <summary>The repo a card names, for its agent to start in: a label "repo:Workspace" (or "repo/Workspace",
    /// "repo = Workspace"), or a "Repo: Workspace" line in its description ("- **Repo:** Workspace" too).
    /// Null when it names none, or one this project doesn't have.</summary>
    public string? RepoFor(IEnumerable<string> labels, string description)
    {
        foreach (var l in labels)
            if (System.Text.RegularExpressions.Regex.Match(l.Trim(), @"^repo\s*[:/=]\s*(.+)$", System.Text.RegularExpressions.RegexOptions.IgnoreCase) is { Success: true } m
                && RepoNamed(m.Groups[1].Value) is { } r) return r;
        foreach (System.Text.RegularExpressions.Match m in System.Text.RegularExpressions.Regex.Matches(description,
                     @"^[\s>*-]*\**repo\**\s*:\s*\**\s*(.+?)\s*$", System.Text.RegularExpressions.RegexOptions.IgnoreCase | System.Text.RegularExpressions.RegexOptions.Multiline))
            if (RepoNamed(m.Groups[1].Value.Trim('*', ' ')) is { } r) return r;
        return null;
    }

    /// <summary>The project's repos other than the one an agent starts in: each given to it with --add-dir, so
    /// an agent in Site can read and edit Workspace too.</summary>
    public List<string> OtherRepos(string cwd) => OthersOf(ExistingRepos(), cwd);

    /// <summary>Of <paramref name="repos"/>, those that aren't <paramref name="cwd"/> and don't hold it; asks no disk.</summary>
    public static List<string> OthersOf(IEnumerable<string> repos, string cwd)
    {
        static string Norm(string p) => Path.GetFullPath(p).TrimEnd('\\', '/');
        var here = Norm(cwd);
        return repos.Where(r => !string.Equals(Norm(r), here, StringComparison.OrdinalIgnoreCase)
            && !here.StartsWith(Norm(r) + Path.DirectorySeparatorChar, StringComparison.OrdinalIgnoreCase)).ToList();
    }
}

/// <summary>A command a project runs often. Cwd is relative to the project's first repo unless rooted.</summary>
public sealed class SavedCommand
{
    public string Name { get; set; } = "";
    public string Command { get; set; } = "";
    public string? Cwd { get; set; }
    /// <summary>The OS it is for (<see cref="Machines.Os"/>'s "windows", "mac", "linux"), kept in project.json (PRO-0011);
    /// none runs everywhere. Commands are written for the platform's first shell, so one for another OS is hidden here.</summary>
    public string? Os { get; set; }

    /// <summary>Whether it is for this machine's OS (or every OS).</summary>
    public bool IsFor(string os) => Os is null || Os.Equals(os, StringComparison.OrdinalIgnoreCase);

    /// <summary>The commands the Terminal shows and runs here: this OS's and those with none, in order. Everything else
    /// that reads or saves a project's commands keeps the whole list, so the other machine's are never lost.</summary>
    public static List<SavedCommand> Here(IEnumerable<SavedCommand> commands, string? os = null) =>
        commands.Where(c => c.IsFor(os ?? Machines.Os)).ToList();

    /// <summary>"Name: command" per line (Setup's text box), "[mac] Name: command" for one OS, and back.</summary>
    public static List<SavedCommand> Parse(string text) =>
        text.Split('\n', StringSplitOptions.TrimEntries | StringSplitOptions.RemoveEmptyEntries)
            .Select(ParseLine).Where(c => c.Command.Length > 0).ToList();

    static SavedCommand ParseLine(string line)
    {
        var os = TakeOs(ref line);
        var i = line.IndexOf(": ", StringComparison.Ordinal);
        return i > 0 ? new SavedCommand { Name = line[..i].Trim(), Command = line[(i + 2)..].Trim(), Os = os }
                     : new SavedCommand { Name = line, Command = line, Os = os };
    }

    /// <summary>A leading <c>[mac]</c>, <c>[windows]</c> or <c>[linux]</c> (any case; <c>win</c>, <c>macos</c>, <c>osx</c> too),
    /// taken off the line. Anything else in brackets is left alone, as a PowerShell <c>[Console]::Beep()</c> is the command.</summary>
    static string? TakeOs(ref string line)
    {
        var m = OsPrefix.Match(line);
        if (!m.Success) return null;
        line = line[m.Length..].Trim();
        return m.Groups[1].Value.ToLowerInvariant() switch { "win" or "windows" => "windows", "linux" => "linux", _ => "mac" };
    }
    static readonly System.Text.RegularExpressions.Regex OsPrefix =
        new(@"^\[\s*(windows|win|macos|mac|osx|linux)\s*\](?=\s|$)", System.Text.RegularExpressions.RegexOptions.IgnoreCase);

    public static string Render(IEnumerable<SavedCommand> commands) =>
        string.Join(Environment.NewLine, commands.Select(c =>
            (c.Os is { Length: > 0 } os ? $"[{os}] " : "") + (c.Name == c.Command ? c.Command : $"{c.Name}: {c.Command}")));
}

public static class Features
{
    public const string Board = "board", Notes = "notes", Docs = "docs", Agents = "agents", Code = "code", GitHub = "github", Preview = "preview", Terminal = "terminal";
    /// <summary>Every feature, in the order the rail shows them (the Setup view's tick boxes).</summary>
    public static readonly string[] All = [Board, Notes, Docs, Agents, Code, GitHub, Preview, Terminal];
}
