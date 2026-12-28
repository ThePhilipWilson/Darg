using System.Globalization;
namespace Darg.Core.Projects;

public static class ProjectHome
{
    static readonly string[] Names = ["README.md", "Readme.md", "readme.md", "README.markdown", "README.txt", "README"];

    public static string? Readme(ProjectConfig project, IFileStore files)
    {
        foreach (var repo in project.ExistingRepos(files))
            if (In(repo, files) is { } r) return r;
        if (project.Docs is { Length: > 0 } docs && files.DirectoryExists(docs))
            return In(docs, files) ?? (files.Exists(Path.Combine(docs, "index.md")) ? Path.Combine(docs, "index.md") : null);
        return null;
    }

    public static string? In(string folder, IFileStore files)
    {
        try
        {
            var listed = files.Files(folder);
            foreach (var name in Names)
                if (listed.FirstOrDefault(f => Path.GetFileName(f).Equals(name, StringComparison.OrdinalIgnoreCase)) is { } hit) return hit;
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException) { }
        return null;
    }

    public static string Ago(DateTimeOffset when, DateTimeOffset now)
    {
        var d = now - when;
        if (d < TimeSpan.FromMinutes(1)) return "just now";
        if (d < TimeSpan.FromHours(1)) return $"{(int)d.TotalMinutes} min ago";
        if (d < TimeSpan.FromHours(24) && when.LocalDateTime.Date == now.LocalDateTime.Date) return $"{(int)d.TotalHours} h ago";
        var days = (now.LocalDateTime.Date - when.LocalDateTime.Date).Days;
        if (days <= 1) return "yesterday";
        if (days < 7) return $"{days} days ago";
        return when.LocalDateTime.ToString(when.Year == now.Year ? "d MMM" : "d MMM yyyy", CultureInfo.CurrentCulture);
    }
}
