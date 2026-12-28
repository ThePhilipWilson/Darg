using System.Text.RegularExpressions;

namespace Darg.Core.Agents;

public sealed record ContextItem(string Group, string Name, string Path, string? Text = null);

public static class ContextFiles
{
    public const string InstructionsGroup = "Instructions";
    public const string MemoryGroup = "Memory";
    public const string DargGroup = "Added by Darg";

    public static string MemoryFolder(string folder, string userHome)
    {
        var home = userHome;
        var key = Regex.Replace(Path.GetFullPath(folder).TrimEnd('\\', '/'), "[^A-Za-z0-9]", "-");
        return Path.Combine(home, ".claude", "projects", key, "memory");
    }

    public static List<ContextItem> List(ProjectConfig project, IFileStore files, string userHome, string instanceFolder, McpServers.Sources mcpSources)
    {
        var items = new List<ContextItem>();
        var folder = project.WorkingFolder(userHome, files);
        var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        foreach (var f in DefaultContext.ClaudeFiles(folder, files, userHome))
            if (seen.Add(f)) items.Add(new ContextItem(InstructionsGroup, Label(f, userHome), f));
        foreach (var repo in project.ExistingRepos(files).Where(r => !string.Equals(Path.GetFullPath(r), Path.GetFullPath(folder), StringComparison.OrdinalIgnoreCase)))
            foreach (var f in DefaultContext.ClaudeFiles(repo, files, userHome))
                if (seen.Add(f)) items.Add(new ContextItem(InstructionsGroup, Label(f, userHome), f));

        var memory = MemoryFolder(folder, userHome);
        if (files.DirectoryExists(memory))
            foreach (var f in files.Files(memory, "*.md").OrderBy(f => !Path.GetFileName(f).Equals("MEMORY.md", StringComparison.OrdinalIgnoreCase)).ThenBy(f => f, StringComparer.OrdinalIgnoreCase))
                items.Add(new ContextItem(MemoryGroup, Path.GetFileName(f), f));

        items.Add(new ContextItem(DargGroup, "Default context", "", DefaultContext.Build(project, folder, files, userHome, instanceFolder, mcpSources)));
        return items;
    }

    static string Label(string file, string userHome)
    {
        var claude = Path.Combine(userHome, ".claude");
        if (file.StartsWith(claude, StringComparison.OrdinalIgnoreCase)) return "User: " + Path.GetFileName(file);
        var dir = Path.GetDirectoryName(file)!;
        if (Path.GetFileName(dir) == ".claude") dir = Path.GetDirectoryName(dir)!;
        var name = Path.GetFileName(dir.TrimEnd('\\', '/'));
        return (name.Length > 0 ? name : dir) + ": " + Path.GetFileName(file);
    }

    public static string Read(ContextItem item, IFileStore files)
    {
        if (item.Text is not null) return item.Text;
        try { return files.ReadAllText(item.Path); }
        catch (Exception e) { return $"Can't read {item.Path}: {e.Message}"; }
    }
}
