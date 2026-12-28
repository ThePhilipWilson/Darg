using System.Text.Json;
using System.Text.Json.Nodes;
using System.Text.RegularExpressions;

namespace Darg.Core.Projects;

public sealed record DetectedProject(ProjectConfig Project, List<string> Found, ProjectConfig? Existing = null)
{
    public void Deconstruct(out ProjectConfig project, out List<string> found) { project = Project; found = Found; }
}

public static class ProjectDetect
{
    static readonly string[] Palette = ["#e0a84a", "#6aa5e8", "#a784e0", "#5fbf7f", "#e06464", "#e07ab8", "#4fc1c1", "#c9c9c9"];

    public static DetectedProject FromFolder(IFileStore files, string root, IReadOnlyList<ProjectConfig> others,
        IReadOnlyList<string> ghAccounts, string dataFolder, IHubCli hub)
    {
        root = Path.GetFullPath(root).TrimEnd('\\', '/');
        var found = new List<string>();
        var (file, holder, error) = SharedIn(files, root);
        if (error is not null) found.Add($"{error}; worked out from the folder instead.");
        if (file is not null && file.Id.Length > 0
            && others.FirstOrDefault(o => string.Equals(o.Id, file.Id, StringComparison.OrdinalIgnoreCase)) is { } existing)
            return new(existing, [$"This folder's {ProjectData.FolderName}/{ProjectFile.FileName} is {Said(file, existing)}, already a project here: selected it rather than adding it twice."], existing);

        var name = file is { Name.Length: > 0 } ? file.Name : Pretty(Path.GetFileName(root));
        var id = file is { Id.Length: > 0 } ? file.Id : Slug(name);
        if (file is not { Id.Length: > 0 })
        {
            var taken = others.Select(o => o.Id).ToHashSet(StringComparer.OrdinalIgnoreCase);
            for (var n = 2; taken.Contains(id); n++) id = $"{Slug(name)}-{n}";
        }
        var p = new ProjectConfig { Id = id, Name = name, Color = file?.Color ?? Palette[others.Count % Palette.Length] };

        if (file is not null)
        {
            found.Add(FromFileText(file));
            p.Commands = file.Commands.Select(c => new SavedCommand { Name = c.Name, Command = c.Command, Cwd = c.Cwd, Os = c.Os }).ToList();
            p.Commits = file.Commits.Count > 0 ? new Dictionary<string, string>(file.Commits) : null;
            p.Preview = file.Preview is { } pv ? new PreviewConfig { Command = pv.Command, Cwd = pv.Cwd, Url = pv.Url } : null;
            p.GitHub = file.GitHub;
            p.Features = [.. file.Features];
            MatchRepos(files, p, file, holder!, root, found);
        }
        else
        {
            if (Repo.IsGit(root)) p.Repos.Add(Fwd(root));
            foreach (var d in SafeDirs(files, root))
                if (Repo.IsGit(d)) p.Repos.Add(Fwd(d));
            found.Add(p.Repos.Count switch
            {
                0 => "No git repo here; the code view and GitHub page need one.",
                1 => $"Repo: {p.Repos[0]}",
                _ => $"{p.Repos.Count} repos: {string.Join(", ", p.Repos.Select(Path.GetFileName))}",
            });
        }

        var boards = FindBoards(files, root);
        if (boards is not null) { p.Boards = Fwd(boards); found.Add($"Boards found: {p.Boards}"); }
        else if (p.Repos.Count > 0)
        {
            var repo = Path.GetFullPath(p.Repos[0]);
            var isNew = !files.DirectoryExists(Path.Combine(repo, ProjectData.FolderName));
            var tasks = Path.Combine(repo, ProjectData.FolderName, "tasks");
            NewBoard(files, Path.Combine(tasks, "Main"), Prefix(name));
            if (isNew) ProjectData.Exclude(repo);
            p.Boards = Fwd(tasks);
            found.Add($"No boards in the folder: made an empty one (Main, {Prefix(name)}-) in {ProjectData.FolderName}/tasks in the repo, which git ignores.");
        }
        else
        {
            var tasks = Path.Combine(dataFolder, "projects", id, "tasks");
            NewBoard(files, Path.Combine(tasks, "Main"), Prefix(name));
            p.Boards = Fwd(tasks);
            found.Add($"No boards in the folder: made an empty one (Main, {Prefix(name)}-) in Darg's own data, not in your repo.");
        }

        var vaultCode = others.Select(o => o.Docs).OfType<string>().Select(d => Path.GetDirectoryName(Path.GetFullPath(d)))
            .OfType<string>().Distinct(StringComparer.OrdinalIgnoreCase).FirstOrDefault(files.DirectoryExists);
        var inVault = vaultCode is null ? null : SafeDirs(files, vaultCode).FirstOrDefault(d =>
            Path.GetFileName(d).Equals(Path.GetFileName(root), StringComparison.OrdinalIgnoreCase) ||
            Slug(Path.GetFileName(d)) == Slug(name));
        var local = p.Repos.Select(Path.GetFullPath).Append(root)
            .SelectMany(r => new[] { "docs", "Docs", "doc", "documentation" }.Select(d => Path.Combine(r, d)))
            .FirstOrDefault(files.DirectoryExists);
        if (local is not null) { p.Docs = Fwd(local); found.Add($"Docs: {p.Docs}"); }
        else if (inVault is not null) { p.Docs = Fwd(inVault); found.Add($"Docs in the vault: {p.Docs}"); }
        else found.Add("No docs folder found; set one if the project has docs.");

        if (file is not null) return new(p, found);

        foreach (var r in p.Repos)
            if (GitHub.RepoOf(r, hub) is { } gh && ghAccounts.FirstOrDefault(a => a.Equals(gh.Owner, StringComparison.OrdinalIgnoreCase)) is { } acct)
            { p.GitHub = acct; found.Add($"GitHub as {acct}"); break; }

        if (p.Repos.Count > 0) p.Commands.Add(new SavedCommand { Name = "Git", Command = "git status" });
        return new(p, found);
    }

    public static (ProjectFile? File, string? Holder, string? Error) SharedIn(IFileStore files, string root)
    {
        root = Path.GetFullPath(root).TrimEnd('\\', '/');
        foreach (var repo in (Repo.IsGit(root) ? [root] : Array.Empty<string>()).Concat(SafeDirs(files, root).Where(Repo.IsGit)))
        {
            var read = ProjectFile.Read(ProjectFile.PathIn(Path.Combine(repo, ProjectData.FolderName)), files);
            if (read.File is { } f) return (f, repo, null);
            if (read.Error is { } e) return (null, null, e);
        }
        return (null, null, null);
    }

    static void MatchRepos(IFileStore files, ProjectConfig p, ProjectFile file, string holder, string root, List<string> found)
    {
        holder = Path.GetFullPath(holder).TrimEnd('\\', '/');
        var near = new List<string> { holder };
        if (Repo.IsGit(root)) near.Add(root);
        near.AddRange(SafeDirs(files, root).Where(Repo.IsGit));
        if (Path.GetDirectoryName(holder) is { } parent) near.AddRange(SafeDirs(files, parent).Where(Repo.IsGit));
        var candidates = near.Select(d => Path.GetFullPath(d).TrimEnd('\\', '/')).Distinct(StringComparer.OrdinalIgnoreCase).ToList();
        var remotes = candidates.ToDictionary(c => c, c => RemoteKey(ProjectData.RemoteOf(c)), StringComparer.OrdinalIgnoreCase);

        bool IsHolder(ProjectRepo r) =>
            string.Equals(r.Folder, Path.GetFileName(holder), StringComparison.OrdinalIgnoreCase)
            || (RemoteKey(r.Remote) is { } key && key == remotes[holder]);
        var holderEntry = file.Repos.FirstOrDefault(IsHolder);
        var used = new HashSet<string>(StringComparer.OrdinalIgnoreCase) { holder };
        p.Repos.Add(Fwd(holder));
        found.Add($"Repo: {Fwd(holder)}");
        var missing = new List<string>();
        foreach (var r in file.Repos)
        {
            if (ReferenceEquals(r, holderEntry)) continue;
            var key = RemoteKey(r.Remote);
            var byName = candidates.FirstOrDefault(c => !used.Contains(c) && string.Equals(Path.GetFileName(c), r.Folder, StringComparison.OrdinalIgnoreCase));
            var byRemote = byName is null && key is not null ? candidates.FirstOrDefault(c => !used.Contains(c) && remotes[c] == key) : null;
            if ((byName ?? byRemote) is { } match)
            {
                used.Add(match);
                p.Repos.Add(Fwd(match));
                found.Add(byName is not null ? $"Repo {r.Folder}: {Fwd(match)}" : $"Repo {r.Folder}: {Fwd(match)} (found by its remote)");
            }
            else missing.Add(r.Remote is { Length: > 0 } url ? $"{r.Folder} ({url})" : r.Folder);
        }
        if (missing.Count > 0)
            found.Add($"Not on this machine: {string.Join(", ", missing)}. Clone {(missing.Count == 1 ? "it" : "them")} and add {(missing.Count == 1 ? "its folder" : "their folders")} to Repos.");
    }

    internal static string? RemoteKey(string? url)
    {
        if (string.IsNullOrWhiteSpace(url)) return null;
        if (GitHub.ParseRemote(url) is { } gh) return $"github.com/{gh.Owner}/{gh.Name}".ToLowerInvariant();
        var u = Regex.Replace(url.Trim().Replace('\\', '/').TrimEnd('/'), @"\.git$", "", RegexOptions.IgnoreCase);
        u = Regex.Replace(u, @"^[a-z][a-z0-9+.-]*://", "", RegexOptions.IgnoreCase);
        u = Regex.Replace(u, @"^[^@/]+@", "");
        u = Regex.Replace(u, @"^([^/:]{2,}):(?!\d+/)", "$1/");
        return u.ToLowerInvariant();
    }

    static string Said(ProjectFile file, ProjectConfig? here = null) =>
        $"{(file.Name.Length > 0 ? file.Name : here?.Name ?? file.Id)} (id {file.Id})";

    static string FromFileText(ProjectFile f)
    {
        static string Count(int n, string one) => n == 1 ? $"1 {one}" : $"{n} {one}s";
        var parts = new List<string>
        {
            f.Id.Length > 0 ? Said(f) : $"{(f.Name.Length > 0 ? f.Name : "a project")} with no id (one made from its name)",
            Count(f.Commands.Count, "command"),
            Count(f.Commits.Count, "commit rule"),
        };
        if (f.Preview is not null) parts.Add("a preview");
        if (f.GitHub is { Length: > 0 } gh) parts.Add($"GitHub as {gh}");
        parts.Add(f.Features.Count > 0 ? $"features: {string.Join(", ", f.Features)}" : "every feature");
        return $"Read {ProjectData.FolderName}/{ProjectFile.FileName}: {string.Join(", ", parts)}.";
    }

    static string? FindBoards(IFileStore files, string root)
    {
        bool HasBoards(string d) => SafeDirs(files, d).Any(b => files.Exists(Path.Combine(b, "board.json")));
        if (HasBoards(root)) return root;
        foreach (var d in SafeDirs(files, root))
        {
            if (Path.GetFileName(d).StartsWith('.') && !IsDargFolder(d)) continue;
            if (HasBoards(d)) return d;
            foreach (var dd in SafeDirs(files, d)) if (HasBoards(dd)) return dd;
        }
        return null;
    }

    public static void NewBoard(IFileStore files, string folder, string prefix)
    {
        if (files.Exists(Path.Combine(folder, "board.json"))) return;
        files.CreateDirectory(Path.Combine(folder, "items"));
        var json = new JsonObject
        {
            ["columns"] = new JsonArray(
                new JsonObject { ["id"] = "c1", ["name"] = "To Do" },
                new JsonObject { ["id"] = "c2", ["name"] = "In Progress" },
                new JsonObject { ["id"] = "c3", ["name"] = "Done" }),
            ["prefix"] = prefix, ["version"] = 1, ["nextId"] = 1, ["order"] = new JsonObject { ["backlog"] = new JsonArray() },
        };
        files.WriteAllText(Path.Combine(folder, "board.json"), json.ToJsonString(new JsonSerializerOptions { WriteIndented = true }) + "\n");
    }

    static bool IsDargFolder(string d) => Path.GetFileName(d) is ".darg" or ".workbench";

    static IEnumerable<string> SafeDirs(IFileStore files, string d)
    {
        try { return files.Folders(d).Where(x => !Path.GetFileName(x).StartsWith('.') || IsDargFolder(x)).ToList(); }
        catch (Exception) { return []; }
    }

    static string Fwd(string p) => p.Replace('\\', '/');

    public static string Pretty(string folder)
    {
        if (folder.Any(char.IsUpper) && !folder.Contains('_') && !folder.Contains('-')) return folder;
        var words = Regex.Split(folder, @"[-_ ]+").Where(w => w.Length > 0);
        return string.Join(' ', words.Select(w => char.ToUpperInvariant(w[0]) + w[1..]));
    }

    public static string Slug(string name)
    {
        var s = Regex.Replace(name.ToLowerInvariant(), "[^a-z0-9]+", "-").Trim('-');
        return s.Length > 0 ? s : "project";
    }

    public static string Prefix(string name)
    {
        var caps = new string(name.Where(char.IsUpper).ToArray());
        if (caps.Length >= 2) return caps.Length > 4 ? caps[..4] : caps;
        var letters = new string(name.Where(char.IsLetterOrDigit).ToArray()).ToUpperInvariant();
        return letters.Length >= 3 ? letters[..3] : letters.Length > 0 ? letters : "T";
    }
}
