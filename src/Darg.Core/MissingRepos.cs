namespace Darg.Core.Projects;

public sealed record MissingRepo(string Folder, string? Remote, string? Path = null)
{
    public string Text => Remote is { Length: > 0 } r ? $"{Folder} ({r})" : Folder;
}

public static class MissingRepos
{
    public static ProjectFile? FileOf(ProjectConfig p, IFileStore files) =>
        ProjectData.SettingsFile(p, files) is { } path && ProjectFile.Read(path, files).File is { } f
        && (f.Id.Length == 0 || p.Id.Length == 0 || string.Equals(f.Id, p.Id, StringComparison.OrdinalIgnoreCase)) ? f : null;

    public static List<MissingRepo> Of(ProjectConfig p, IFileStore files, ProjectFile? file = null)
    {
        file ??= FileOf(p, files);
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

    public static string Target(string picked, MissingRepo m) => Path.Combine(picked, m.Folder);

    public static string Say(IReadOnlyList<MissingRepo> missing) => missing.Count == 0 ? "" :
        $"Not on this machine: {string.Join(", ", missing.Select(m => m.Text))}. Clone {(missing.Count == 1 ? "it" : "them")} from Setup.";

    static bool SameName(string path, string folder) =>
        string.Equals(ProjectConfig.RepoName(path), folder, StringComparison.OrdinalIgnoreCase);
}
