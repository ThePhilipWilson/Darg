using System.Text.Json;
using System.Text.Json.Nodes;
using System.Text.Json.Serialization;

namespace Darg.Core.Projects;

public sealed class InstanceConfig
{
    public string Name { get; set; } = "home";
    public List<ProjectConfig> Projects { get; set; } = [];
    public List<ToolConfig>? Tools { get; set; }
    public string? Shell { get; set; }
    public bool? Remote { get; set; }
    public int? RemotePort { get; set; }
    public bool? RemoteLoopback { get; set; }
    public double? WorktreeWarnGb { get; set; }
    public List<ToolConfig> ToolsOrDefaults(IEnvironment env, IFileStore files) => Tools is { Count: > 0 } t ? t : ToolConfig.Defaults(env, files);

    static readonly JsonSerializerOptions Json = new()
    {
        PropertyNamingPolicy = JsonNamingPolicy.CamelCase, WriteIndented = true,
        PropertyNameCaseInsensitive = true,
        ReadCommentHandling = JsonCommentHandling.Skip, AllowTrailingCommas = true,
        DefaultIgnoreCondition = JsonIgnoreCondition.WhenWritingNull,
    };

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
            lock (FolderGate) Found[key] = folder;
            return folder;
        }
        var old = Path.Combine(appData, "Workbench", name);
        return Directory.Exists(old) ? old : folder;
    }

    static string? Env(IEnvironment env, string name)
    {
        var v = env.Variable(name);
        if (string.IsNullOrWhiteSpace(v)) v = env.Variable("WORKBENCH_" + name["DARG_".Length..]);
        return string.IsNullOrWhiteSpace(v) ? null : v;
    }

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
            if (IsLink(dir) || Directory.Exists(to) || File.Exists(to)) continue;
            if (Move(dir, to)) Link(dir, to);
        }
    }

    static bool IsLink(string dir)
    {
        try { return new DirectoryInfo(dir).LinkTarget is not null; } catch (Exception) { return true; }
    }

    static bool Move(string from, string to)
    {
        try { Directory.Move(from, to); return true; } catch (Exception) { return false; }
    }

    static void Link(string link, string target)
    {
        try { Directory.CreateSymbolicLink(link, target); }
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

public sealed class ProjectConfig
{
    public string Id { get; set; } = "";
    public string Name { get; set; } = "";
    public string Color { get; set; } = "#e0a84a";
    public string? Boards { get; set; }
    public string? Notes { get; set; }
    public List<string> Repos { get; set; } = [];
    public string? Docs { get; set; }
    public string? GitHub { get; set; }
    public List<SavedCommand> Commands { get; set; } = [];
    public PreviewConfig? Preview { get; set; }
    public Dictionary<string, string>? Commits { get; set; }
    public bool? FavourSonnet { get; set; }
    public McpChoice? Mcp { get; set; }
    public int? MaxAgents { get; set; }
    public string? DefaultFlow { get; set; }
    public bool? AutoContinue { get; set; }
    public bool? FullPictures { get; set; }
    public bool? Sync { get; set; }

    [System.Text.Json.Serialization.JsonIgnore] public bool Syncs => Sync != false;

    public string? NotesFolder() => Notes ?? (Boards is null ? null : Path.Combine(Path.GetDirectoryName(Path.GetFullPath(Boards))!, "notes"));
    public List<string> Features { get; set; } = [];

    public bool Uses(string feature) => Features.Count == 0 || Features.Contains(feature, StringComparer.OrdinalIgnoreCase);

    public List<string>? Plugins { get; set; }

    public string WorkingFolder(string home) =>
        Repos.FirstOrDefault(Directory.Exists) ?? (Boards is not null && Directory.Exists(Boards) ? Boards
            : home);

    public List<string> ExistingRepos() => Repos.Where(Directory.Exists).ToList();

    public static string RepoName(string repo) => Path.GetFileName(repo.TrimEnd('\\', '/'));

    public string? RepoNamed(string name)
    {
        name = name.Trim().Trim('`', '"', '\'').TrimEnd('\\', '/');
        if (name.Length == 0) return null;
        return ExistingRepos().FirstOrDefault(r => string.Equals(RepoName(r), name, StringComparison.OrdinalIgnoreCase)
            || string.Equals(Path.GetFullPath(r).TrimEnd('\\', '/'), Path.IsPathRooted(name) ? Path.GetFullPath(name).TrimEnd('\\', '/') : null,
                StringComparison.OrdinalIgnoreCase));
    }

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

    public List<string> OtherRepos(string cwd) => OthersOf(ExistingRepos(), cwd);

    public static List<string> OthersOf(IEnumerable<string> repos, string cwd)
    {
        static string Norm(string p) => Path.GetFullPath(p).TrimEnd('\\', '/');
        var here = Norm(cwd);
        return repos.Where(r => !string.Equals(Norm(r), here, StringComparison.OrdinalIgnoreCase)
            && !here.StartsWith(Norm(r) + Path.DirectorySeparatorChar, StringComparison.OrdinalIgnoreCase)).ToList();
    }
}

public sealed class SavedCommand
{
    public string Name { get; set; } = "";
    public string Command { get; set; } = "";
    public string? Cwd { get; set; }
    public string? Os { get; set; }

    public bool IsFor(string os) => Os is null || Os.Equals(os, StringComparison.OrdinalIgnoreCase);

    public static List<SavedCommand> Here(IEnumerable<SavedCommand> commands, string? os = null) =>
        commands.Where(c => c.IsFor(os ?? Machines.Os)).ToList();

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
    public static readonly string[] All = [Board, Notes, Docs, Agents, Code, GitHub, Preview, Terminal];
}
