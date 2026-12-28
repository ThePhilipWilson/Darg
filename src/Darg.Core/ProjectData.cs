using System.Text;
using Darg.Core.Projects.Adapters;

namespace Darg.Core.Projects;

public static class ProjectData
{
    public const string FolderName = ".darg";

    static readonly object Gate = new();
    static (string File, DateTime Stamp, InstanceConfig Config)? _cached;
    static readonly HashSet<string> Ensured = new(StringComparer.OrdinalIgnoreCase);

    public static string Root(string projectId, string instanceFolder, IFileStore? files = null)
    {
        var instance = instanceFolder;
        files ??= ProjectDataSeams.Files;
        FileReads.Note("project root", instance);
        if (RepoOf(projectId, instance, files) is { } repo) return Ensure(repo, files);
        return LegacyRoot(projectId, instance);
    }

    public static bool IsSynced(IFileStore files, string dargFolder) =>
        files.Exists(Path.Combine(dargFolder, ".git")) || files.DirectoryExists(Path.Combine(dargFolder, ".git"));

    public static string LegacyRoot(string projectId, string instanceFolder) =>
        Path.Combine(instanceFolder, "projects", Safe(projectId));

    public static string Safe(string id) => FileNames.Safe(id);

    public static string? RepoOf(string projectId, string instanceFolder, IFileStore? files = null)
    {
        files ??= ProjectDataSeams.Files;
        var config = Config(instanceFolder, files);
        var p = config?.Projects.FirstOrDefault(x => string.Equals(x.Id, projectId, StringComparison.OrdinalIgnoreCase));
        return p?.Repos.FirstOrDefault(files.DirectoryExists) is { } r ? Path.GetFullPath(r).TrimEnd('\\', '/') : null;
    }

    public static IReadOnlyList<ProjectConfig> Projects(string instanceFolder, IFileStore? files = null) => Config(instanceFolder, files ?? ProjectDataSeams.Files)?.Projects ?? [];

    static InstanceConfig? Config(string instanceFolder, IFileStore files)
    {
        var file = InstanceConfig.FilePath(instanceFolder);
        try
        {
            if (!files.Exists(file)) return null;
            var stamp = files.LastWriteTime(file).ToUniversalTime();
            lock (Gate)
            {
                if (_cached is { } c && c.File == file && c.Stamp == stamp) return c.Config;
                var config = InstanceConfig.Load(instanceFolder, files);
                _cached = (file, stamp, config);
                return config;
            }
        }
        catch (Exception e) when (e is IOException or System.Text.Json.JsonException or UnauthorizedAccessException) { return null; }
    }

    public static readonly string[] SharedKeys = ["name", "color", "commands", "commits", "preview", "gitHub", "features", "favourSonnet"];

    internal static string? FirstRepo(ProjectConfig p, IFileStore? files = null) =>
        p.Repos.FirstOrDefault(r => !string.IsNullOrWhiteSpace(r)) is { } r && (files ?? ProjectDataSeams.Files).DirectoryExists(r) ? Path.GetFullPath(r).TrimEnd('\\', '/') : null;

    public static string? SettingsFile(ProjectConfig p, IFileStore? files = null) =>
        FirstRepo(p, files) is { } repo ? ProjectFile.PathIn(Path.Combine(repo, FolderName)) : null;

    public static bool ReadSettings(ProjectConfig p, string instanceFolder, IFileStore? files = null)
    {
        files ??= ProjectDataSeams.Files;
        var kept = instanceFolder is null || p.Id.Length == 0 ? null : KeptCopy(instanceFolder, p.Id);
        if (SettingsFile(p, files) is { } path)
        {
            var read = ProjectFile.Read(path, files);
            if (read.File is { } f && SameId(f, p))
            {
                Fill(p, f);
                if (kept is not null) Keep(path, kept, files);
                return true;
            }
            return false;
        }
        if (kept is null || ProjectFile.Read(kept, files).File is not { } copy || !SameId(copy, p)) return false;
        Fill(p, copy);
        return true;
    }

    public static string KeptCopy(string instanceFolder, string projectId) =>
        Path.Combine(instanceFolder, "project-copies", Safe(projectId) + ".json");

    public static bool TakeFrom(ProjectConfig p, ProjectFile f)
    {
        if (!SameId(f, p)) return false;
        Fill(p, f);
        return true;
    }

    static void Fill(ProjectConfig p, ProjectFile f)
    {
        if (f.Name.Length > 0) p.Name = f.Name;
        p.Color = f.Color ?? new ProjectConfig().Color;
        p.GitHub = f.GitHub;
        p.Commands = f.Commands.Select(c => new SavedCommand { Name = c.Name, Command = c.Command, Cwd = c.Cwd, Os = c.Os }).ToList();
        p.Commits = f.Commits.Count > 0 ? new Dictionary<string, string>(f.Commits) : null;
        p.Preview = f.Preview is { } pv ? new PreviewConfig { Command = pv.Command, Cwd = pv.Cwd, Url = pv.Url } : null;
        p.Features = [.. f.Features];
        p.FavourSonnet = f.FavourSonnet ? true : null;
    }

    public static bool WriteSettings(ProjectConfig p, string instanceFolder, IFileStore? files = null)
    {
        files ??= ProjectDataSeams.Files;
        var kept = instanceFolder is null || p.Id.Length == 0 ? null : KeptCopy(instanceFolder, p.Id);
        if (FirstRepo(p, files) is not { } repo)
        {
            if (kept is not null && ProjectFile.Read(kept, files).File is { } copy && SameId(copy, p))
            {
                FillFile(copy, p, copy, null, files);
                copy.Write(kept, files);
            }
            return false;
        }
        var path = ProjectFile.PathIn(Ensure(repo, files));
        var read = ProjectFile.Read(path, files);
        if (read.Error is not null) return false;
        var had = read.File;
        if (had is not null && !SameId(had, p)) return false;
        var f = had ?? new ProjectFile();
        FillFile(f, p, had, repo, files);
        if (f.Write(path, files).Error is not null) return false;
        if (kept is not null) Keep(path, kept, files);
        return true;
    }

    static void FillFile(ProjectFile f, ProjectConfig p, ProjectFile? had, string? repo, IFileStore files)
    {
        f.Id = p.Id;
        f.Name = p.Name;
        f.Color = p.Color;
        f.GitHub = p.GitHub;
        f.Commands = p.Commands.Select(c => new ProjectCommand { Name = c.Name, Command = c.Command, Cwd = RelativeTo(repo, c.Cwd), Os = c.Os }).ToList();
        f.Commits = Commits.ForFile(p);
        f.Preview = p.Preview is { } pv ? new ProjectPreview { Command = pv.Command, Cwd = RelativeTo(repo, pv.Cwd), Url = pv.Url } : null;
        f.Features = [.. p.Features];
        f.FavourSonnet = p.FavourSonnet == true;
        var repos = p.Repos.Where(r => !string.IsNullOrWhiteSpace(r)).Select(r =>
        {
            var name = ProjectConfig.RepoName(r);
            var remote = files.DirectoryExists(r) ? RemoteOf(r, files) : null;
            remote ??= had?.Repos.FirstOrDefault(x => string.Equals(x.Folder, name, StringComparison.OrdinalIgnoreCase))?.Remote;
            return new ProjectRepo { Folder = name, Remote = remote };
        }).ToList();
        foreach (var other in had?.Repos ?? [])
            if (!repos.Any(x => string.Equals(x.Folder, other.Folder, StringComparison.OrdinalIgnoreCase))) repos.Add(other);
        f.Repos = repos;
    }

    static void Keep(string file, string kept, IFileStore files)
    {
        try
        {
            var bytes = files.ReadAllBytes(file);
            if (files.Exists(kept) && files.ReadAllBytes(kept).AsSpan().SequenceEqual(bytes)) return;
            files.CreateDirectory(Path.GetDirectoryName(kept)!);
            var temp = kept + "." + Environment.ProcessId + "." + Guid.NewGuid().ToString("N")[..8] + ".tmp";
            try
            {
                files.WriteAllBytes(temp, bytes);
                files.Move(temp, kept, overwrite: true);
            }
            finally { if (files.Exists(temp)) files.Delete(temp); }
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException) { }
    }

    static bool SameId(ProjectFile f, ProjectConfig p) =>
        f.Id.Length == 0 || string.Equals(f.Id, p.Id, StringComparison.OrdinalIgnoreCase);

    internal static string? RelativeTo(string? repo, string? cwd)
    {
        if (string.IsNullOrWhiteSpace(cwd)) return cwd;
        if (!Path.IsPathRooted(cwd)) return cwd.Replace('\\', '/');
        if (repo is null) return cwd;
        string full;
        try { full = Path.GetFullPath(cwd).TrimEnd('\\', '/'); } catch (Exception) { return cwd; }
        if (string.Equals(full, repo, StringComparison.OrdinalIgnoreCase)) return ".";
        return full.StartsWith(repo + Path.DirectorySeparatorChar, StringComparison.OrdinalIgnoreCase)
            ? Path.GetRelativePath(repo, full).Replace('\\', '/') : cwd;
    }

    public static string? RemoteOf(string repo, IFileStore? files = null)
    {
        files ??= ProjectDataSeams.Files;
        try
        {
            if (GitDir(repo, files) is not { } git || !files.Exists(Path.Combine(git, "config"))) return null;
            string? section = null, first = null;
            foreach (var raw in files.ReadAllLines(Path.Combine(git, "config")))
            {
                var line = raw.Trim();
                if (line.StartsWith('[')) { section = line; continue; }
                if (section is null || !section.StartsWith("[remote \"", StringComparison.OrdinalIgnoreCase)) continue;
                var eq = line.IndexOf('=');
                if (eq < 0 || !string.Equals(line[..eq].Trim(), "url", StringComparison.OrdinalIgnoreCase)) continue;
                var url = line[(eq + 1)..].Trim();
                if (string.Equals(section, "[remote \"origin\"]", StringComparison.OrdinalIgnoreCase)) return url;
                first ??= url;
            }
            return first;
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException) { return null; }
    }

    static string Ensure(string repo, IFileStore files)
    {
        var folder = Path.Combine(repo, FolderName);
        lock (Gate)
        {
            if (Ensured.Contains(folder)) return folder;
            var isNew = !files.DirectoryExists(folder);
            try
            {
                files.CreateDirectory(folder);
                if (isNew) Exclude(repo, files: files);
            }
            catch (Exception e) when (e is IOException or UnauthorizedAccessException) { }
            Ensured.Add(folder);
        }
        return folder;
    }

    public static bool Exclude(string repo, string folder = FolderName, IFileStore? files = null)
    {
        files ??= ProjectDataSeams.Files;
        var git = GitDir(repo, files);
        if (git is null) return false;
        var file = Path.Combine(git, "info", "exclude");
        var text = files.Exists(file) ? files.ReadAllText(file) : "";
        if (text.Split('\n').Any(l => l.Trim().Trim('/') == folder)) return false;
        files.CreateDirectory(Path.GetDirectoryName(file)!);
        files.AppendAllText(file, (text.Length > 0 && !text.EndsWith('\n') ? "\n" : "") + $"{folder}/\n");
        return true;
    }

    static string? GitDir(string repo, IFileStore files)
    {
        var dotGit = Path.Combine(repo, ".git");
        if (files.DirectoryExists(dotGit)) return dotGit;
        if (!files.Exists(dotGit)) return null;
        var line = files.ReadAllLines(dotGit).FirstOrDefault(l => l.StartsWith("gitdir:", StringComparison.OrdinalIgnoreCase));
        if (line is null) return null;
        var dir = line["gitdir:".Length..].Trim();
        dir = Path.GetFullPath(Path.IsPathRooted(dir) ? dir : Path.Combine(repo, dir));
        var common = Path.Combine(dir, "commondir");
        if (files.Exists(common))
            dir = Path.GetFullPath(Path.Combine(dir, files.ReadAllText(common).Trim()));
        return files.DirectoryExists(dir) ? dir : null;
    }

    public static string Migrate(string instanceFolder, string? home, IFileStore files, IAgentStoreProbe? probe = null)
    {
        var instance = instanceFolder;
        InstanceConfig config;
        try { config = InstanceConfig.Load(instance, files); } catch (Exception e) when (e is IOException or System.Text.Json.JsonException) { return ""; }
        var moved = new List<string>();
        var changed = false;
        foreach (var p in config.Projects)
        {
            if (p.Repos.FirstOrDefault(files.DirectoryExists) is not { } repo) continue;
            var old = LegacyRoot(p.Id, instance);
            if (!files.DirectoryExists(old)) continue;
            var target = Ensure(Path.GetFullPath(repo).TrimEnd('\\', '/'), files);
            try
            {
                var n = MoveInto(files, old, target);
                changed |= Repoint(files, p, old, target);
                if (n > 0)
                {
                    moved.Add($"{p.Name} ({n})");
                    Rewrite(files, instance, home, p.Id, old, target);
                }
                TryDelete(files, old);
            }
            catch (Exception e) when (e is IOException or UnauthorizedAccessException) { }
        }
        if (changed) config.Save(instance, files);
        var (agents, chats) = MoveAgents(instance, home, config, files, probe);
        var (pictures, gone, bytes) = MovePreviews(instance, home, config, files);
        var lines = new List<string>();
        if (moved.Count > 0) lines.Add($"Moved projects' working files into .darg in their repos: {string.Join(", ", moved)}.");
        if (agents + chats > 0) lines.Add($"Moved {Count(agents, "saved agent")} and {Count(chats, "Fettle chat")} into their projects' folders.");
        if (pictures > 0) lines.Add($"Moved {Count(pictures, "preview picture")} into the agents' folders that show them.");
        if (gone > 0) lines.Add($"Deleted {Count(gone, "old preview picture")} no saved agent showed ({bytes / (1024.0 * 1024):0.#} MB).");
        return string.Join(" ", lines);
    }

    static string Count(int n, string what) => $"{n} {what}{(n == 1 ? "" : "s")}";

    public static string MoveSettings(IFileStore files, string instanceFolder)
    {
        var instance = instanceFolder;
        var path = InstanceConfig.FilePath(instance);
        if (!files.Exists(path)) return "";
        var before = Unsplit(files, path);
        if (before.Count == 0) return "";
        InstanceConfig config;
        try { config = InstanceConfig.Load(instance, files); }
        catch (Exception e) when (e is IOException or System.Text.Json.JsonException or UnauthorizedAccessException) { return ""; }
        var waiting = config.Projects.Where(p => before.Contains(p.Id) && SettingsFile(p, files) is not null).ToList();
        if (waiting.Count == 0) return "";
        var unmatched = waiting.SelectMany(p => Commits.Unmatched(p).Select(k => $"{p.Name}: {k}")).ToList();
        config.Save(instance, files);
        var after = Unsplit(files, path);
        var moved = waiting.Where(p => !after.Contains(p.Id)).ToList();
        var lines = new List<string>();
        if (moved.Count > 0)
        {
            var backup = files.Exists(path + ".bak") ? " (the old one kept as instance.json.bak)" : "";
            lines.Add($"Moved the settings of {string.Join(", ", moved.Select(p => p.Name))} out of instance.json into .darg/project.json{backup}.");
        }
        var left = config.Projects.Where(p => after.Contains(p.Id))
            .Select(p => $"{p.Name} ({(SettingsFile(p, files) is null ? "no repo here" : "its project.json couldn't be written")})").ToList();
        if (left.Count > 0) lines.Add($"Left in instance.json: {string.Join(", ", left)}.");
        var kept = unmatched.Where(u => moved.Any(p => u.StartsWith(p.Name + ": ", StringComparison.Ordinal))).ToList();
        if (kept.Count > 0) lines.Add($"Commit rules kept as written, naming no folder here: {string.Join("; ", kept)}.");
        return string.Join(" ", lines);
    }

    static HashSet<string> Unsplit(IFileStore files, string instanceJson)
    {
        var ids = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        try
        {
            var node = System.Text.Json.Nodes.JsonNode.Parse(files.ReadAllText(instanceJson), null,
                new System.Text.Json.JsonDocumentOptions { CommentHandling = System.Text.Json.JsonCommentHandling.Skip, AllowTrailingCommas = true });
            if (node is not System.Text.Json.Nodes.JsonObject root) return ids;
            var projects = root.FirstOrDefault(k => string.Equals(k.Key, "projects", StringComparison.OrdinalIgnoreCase)).Value;
            if (projects is not System.Text.Json.Nodes.JsonArray list) return ids;
            foreach (var entry in list.OfType<System.Text.Json.Nodes.JsonObject>())
                if (entry.FirstOrDefault(k => string.Equals(k.Key, "id", StringComparison.OrdinalIgnoreCase)).Value is System.Text.Json.Nodes.JsonValue v
                    && v.TryGetValue<string>(out var id)
                    && entry.Any(k => SharedKeys.Contains(k.Key, StringComparer.OrdinalIgnoreCase)))
                    ids.Add(id);
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException or System.Text.Json.JsonException) { }
        return ids;
    }

    static (int Agents, int Chats) MoveAgents(string instance, string? home, InstanceConfig config, IFileStore fileStore, IAgentStoreProbe? probe)
    {
        var root = Path.Combine(instance, "agents");
        if (!fileStore.DirectoryExists(root)) return (0, 0);
        var listed = config.Projects.Select(p => p.Id).ToHashSet(StringComparer.OrdinalIgnoreCase);
        int agents = 0, chats = 0;
        foreach (var dir in fileStore.Folders(root))
        {
            var name = Path.GetFileName(dir);
            var isChats = name == AgentStore.NoProject;
            IReadOnlyList<string> found;
            try { found = fileStore.Files(dir, "*.json"); } catch (Exception e) when (e is IOException or UnauthorizedAccessException) { continue; }
            if (found.Count == 0) continue;
            var from = PathTokens.ForStore(dir, home, fileStore);
            foreach (var file in found)
            {
                if (AgentStore.Read(file, from, files: fileStore) is not { } r) continue;
                var target = !isChats ? AgentStore.Folder(name, instance, home, fileStore)
                    : r.Project is { } p && listed.Contains(p) ? AgentStore.ChatsFolder(p, instance, home, fileStore)
                    : AgentStore.ChatsFolder(null, instance, home, fileStore);
                try
                {
                    var there = AgentStore.PathOf(target, r.Id);
                    if (!fileStore.Exists(there) || AgentStore.Read(there, PathTokens.None, files: fileStore) is not { } kept || kept.Updated < r.Updated) AgentStore.Save(target, r, files: fileStore);
                    fileStore.Delete(file);
                    if (isChats) chats++; else agents++;
                }
                catch (Exception e) when (e is IOException or UnauthorizedAccessException) { }
            }
            if (!isChats) TryDelete(fileStore, dir);
        }
        chats += MoveBenchChats(instance, home, listed, fileStore, probe);
        TryDelete(fileStore, Path.Combine(root, AgentStore.NoProject));
        TryDelete(fileStore, root);
        return (agents, chats);
    }

    static int MoveBenchChats(string instance, string? home, HashSet<string> listed, IFileStore fileStore, IAgentStoreProbe? probe)
    {
        var old = AgentStore.LegacyFolder(AgentStore.NoProject, instance);
        if (!fileStore.DirectoryExists(old)) return 0;
        var n = 0;
        foreach (var r in AgentStore.List(old, files: fileStore))
        {
            var target = r.Project is { } p && listed.Contains(p) ? AgentStore.ChatsFolder(p, instance, home, fileStore) : AgentStore.ChatsFolder(null, instance, home, fileStore);
            try
            {
                if (fileStore.Exists(AgentStore.PathOf(target, r.Id)) && AgentStore.Read(AgentStore.PathOf(target, r.Id), PathTokens.None, files: fileStore) is { } kept && kept.Updated >= r.Updated)
                    AgentStore.DeleteNow(old, r.Id, probe, fileStore);
                else AgentStore.Move(fileStore, old, target, r, now: true, probe);
                n++;
            }
            catch (Exception e) when (e is IOException or UnauthorizedAccessException) { }
        }
        return n;
    }

    static (int Moved, int Deleted, long Bytes) MovePreviews(string instance, string? home, InstanceConfig config, IFileStore files)
    {
        if (!files.DirectoryExists(Path.Combine(instance, AgentPictures.FolderName))) return (0, 0, 0);
        var stores = config.Projects.SelectMany(p => new[] { AgentStore.Folder(p.Id, instance, home, files), AgentStore.ChatsFolder(p.Id, instance, home, files) })
            .Append(AgentStore.ChatsFolder(null, instance, home, files)).ToList();
        var unread = new List<string>();
        var old = Path.Combine(instance, "agents");
        try
        {
            if (files.DirectoryExists(old))
                foreach (var dir in files.Folders(old))
                foreach (var file in files.Files(dir, "*.json"))
                    unread.Add(files.ReadAllText(file));
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException) { return (0, 0, 0); }
        try { return AgentPictures.MoveInstancePreviews(files, instance, stores, unread); }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException) { return (0, 0, 0); }
    }

    internal static int MoveInto(IFileStore files, string from, string to, Func<string, string, bool>? whenBoth = null)
    {
        var n = 0;
        files.CreateDirectory(to);
        foreach (var entry in files.Files(from).Concat(files.Folders(from)))
        {
            var dest = Path.Combine(to, Path.GetFileName(entry));
            try
            {
                if (files.DirectoryExists(entry))
                {
                    if (!files.DirectoryExists(dest) && SameVolume(entry, dest))
                        try { files.MoveFolder(entry, dest); n++; continue; }
                        catch (Exception e) when (e is IOException or UnauthorizedAccessException) { }
                    if (MoveInto(files, entry, dest, whenBoth) > 0) n++;
                    TryDelete(files, entry);
                }
                else if (!files.Exists(dest) && !files.DirectoryExists(dest)) { files.Move(entry, dest, false); n++; }
                else if (files.Exists(dest) && whenBoth?.Invoke(entry, dest) == true) n++;
            }
            catch (Exception e) when (e is IOException or UnauthorizedAccessException) { }
        }
        return n;
    }

    static bool SameVolume(string a, string b) =>
        string.Equals(Path.GetPathRoot(Path.GetFullPath(a)), Path.GetPathRoot(Path.GetFullPath(b)), StringComparison.OrdinalIgnoreCase);

    internal static void TryDelete(IFileStore files, string dir)
    {
        try { if (files.IsEmpty(dir)) files.DeleteFolder(dir); } catch (Exception e) when (e is IOException or UnauthorizedAccessException) { }
    }

    static bool Repoint(IFileStore files, ProjectConfig p, string old, string target)
    {
        var any = false;
        string? Swap(string? path)
        {
            if (path is null) return null;
            var full = Path.GetFullPath(path).TrimEnd('\\', '/');
            var prefix = Path.GetFullPath(old).TrimEnd('\\', '/');
            if (!full.StartsWith(prefix + Path.DirectorySeparatorChar, StringComparison.OrdinalIgnoreCase)) return path;
            var moved = target + full[prefix.Length..];
            if (files.DirectoryExists(full) || !files.DirectoryExists(moved)) return path;
            any = true;
            return moved.Replace('\\', '/');
        }
        p.Boards = Swap(p.Boards);
        p.Notes = Swap(p.Notes);
        return any;
    }

    internal static void Rewrite(IFileStore store, string instance, string? home, string projectId, string old, string target)
    {
        var places = new List<(string Folder, IReadOnlyList<string> Found)>();
        void Add(string folder, Func<string, IReadOnlyList<string>> list)
        {
            if (!store.DirectoryExists(folder)) return;
            try { places.Add((folder, list(folder))); } catch (Exception e) when (e is IOException or UnauthorizedAccessException) { }
        }
        Add(AgentStore.Folder(projectId, instance, home, store), f => store.Files(f, AgentStore.AgentFile, true));
        Add(AgentStore.ChatsFolder(projectId, instance, home, store), f => store.Files(f, AgentStore.ChatFile, true));
        Add(AgentStore.LegacyFolder(projectId, instance), f => store.Files(f, "*.json"));
        string[] Forms(string p) => [p, p.Replace('\\', '/'), p.Replace("\\", "\\\\")];
        var oldFull = Path.GetFullPath(old).TrimEnd('\\', '/');
        var targetFull = Path.GetFullPath(target).TrimEnd('\\', '/');
        foreach (var (folder, found) in places)
        {
            var from = Forms(oldFull);
            var to = Forms(targetFull);
            var tokens = PathTokens.ForStore(folder, home, store);
            var (tokOld, tokTarget) = (tokens.Tokenise(oldFull), tokens.Tokenise(targetFull));
            if (tokOld != oldFull && tokOld != tokTarget) { from = [.. from, tokOld]; to = [.. to, tokTarget]; }
            foreach (var file in found)
            {
                try
                {
                    var text = store.ReadAllText(file);
                    var next = text;
                    for (var i = 0; i < from.Length; i++) next = next.Replace(from[i], to[i], StringComparison.OrdinalIgnoreCase);
                    if (next != text) store.WriteAllText(file, next);
                }
                catch (Exception e) when (e is IOException or UnauthorizedAccessException) { }
            }
        }
    }
}
