using System.Text;

namespace Darg.Core.Projects;

/// <summary>Where a project's working files live (WOR-0144): reports, mistakes, artifacts, its own flows, and the
/// board and notes Darg made, all in a <c>.darg</c> folder at the top of the project's first repo that is on this
/// machine, ignored by git through <c>.git/info/exclude</c> (a project opts in to committing it by deleting that line).
/// A project with no repo here keeps the folder in the instance's data, <c>&lt;instance&gt;/projects/&lt;id&gt;</c>.
/// Agents work in worktrees but this folder is in the main checkout only, so they are always given absolute paths.</summary>
public static class ProjectData
{
    public const string FolderName = ".darg";

    static readonly object Gate = new();
    static (string File, DateTime Stamp, InstanceConfig Config)? _cached;
    static readonly HashSet<string> Ensured = new(StringComparer.OrdinalIgnoreCase);

    /// <summary>The project's folder for working files: <c>&lt;first repo&gt;/.darg</c>, else the old data folder.
    /// A repo's .darg is made, and put in .git/info/exclude, the first time it's asked for.</summary>
    public static string Root(string projectId, string instanceFolder)
    {
        var instance = instanceFolder;
        FileReads.Note("project root", instance); // instance.json's stamp, each repo's folder and .darg: keep it off the UI thread (WOR-0361)
        if (RepoOf(projectId, instance) is { } repo) return Ensure(repo);
        return LegacyRoot(projectId, instance);
    }

    /// <summary>The <c>.darg</c> folder is synced: a git worktree of its own (on the <c>darg</c> branch), not a plain folder
    /// inside the code repo. Only then may git run in it, since git in a plain one reads the code repo around it (LEA-0003).</summary>
    public static bool IsSynced(IFileStore files, string dargFolder) =>
        files.Exists(Path.Combine(dargFolder, ".git")) || files.DirectoryExists(Path.Combine(dargFolder, ".git"));

    /// <summary>The old place: <c>&lt;instance&gt;/projects/&lt;id&gt;</c>.</summary>
    public static string LegacyRoot(string projectId, string instanceFolder) =>
        Path.Combine(instanceFolder, "projects", Safe(projectId));

    public static string Safe(string id) => FileNames.Safe(id);

    /// <summary>The project's first repo that exists here, or null (also for a project the instance doesn't list).</summary>
    public static string? RepoOf(string projectId, string instanceFolder)
    {
        var config = Config(instanceFolder);
        var p = config?.Projects.FirstOrDefault(x => string.Equals(x.Id, projectId, StringComparison.OrdinalIgnoreCase));
        return p?.Repos.FirstOrDefault(Directory.Exists) is { } r ? Path.GetFullPath(r).TrimEnd('\\', '/') : null;
    }

    /// <summary>The instance's projects as instance.json lists them (none if it won't read), from the same cache.</summary>
    public static IReadOnlyList<ProjectConfig> Projects(string instanceFolder) => Config(instanceFolder)?.Projects ?? [];

    /// <summary>The instance's config, read again only when instance.json changes (paths are asked for constantly).</summary>
    static InstanceConfig? Config(string instanceFolder)
    {
        var file = InstanceConfig.FilePath(instanceFolder);
        try
        {
            if (!File.Exists(file)) return null;
            var stamp = File.GetLastWriteTimeUtc(file);
            lock (Gate)
            {
                if (_cached is { } c && c.File == file && c.Stamp == stamp) return c.Config;
                var config = InstanceConfig.Load(instanceFolder);
                _cached = (file, stamp, config);
                return config;
            }
        }
        catch (Exception e) when (e is IOException or System.Text.Json.JsonException or UnauthorizedAccessException) { return null; }
    }

    /// <summary>The keys of a project's entry in instance.json that live in its project.json once it has one (PRO-0002).
    /// What isn't here (id, repos, boards, notes, docs, mcp, maxAgents, fullPictures, sync, plugins) stays in instance.json.</summary>
    public static readonly string[] SharedKeys = ["name", "color", "commands", "commits", "preview", "gitHub", "features", "favourSonnet"];

    /// <summary>The project's first repo as a full path, when it is on this machine; null when it isn't. Never a later repo
    /// that is here: project.json belongs with the first one (PRO-0009, the plan's answer on a missing first repo), so a
    /// second repo never gets a file of its own.</summary>
    internal static string? FirstRepo(ProjectConfig p) =>
        p.Repos.FirstOrDefault(r => !string.IsNullOrWhiteSpace(r)) is { } r && Directory.Exists(r) ? Path.GetFullPath(r).TrimEnd('\\', '/') : null;

    /// <summary>Where the project's project.json is: <c>.darg/project.json</c> in its first repo here; null with no repo here.</summary>
    public static string? SettingsFile(ProjectConfig p) =>
        FirstRepo(p) is { } repo ? ProjectFile.PathIn(Path.Combine(repo, FolderName)) : null;

    /// <summary>Fills the project's own settings from its project.json, which wins over what instance.json had. With no file,
    /// one that won't read, or one naming another project's id (two projects listing the same first repo), the project is
    /// left as instance.json has it. Given the instance folder, a file read is kept there (<see cref="KeptCopy"/>, PRO-0009),
    /// and with no repo here the kept copy stands in for it, so the project still opens with its commands, features and
    /// account. Once the repo is here the copy is never read: the file's next read replaces it. Returns whether settings
    /// were read (from the file or the copy).</summary>
    public static bool ReadSettings(ProjectConfig p, string instanceFolder)
    {
        var kept = instanceFolder is null || p.Id.Length == 0 ? null : KeptCopy(instanceFolder, p.Id);
        if (SettingsFile(p) is { } path)
        {
            var read = ProjectFile.Read(path);
            if (read.File is { } f && SameId(f, p))
            {
                Fill(p, f);
                if (kept is not null) Keep(path, kept);
                return true;
            }
            // the repo is here: the copy is never read in the file's place. It isn't deleted either while the file is
            // missing or won't read (a clone before its .darg has synced, a merge half done): it is all that is left of
            // the settings a split took out of instance.json, and the next read of the file replaces it.
            return false;
        }
        if (kept is null || ProjectFile.Read(kept).File is not { } copy || !SameId(copy, p)) return false;
        Fill(p, copy);
        return true;
    }

    /// <summary>Where the last project.json read for <paramref name="projectId"/> is kept on this machine (PRO-0009):
    /// <c>&lt;instance&gt;/project-copies/&lt;id&gt;.json</c>, outside <c>projects/&lt;id&gt;</c> so <see cref="Migrate"/> never
    /// moves it into a repo.</summary>
    public static string KeptCopy(string instanceFolder, string projectId) =>
        Path.Combine(instanceFolder, "project-copies", Safe(projectId) + ".json");

    /// <summary>Fills the project's own settings from a project.json already read (PRO-0010, a change seen under a running
    /// Darg), as <see cref="ReadSettings"/> does; false, and the project left as it was, when the file names another
    /// project's id.</summary>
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

    /// <summary>Writes the project's own settings to its project.json (made with its <c>.darg</c> if need be; left alone when
    /// it already says the same). A command's or the preview's cwd under the first repo is written relative to it. The repos
    /// are listed by folder name with their remote, then any the file listed that this machine's config doesn't (another
    /// machine's), so they aren't lost. False when there is no repo here or the file couldn't be written: the caller then keeps
    /// the settings in instance.json. Given the instance folder, the kept copy (PRO-0009) is made to say what the file says;
    /// with no repo here, a kept copy takes the settings instead, so an edit made in Setup meanwhile still shows on the next
    /// start, and nothing is written to any repo.</summary>
    public static bool WriteSettings(ProjectConfig p, string instanceFolder)
    {
        var kept = instanceFolder is null || p.Id.Length == 0 ? null : KeptCopy(instanceFolder, p.Id);
        if (FirstRepo(p) is not { } repo)
        {
            if (kept is not null && ProjectFile.Read(kept).File is { } copy && SameId(copy, p))
            {
                FillFile(copy, p, copy, null);
                copy.Write(kept);
            }
            return false;
        }
        var path = ProjectFile.PathIn(Ensure(repo));
        var read = ProjectFile.Read(path);
        if (read.Error is not null) return false; // a broken file is never written over; the settings stay in instance.json
        var had = read.File;
        if (had is not null && !SameId(had, p)) return false; // another project's file: never taken over
        var f = had ?? new ProjectFile();
        FillFile(f, p, had, repo);
        if (f.Write(path).Error is not null) return false;
        if (kept is not null) Keep(path, kept);
        return true;
    }

    /// <summary>Puts the project's settings into <paramref name="f"/>, the repos merged with those <paramref name="had"/>
    /// listed; <paramref name="repo"/> (the first repo here, if any) makes a cwd under it relative.</summary>
    static void FillFile(ProjectFile f, ProjectConfig p, ProjectFile? had, string? repo)
    {
        f.Id = p.Id;
        f.Name = p.Name;
        f.Color = p.Color;
        f.GitHub = p.GitHub;
        f.Commands = p.Commands.Select(c => new ProjectCommand { Name = c.Name, Command = c.Command, Cwd = RelativeTo(repo, c.Cwd), Os = c.Os }).ToList();
        f.Commits = Commits.ForFile(p); // full paths made repo names, docs or boards (PRO-0003); one none holds kept as written
        f.Preview = p.Preview is { } pv ? new ProjectPreview { Command = pv.Command, Cwd = RelativeTo(repo, pv.Cwd), Url = pv.Url } : null;
        f.Features = [.. p.Features];
        f.FavourSonnet = p.FavourSonnet == true;
        var repos = p.Repos.Where(r => !string.IsNullOrWhiteSpace(r)).Select(r =>
        {
            var name = ProjectConfig.RepoName(r);
            var remote = Directory.Exists(r) ? RemoteOf(r) : null;
            remote ??= had?.Repos.FirstOrDefault(x => string.Equals(x.Folder, name, StringComparison.OrdinalIgnoreCase))?.Remote;
            return new ProjectRepo { Folder = name, Remote = remote };
        }).ToList();
        foreach (var other in had?.Repos ?? [])
            if (!repos.Any(x => string.Equals(x.Folder, other.Folder, StringComparison.OrdinalIgnoreCase))) repos.Add(other);
        f.Repos = repos;
    }

    /// <summary>Makes the kept copy hold exactly the bytes of the repo's project.json, through a temp file and a rename, and
    /// not at all when it already does. A copy that can't be made is left for the next read.</summary>
    static void Keep(string file, string kept)
    {
        try
        {
            var bytes = File.ReadAllBytes(file);
            if (File.Exists(kept) && File.ReadAllBytes(kept).AsSpan().SequenceEqual(bytes)) return;
            Directory.CreateDirectory(Path.GetDirectoryName(kept)!);
            var temp = kept + "." + Environment.ProcessId + "." + Guid.NewGuid().ToString("N")[..8] + ".tmp";
            try
            {
                File.WriteAllBytes(temp, bytes);
                File.Move(temp, kept, overwrite: true);
            }
            finally { if (File.Exists(temp)) File.Delete(temp); }
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException) { }
    }

    static bool SameId(ProjectFile f, ProjectConfig p) =>
        f.Id.Length == 0 || string.Equals(f.Id, p.Id, StringComparison.OrdinalIgnoreCase);

    /// <summary>A cwd under <paramref name="repo"/> made relative to it (forward slashes, "." for the repo itself), so no
    /// machine's path goes into the shared file; a relative one gets forward slashes; any other is kept as written.</summary>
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

    /// <summary>The repo's origin URL (else its first remote's) read from its git config, without starting git; null if none.</summary>
    public static string? RemoteOf(string repo)
    {
        try
        {
            if (GitDir(repo) is not { } git || !File.Exists(Path.Combine(git, "config"))) return null;
            string? section = null, first = null;
            foreach (var raw in File.ReadLines(Path.Combine(git, "config")))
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

    static string Ensure(string repo)
    {
        var folder = Path.Combine(repo, FolderName);
        lock (Gate)
        {
            if (Ensured.Contains(folder)) return folder;
            // only when .darg is new: a project that opted in (deleted the exclude line, committed .darg) keeps it so
            var isNew = !Directory.Exists(folder);
            try
            {
                Directory.CreateDirectory(folder);
                if (isNew) Exclude(repo);
            }
            catch (Exception e) when (e is IOException or UnauthorizedAccessException) { }
            Ensured.Add(folder);
        }
        return folder;
    }

    /// <summary>Adds <c>.darg/</c> (or another top-level folder, <paramref name="folder"/>) to the repo's .git/info/exclude
    /// unless a line for it is already there. Works for a worktree or submodule too (a .git file pointing at the real
    /// folder). Returns whether it wrote one.</summary>
    public static bool Exclude(string repo, string folder = FolderName)
    {
        var git = GitDir(repo);
        if (git is null) return false;
        var file = Path.Combine(git, "info", "exclude");
        var text = File.Exists(file) ? File.ReadAllText(file) : "";
        if (text.Split('\n').Any(l => l.Trim().Trim('/') == folder)) return false;
        Directory.CreateDirectory(Path.GetDirectoryName(file)!);
        File.AppendAllText(file, (text.Length > 0 && !text.EndsWith('\n') ? "\n" : "") + $"{folder}/\n");
        return true;
    }

    /// <summary>The folder git keeps its info in: the repo's .git, or what a .git file points to.</summary>
    static string? GitDir(string repo)
    {
        var dotGit = Path.Combine(repo, ".git");
        if (Directory.Exists(dotGit)) return dotGit;
        if (!File.Exists(dotGit)) return null;
        var line = File.ReadLines(dotGit).FirstOrDefault(l => l.StartsWith("gitdir:", StringComparison.OrdinalIgnoreCase));
        if (line is null) return null;
        var dir = line["gitdir:".Length..].Trim();
        dir = Path.GetFullPath(Path.IsPathRooted(dir) ? dir : Path.Combine(repo, dir));
        // a linked worktree's own folder holds a commondir pointer: info/exclude is shared, in the main .git
        var common = Path.Combine(dir, "commondir");
        if (File.Exists(common))
            dir = Path.GetFullPath(Path.Combine(dir, File.ReadAllText(common).Trim()));
        return Directory.Exists(dir) ? dir : null;
    }

    /// <summary>Moves what's in each project's old data folder into its repo's .darg, once: run at start, before anything
    /// opens a path (a live agent would hold the old ones). A board or notes folder that was in the old folder is
    /// repointed in the config; one set elsewhere (the vault's Tatty) stays. Returns what moved, in a line, or "".</summary>
    public static string Migrate(string instanceFolder, string? home, IAgentStoreProbe? probe = null)
    {
        var instance = instanceFolder;
        InstanceConfig config;
        try { config = InstanceConfig.Load(instance); } catch (Exception e) when (e is IOException or System.Text.Json.JsonException) { return ""; }
        var moved = new List<string>();
        var changed = false;
        foreach (var p in config.Projects)
        {
            if (p.Repos.FirstOrDefault(Directory.Exists) is not { } repo) continue;
            var old = LegacyRoot(p.Id, instance);
            if (!Directory.Exists(old)) continue;
            var target = Ensure(Path.GetFullPath(repo).TrimEnd('\\', '/'));
            try
            {
                var n = MoveInto(old, target);
                // repointed whether or not anything went this time: a board left by an earlier start may have just gone
                changed |= Repoint(p, old, target);
                if (n > 0)
                {
                    moved.Add($"{p.Name} ({n})");
                    Rewrite(instance, home, p.Id, old, target);
                }
                TryDelete(old);
            }
            catch (Exception e) when (e is IOException or UnauthorizedAccessException) { }
        }
        if (changed) config.Save(instance);
        var (agents, chats) = MoveAgents(instance, home, config, probe);
        var (pictures, gone, bytes) = MovePreviews(instance, home, config);
        var lines = new List<string>();
        if (moved.Count > 0) lines.Add($"Moved projects' working files into .darg in their repos: {string.Join(", ", moved)}.");
        if (agents + chats > 0) lines.Add($"Moved {Count(agents, "saved agent")} and {Count(chats, "Fettle chat")} into their projects' folders.");
        if (pictures > 0) lines.Add($"Moved {Count(pictures, "preview picture")} into the agents' folders that show them.");
        if (gone > 0) lines.Add($"Deleted {Count(gone, "old preview picture")} no saved agent showed ({bytes / (1024.0 * 1024):0.#} MB).");
        return string.Join(" ", lines);
    }

    static string Count(int n, string what) => $"{n} {what}{(n == 1 ? "" : "s")}";

    /// <summary>PRO-0004: each project's own settings (<see cref="SharedKeys"/>) out of instance.json into its
    /// <c>.darg/project.json</c>, once, as the plan's question on moving settings answers: automatically on the first start,
    /// the old keys removed, the instance.json before it kept as instance.json.bak. Run first at start, before
    /// <see cref="Migrate"/> (whose save would split them without saying so). It goes through <see cref="InstanceConfig.Save"/>,
    /// the one write path, so a project with no repo here, or whose project.json is another project's or won't read, keeps its
    /// settings in instance.json and is listed. Ids are never touched. Returns what moved, in a line, or "" when no project
    /// with a repo here still has a setting in instance.json, in which case nothing is written (so a second run changes
    /// nothing, and a project left for want of a repo isn't named on every start).</summary>
    public static string MoveSettings(string instanceFolder)
    {
        var instance = instanceFolder;
        var path = InstanceConfig.FilePath(instance);
        if (!File.Exists(path)) return "";
        var before = Unsplit(path);
        if (before.Count == 0) return "";
        InstanceConfig config;
        try { config = InstanceConfig.Load(instance); }
        catch (Exception e) when (e is IOException or System.Text.Json.JsonException or UnauthorizedAccessException) { return ""; }
        var waiting = config.Projects.Where(p => before.Contains(p.Id) && SettingsFile(p) is not null).ToList();
        if (waiting.Count == 0) return "";
        var unmatched = waiting.SelectMany(p => Commits.Unmatched(p).Select(k => $"{p.Name}: {k}")).ToList();
        config.Save(instance);
        var after = Unsplit(path);
        var moved = waiting.Where(p => !after.Contains(p.Id)).ToList();
        var lines = new List<string>();
        if (moved.Count > 0)
        {
            var backup = File.Exists(path + ".bak") ? " (the old one kept as instance.json.bak)" : "";
            lines.Add($"Moved the settings of {string.Join(", ", moved.Select(p => p.Name))} out of instance.json into .darg/project.json{backup}.");
        }
        var left = config.Projects.Where(p => after.Contains(p.Id))
            .Select(p => $"{p.Name} ({(SettingsFile(p) is null ? "no repo here" : "its project.json couldn't be written")})").ToList();
        if (left.Count > 0) lines.Add($"Left in instance.json: {string.Join(", ", left)}.");
        var kept = unmatched.Where(u => moved.Any(p => u.StartsWith(p.Name + ": ", StringComparison.Ordinal))).ToList();
        if (kept.Count > 0) lines.Add($"Commit rules kept as written, naming no folder here: {string.Join("; ", kept)}.");
        return string.Join(" ", lines);
    }

    /// <summary>The ids of instance.json's projects whose entry still holds one of <see cref="SharedKeys"/>; none if it won't read.</summary>
    static HashSet<string> Unsplit(string instanceJson)
    {
        var ids = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        try
        {
            var node = System.Text.Json.Nodes.JsonNode.Parse(File.ReadAllText(instanceJson), null,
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

    /// <summary>AGE-0003: saved agents from the instance's <c>agents/&lt;project id&gt;/&lt;id&gt;.json</c> into their project's
    /// <see cref="AgentStore.Folder"/>, a folder each, and Fettle's chats from <c>agents/~bench/&lt;id&gt;.json</c> into their
    /// project's <see cref="AgentStore.ChatsFolder"/> (a chat of no project, or of one this instance doesn't list, into
    /// ~bench's own, still in the instance). Each record is read with the old folder's roots and written with the new one's,
    /// so its paths are tokens. One already in its new place stays as it is there unless the old file was saved later (an
    /// older copy of Darg still running and saving there); the old file goes either way, so the next
    /// start finds nothing to move. A file that won't read is left where it is.</summary>
    static (int Agents, int Chats) MoveAgents(string instance, string? home, InstanceConfig config, IAgentStoreProbe? probe)
    {
        var root = Path.Combine(instance, "agents");
        if (!Directory.Exists(root)) return (0, 0);
        var listed = config.Projects.Select(p => p.Id).ToHashSet(StringComparer.OrdinalIgnoreCase);
        int agents = 0, chats = 0;
        foreach (var dir in Directory.GetDirectories(root))
        {
            var name = Path.GetFileName(dir);
            var isChats = name == AgentStore.NoProject;
            string[] files;
            try { files = Directory.GetFiles(dir, "*.json"); } catch (Exception e) when (e is IOException or UnauthorizedAccessException) { continue; }
            if (files.Length == 0) continue;
            var from = PathTokens.ForStore(dir, home); // the old layout's roots: that project's, or every project's for ~bench
            foreach (var file in files)
            {
                if (AgentStore.Read(file, from) is not { } r) continue;
                var target = !isChats ? AgentStore.Folder(name, instance, home)
                    : r.Project is { } p && listed.Contains(p) ? AgentStore.ChatsFolder(p, instance, home)
                    : AgentStore.ChatsFolder(null, instance, home);
                try
                {
                    var there = AgentStore.PathOf(target, r.Id);
                    if (!File.Exists(there) || AgentStore.Read(there, PathTokens.None) is not { } kept || kept.Updated < r.Updated) AgentStore.Save(target, r);
                    File.Delete(file);
                    if (isChats) chats++; else agents++;
                }
                catch (Exception e) when (e is IOException or UnauthorizedAccessException) { } // held open: the next start tries again
            }
            if (!isChats) TryDelete(dir);
        }
        chats += MoveBenchChats(instance, home, listed, probe);
        TryDelete(Path.Combine(root, AgentStore.NoProject));
        TryDelete(root);
        return (agents, chats);
    }

    /// <summary>PER-0006: Fettle chats saved as folders in the old <c>agents/~bench</c> go to where their project says: a listed
    /// project's <see cref="AgentStore.ChatsFolder"/>, else <c>synced/chats</c> (<see cref="AgentStore.Move"/>, so their pictures and
    /// the paths to them go with them). One already in its new place stays unless the old was saved later.</summary>
    static int MoveBenchChats(string instance, string? home, HashSet<string> listed, IAgentStoreProbe? probe)
    {
        var old = AgentStore.LegacyFolder(AgentStore.NoProject, instance);
        if (!Directory.Exists(old)) return 0;
        var n = 0;
        foreach (var r in AgentStore.List(old))
        {
            var target = r.Project is { } p && listed.Contains(p) ? AgentStore.ChatsFolder(p, instance, home) : AgentStore.ChatsFolder(null, instance, home);
            try
            {
                if (File.Exists(AgentStore.PathOf(target, r.Id)) && AgentStore.Read(AgentStore.PathOf(target, r.Id), PathTokens.None) is { } kept && kept.Updated >= r.Updated)
                    AgentStore.DeleteNow(old, r.Id, probe);
                else AgentStore.Move(old, target, r, now: true, probe);
                n++;
            }
            catch (Exception e) when (e is IOException or UnauthorizedAccessException) { } // held open: the next start tries again
        }
        // the old folders are deleted here, not in the background: a one-off as Darg starts, so it can wait, and the legacy
        // folder is removed only once they are gone (WOR-0328). In the background they waited for a pool thread, which a
        // loaded machine didn't give within FlushDeletes' wait, and ~bench stayed (WOR-0372)
        return n;
    }

    /// <summary>AGE-0004: the instance's old <c>previews</c> folder into the folders of the saved agents that show them, and
    /// the rest deleted (<see cref="AgentPictures.MoveInstancePreviews"/>), after <see cref="MoveAgents"/> so every agent is in
    /// its folder. Every store this instance has: each listed project's agents and chats, and the chats of no project. A
    /// record left unread in the old agents folder keeps the pictures it names.</summary>
    static (int Moved, int Deleted, long Bytes) MovePreviews(string instance, string? home, InstanceConfig config)
    {
        if (!Directory.Exists(Path.Combine(instance, AgentPictures.FolderName))) return (0, 0, 0);
        var stores = config.Projects.SelectMany(p => new[] { AgentStore.Folder(p.Id, instance, home), AgentStore.ChatsFolder(p.Id, instance, home) })
            .Append(AgentStore.ChatsFolder(null, instance, home)).ToList();
        var unread = new List<string>();
        var old = Path.Combine(instance, "agents");
        try
        {
            if (Directory.Exists(old))
                foreach (var dir in Directory.GetDirectories(old))
                foreach (var file in Directory.GetFiles(dir, "*.json"))
                    unread.Add(File.ReadAllText(file));
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException) { return (0, 0, 0); } // can't tell what they name: delete nothing
        try { return AgentPictures.MoveInstancePreviews(instance, stores, unread); }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException) { return (0, 0, 0); }
    }

    /// <summary>Every entry of <paramref name="from"/> into <paramref name="to"/>, merging a folder that's in both and
    /// keeping the file already there; returns how many entries went. The instance's data is usually on C: and repos
    /// on another drive, where <see cref="Directory.Move"/> refuses (WOR-0152: nothing moved, so reports, artifacts and
    /// notes vanished from view): a folder then goes file by file. An entry that can't move (a file held open) stays
    /// behind for the next start, and the rest still go.
    ///
    /// <paramref name="whenBoth"/> settles a file that is in both (DAR-0002's bring-in compares their contents): given
    /// the file moving and the one there, it deals with the one moving and says whether it went. Without it the one
    /// there is kept and the other stays behind.</summary>
    internal static int MoveInto(string from, string to, Func<string, string, bool>? whenBoth = null)
    {
        var n = 0;
        Directory.CreateDirectory(to);
        foreach (var entry in Directory.GetFileSystemEntries(from))
        {
            var dest = Path.Combine(to, Path.GetFileName(entry));
            try
            {
                if (Directory.Exists(entry))
                {
                    if (!Directory.Exists(dest) && SameVolume(entry, dest))
                        try { Directory.Move(entry, dest); n++; continue; }
                        catch (Exception e) when (e is IOException or UnauthorizedAccessException) { } // held open, or a mount point: go file by file
                    if (MoveInto(entry, dest, whenBoth) > 0) n++;
                    TryDelete(entry);
                }
                else if (!File.Exists(dest) && !Directory.Exists(dest)) { File.Move(entry, dest); n++; }
                else if (File.Exists(dest) && whenBoth?.Invoke(entry, dest) == true) n++;
            }
            catch (Exception e) when (e is IOException or UnauthorizedAccessException) { }
        }
        return n;
    }

    static bool SameVolume(string a, string b) =>
        string.Equals(Path.GetPathRoot(Path.GetFullPath(a)), Path.GetPathRoot(Path.GetFullPath(b)), StringComparison.OrdinalIgnoreCase);

    internal static void TryDelete(string dir)
    {
        try { if (!Directory.EnumerateFileSystemEntries(dir).Any()) Directory.Delete(dir); } catch (Exception e) when (e is IOException or UnauthorizedAccessException) { }
    }

    /// <summary>Boards and notes the config put in the old folder now point into .darg; anywhere else is left.</summary>
    static bool Repoint(ProjectConfig p, string old, string target)
    {
        var any = false;
        string? Swap(string? path)
        {
            if (path is null) return null;
            var full = Path.GetFullPath(path).TrimEnd('\\', '/');
            var prefix = Path.GetFullPath(old).TrimEnd('\\', '/');
            if (!full.StartsWith(prefix + Path.DirectorySeparatorChar, StringComparison.OrdinalIgnoreCase)) return path;
            var moved = target + full[prefix.Length..];
            // not all of it could move (a file held open): keep pointing where it is until the next start takes the rest
            if (Directory.Exists(full) || !Directory.Exists(moved)) return path;
            any = true;
            return moved.Replace('\\', '/');
        }
        p.Boards = Swap(p.Boards);
        p.Notes = Swap(p.Notes);
        return any;
    }

    /// <summary>Saved agents carry the old folders in their saved arguments (--add-dir, the report path): point them at the
    /// new ones. Wherever they are: the project's agents and chats in their folders (AGE-0003; the old data folder held them
    /// when the project had no repo, and has just moved into .darg with them), and the flat files from before that.</summary>
    internal static void Rewrite(string instance, string? home, string projectId, string old, string target)
    {
        var places = new List<(string Folder, string[] Files)>();
        void Add(string folder, Func<string, string[]> files)
        {
            if (!Directory.Exists(folder)) return;
            try { places.Add((folder, files(folder))); } catch (Exception e) when (e is IOException or UnauthorizedAccessException) { }
        }
        Add(AgentStore.Folder(projectId, instance, home), f => Directory.GetFiles(f, AgentStore.AgentFile, SearchOption.AllDirectories));
        Add(AgentStore.ChatsFolder(projectId, instance, home), f => Directory.GetFiles(f, AgentStore.ChatFile, SearchOption.AllDirectories));
        Add(AgentStore.LegacyFolder(projectId, instance), f => Directory.GetFiles(f, "*.json"));
        string[] Forms(string p) => [p, p.Replace('\\', '/'), p.Replace("\\", "\\\\")];
        var oldFull = Path.GetFullPath(old).TrimEnd('\\', '/');
        var targetFull = Path.GetFullPath(target).TrimEnd('\\', '/');
        foreach (var (folder, files) in places)
        {
            var from = Forms(oldFull);
            var to = Forms(targetFull);
            // records written since AGE-0001 hold the folders as tokens ({instance}/projects/x, {darg}): those too
            var tokens = PathTokens.ForStore(folder, home);
            var (tokOld, tokTarget) = (tokens.Tokenise(oldFull), tokens.Tokenise(targetFull));
            if (tokOld != oldFull && tokOld != tokTarget) { from = [.. from, tokOld]; to = [.. to, tokTarget]; }
            foreach (var file in files)
            {
                try
                {
                    var text = File.ReadAllText(file);
                    var next = text;
                    for (var i = 0; i < from.Length; i++) next = next.Replace(from[i], to[i], StringComparison.OrdinalIgnoreCase);
                    if (next != text) File.WriteAllText(file, next, new UTF8Encoding(false));
                }
                catch (Exception e) when (e is IOException or UnauthorizedAccessException) { }
            }
        }
    }
}
