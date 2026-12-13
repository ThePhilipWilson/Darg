namespace Darg.Core.Projects;

/// <summary>Where Setup clones a repo that isn't on this machine (PER-0004; the plan's clone-location Question, Philip,
/// 2026-11-24): beside the project's other repos when any is here, else in a clone folder set once per machine, asked for at
/// the first such clone and kept in <c>clone-root</c> in the instance folder (never <c>synced/</c>: paths differ by machine).
/// Nothing here clones; <see cref="GitHub.Clone"/> does.</summary>
public static class CloneLocation
{
    public const string FileName = "clone-root";

    public static string FilePath(string? instance = null) => Path.Combine(instance ?? InstanceConfig.Folder(), FileName);

    /// <summary>The clone folder set on this machine; null when none is, or the folder it names is gone.</summary>
    public static string? Root(string? instance = null, IFileStore? files = null)
    {
        files ??= DiskFileStore.Instance;
        try
        {
            var path = FilePath(instance);
            return files.Exists(path) && files.ReadAllText(path).Trim() is { Length: > 0 } folder && files.DirectoryExists(folder) ? folder : null;
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException) { return null; }
    }

    public static void SaveRoot(string folder, string? instance = null, IFileStore? files = null)
    {
        files ??= DiskFileStore.Instance;
        try
        {
            files.WriteAllText(FilePath(instance), folder.Trim().Replace('\\', '/'));
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException) { } // asked again next time
    }

    /// <summary>The folder holding the first of <paramref name="repos"/> that is here; null when none is.</summary>
    public static string? Beside(IEnumerable<string> repos, IFileStore? files = null) =>
        repos.FirstOrDefault((files ?? DiskFileStore.Instance).DirectoryExists) is { } first ? Path.GetDirectoryName(Path.GetFullPath(first).TrimEnd('\\', '/')) : null;

    /// <summary>Where to clone with no repo of the project here and no clone folder set: the folder this machine's repos
    /// of the same GitHub owner already sit in (<c>D:\GitHub\ThePhilipWilson</c>), as the first clone's suggestion; null when
    /// there are none.</summary>
    public static string? Suggest(InstanceConfig config, string? owner)
    {
        if (string.IsNullOrEmpty(owner)) return null;
        foreach (var repo in config.Projects.SelectMany(p => p.ExistingRepos()))
            if (GitHub.ParseRemote(ProjectData.RemoteOf(repo) ?? "") is { } r && r.Owner.Equals(owner, StringComparison.OrdinalIgnoreCase))
                return Beside([repo]);
        return null;
    }

    /// <summary>The folder a clone of <paramref name="repoName"/> goes in: a folder of its name in <paramref name="parent"/>.</summary>
    public static string Target(string parent, string repoName) => Path.Combine(parent, repoName);
}
