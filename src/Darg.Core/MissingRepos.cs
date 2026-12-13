namespace Darg.Core.Projects;

/// <summary>A repo of a project that isn't on this machine (PRO-0008): its folder's name, the remote it can be cloned from
/// (null when nothing says), and the path instance.json gives it here, when it lists one that isn't there.</summary>
public sealed record MissingRepo(string Folder, string? Remote, string? Path = null)
{
    /// <summary>"Workspace (https://github.com/…)", or the name alone with no remote.</summary>
    public string Text => Remote is { Length: > 0 } r ? $"{Folder} ({r})" : Folder;
}

/// <summary>Which of a project's repos aren't on this machine, and where a clone of one goes in its list (PRO-0008; plan
/// <c>docs/design/project-settings-in-the-repo.md</c>). Two places name a project's repos: instance.json's paths (one that
/// isn't there is missing) and project.json's list of folder names and remotes (one with no repo here by that folder name
/// or remote is missing). Nothing here clones; <see cref="Repo.Clone"/> does.</summary>
public static class MissingRepos
{
    /// <summary>The project's project.json, read from its first repo here; null when there is none or it won't read.</summary>
    public static ProjectFile? FileOf(ProjectConfig p) =>
        ProjectData.SettingsFile(p) is { } path && ProjectFile.Read(path).File is { } f
        && (f.Id.Length == 0 || p.Id.Length == 0 || string.Equals(f.Id, p.Id, StringComparison.OrdinalIgnoreCase)) ? f : null;

    /// <summary>The project's repos not on this machine, in the order the file lists them, then instance.json's paths the
    /// file doesn't name. <paramref name="file"/> is its project.json (<see cref="FileOf"/> when not given).</summary>
    public static List<MissingRepo> Of(ProjectConfig p, ProjectFile? file = null, IFileStore? files = null)
    {
        files ??= DiskFileStore.Instance;
        file ??= FileOf(p);
        var listed = p.Repos.Where(r => !string.IsNullOrWhiteSpace(r)).ToList();
        var here = listed.Where(files.DirectoryExists).Select(r => Path.GetFullPath(r).TrimEnd('\\', '/')).ToList();
        var hereRemotes = here.Select(r => ProjectDetect.RemoteKey(ProjectData.RemoteOf(r))).Where(k => k is not null).ToHashSet();
        var gone = listed.Where(r => !files.DirectoryExists(r)).ToList();
        var missing = new List<MissingRepo>();
        foreach (var r in file?.Repos ?? [])
        {
            if (r.Folder.Length == 0) continue;
            if (here.Any(h => SameName(h, r.Folder))) continue;
            if (ProjectDetect.RemoteKey(r.Remote) is { } key && hereRemotes.Contains(key)) continue;
            var path = gone.FirstOrDefault(g => SameName(g, r.Folder));
            if (path is not null) gone.Remove(path);
            missing.Add(new MissingRepo(r.Folder, r.Remote is { Length: > 0 } ? r.Remote : null, path));
        }
        missing.AddRange(gone.Select(g => new MissingRepo(ProjectConfig.RepoName(g), null, g)));
        return missing;
    }

    /// <summary>The project's repo paths with <paramref name="cloned"/> in place of <paramref name="m"/>: over the path
    /// instance.json gave it, else before the first repo here that the file lists after it, else at the end.</summary>
    public static List<string> Placed(ProjectConfig p, ProjectFile? file, MissingRepo m, string cloned)
    {
        cloned = cloned.Replace('\\', '/');
        var repos = p.Repos.Where(r => !string.IsNullOrWhiteSpace(r)).ToList();
        if (m.Path is not null && repos.FindIndex(r => r == m.Path) is var at and >= 0) { repos[at] = cloned; return repos; }
        var order = file?.Repos.Select(r => r.Folder).ToList() ?? [];
        var mine = order.FindIndex(f => string.Equals(f, m.Folder, StringComparison.OrdinalIgnoreCase));
        var before = mine < 0 ? -1 : repos.FindIndex(r =>
            order.FindIndex(f => SameName(r, f)) is var i && i > mine);
        if (before < 0) repos.Add(cloned); else repos.Insert(before, cloned);
        return repos;
    }

    /// <summary>Where a clone of <paramref name="m"/> goes in the folder picked: a folder of its name there.</summary>
    public static string Target(string picked, MissingRepo m) => Path.Combine(picked, m.Folder);

    /// <summary>What a section says while some are missing: "Not on this machine: Workspace (url). Clone it in Setup."</summary>
    public static string Say(IReadOnlyList<MissingRepo> missing) => missing.Count == 0 ? "" :
        $"Not on this machine: {string.Join(", ", missing.Select(m => m.Text))}. Clone {(missing.Count == 1 ? "it" : "them")} from Setup.";

    static bool SameName(string path, string folder) =>
        string.Equals(ProjectConfig.RepoName(path), folder, StringComparison.OrdinalIgnoreCase);
}
