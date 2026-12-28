namespace Darg.Core.Projects;

public static class CloneLocation
{
    public const string FileName = "clone-root";

    public static string FilePath(string instance) => Path.Combine(instance, FileName);

    public static string? Root(IFileStore files, string instance)
    {
        try
        {
            var path = FilePath(instance);
            return files.Exists(path) && files.ReadAllText(path).Trim() is { Length: > 0 } folder && files.DirectoryExists(folder) ? folder : null;
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException) { return null; }
    }

    public static void SaveRoot(string folder, IFileStore files, string instance)
    {
        try
        {
            files.WriteAllText(FilePath(instance), folder.Trim().Replace('\\', '/'));
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException) { }
    }

    public static string? Beside(IEnumerable<string> repos, IFileStore files) =>
        repos.FirstOrDefault(files.DirectoryExists) is { } first ? Path.GetDirectoryName(Path.GetFullPath(first).TrimEnd('\\', '/')) : null;

    public static string? Suggest(InstanceConfig config, string? owner, IFileStore files)
    {
        if (string.IsNullOrEmpty(owner)) return null;
        foreach (var repo in config.Projects.SelectMany(p => p.ExistingRepos(files)))
            if (GitHub.ParseRemote(ProjectData.RemoteOf(repo) ?? "") is { } r && r.Owner.Equals(owner, StringComparison.OrdinalIgnoreCase))
                return Beside([repo], files);
        return null;
    }

    public static string Target(string parent, string repoName) => Path.Combine(parent, repoName);
}
