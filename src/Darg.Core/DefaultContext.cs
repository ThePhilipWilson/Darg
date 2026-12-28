using System.Globalization;
using System.Text;

namespace Darg.Core.Agents;

public static class DefaultContext
{
    const string AgentPlaceholder = "<agent id>";

    public static string Build(ProjectConfig project, string folder, IFileStore files, string userHome, string instanceFolder, McpServers.Sources mcpSources)
    {
        var artifactsDir = ArtifactStore.Folder(project.Id.Length > 0 ? project.Id : "default", instanceFolder)
            .Replace('\\', '/') + "/" + AgentPlaceholder;
        var sb = new StringBuilder();
        sb.AppendLine(CultureInfo.InvariantCulture, $"# Default Claude context: {project.Name}");
        sb.AppendLine();
        sb.AppendLine(CultureInfo.InvariantCulture, $"Every new agent in this project starts in `{folder}`, with these added by Darg:");
        sb.AppendLine();
        sb.AppendLine("## Command-line arguments");
        sb.AppendLine();
        sb.AppendLine(CultureInfo.InvariantCulture, $"- `--add-dir {artifactsDir}`: the agent's own artifacts folder, so it can write pages there.");
        foreach (var r in project.OtherRepos(folder, files))
            sb.AppendLine(CultureInfo.InvariantCulture, $"- `--add-dir {r}`: the project's {ProjectConfig.RepoName(r)} repo, so it can work there too.");
        var mistakes = MistakeLog.PathFor(project.Id, instanceFolder).Replace('\\', '/');
        sb.AppendLine(CultureInfo.InvariantCulture, $"- `--add-dir {Path.GetDirectoryName(mistakes)!.Replace('\\', '/')}`: the project's mistake log folder, so it can append to the log.");
        sb.AppendLine(CultureInfo.InvariantCulture, $"- `--add-dir {ReportStore.FolderFor(project.Id, instanceFolder).Replace('\\', '/')}`: the project's reports folder, where a card agent files its report when it finishes.");
        Dictionary<string, System.Text.Json.Nodes.JsonObject> mcp;
        try { mcp = McpServers.Chosen(project, mcpSources); } catch (Exception) { mcp = []; }
        sb.AppendLine(mcp.Count == 0
            ? "- `--strict-mcp-config`: no MCP servers (none is ticked on the Context page; the person's, plugins' and the repo's .mcp.json are left out)."
            : $"- `--strict-mcp-config --mcp-config {McpServers.FileFor(project.Id, instanceFolder).Replace('\\', '/')}`: only the MCP servers ticked on the Context page ({string.Join(", ", mcp.Keys)}).");
        sb.AppendLine("- `--append-system-prompt`, with this text:");
        sb.AppendLine();
        sb.AppendLine("```text");
        sb.AppendLine(ArtifactStore.Briefing(artifactsDir) + " " + MistakeLog.Briefing(mistakes) + " " + Decisions.Briefing);
        sb.AppendLine("```");
        sb.AppendLine();
        sb.AppendLine("## CLAUDE.md files Claude Code loads");
        sb.AppendLine();
        sb.AppendLine("Read from disk when a session starts, the user's first, then from the root down to the working folder.");
        sb.AppendLine();
        var found = ClaudeFiles(folder, files, userHome);
        if (found.Count == 0) sb.AppendLine("None found.");
        foreach (var file in found)
        {
            var lines = files.ReadAllLines(file).Length;
            sb.AppendLine(CultureInfo.InvariantCulture, $"- `{file}` ({lines} lines)");
        }
        return sb.ToString();
    }

    public static List<string> ClaudeFiles(string folder, IFileStore files, string userHome)
    {
        var found = new List<string>();
        var home = userHome;
        var user = Path.Combine(home, ".claude", "CLAUDE.md");
        if (files.Exists(user)) found.Add(user);

        var chain = new List<string>();
        for (var dir = Path.GetFullPath(folder); dir is not null; dir = Path.GetDirectoryName(dir))
            chain.Insert(0, dir);
        foreach (var dir in chain)
        {
            foreach (var candidate in new[] { Path.Combine(dir, "CLAUDE.md"), Path.Combine(dir, "CLAUDE.local.md"), Path.Combine(dir, ".claude", "CLAUDE.md") })
            {
                if (files.Exists(candidate) && !found.Contains(candidate, StringComparer.OrdinalIgnoreCase)) found.Add(candidate);
            }
        }
        return found;
    }

    public static string Write(ProjectConfig project, string folder, IFileStore files, string instanceFolder, string userHome, McpServers.Sources mcpSources)
    {
        var dir = instanceFolder;
        var path = Path.Combine(dir, "default-context.md");
        files.WriteAllText(path, Build(project, folder, files, userHome, instanceFolder, mcpSources));
        return path;
    }
}
