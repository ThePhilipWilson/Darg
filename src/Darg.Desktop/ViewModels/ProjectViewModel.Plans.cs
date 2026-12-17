using Darg.Core;

namespace Darg.Desktop.ViewModels;

public partial class ProjectViewModel
{
    public (AgentViewModel Agent, string File) StartPlan(string idea, PlanKind kind, string? parent = null, bool show = true)
    {
        if (Agents is null) throw new InvalidOperationException($"{Name} doesn't use agents.");
        if (Design is null) throw new InvalidOperationException($"{Name} has no docs folder for its plans to go in.");
        idea = idea.Trim();
        if (idea.Length == 0) throw new InvalidOperationException("Say in a line what the plan is for.");
        Directory.CreateDirectory(Design.Folder);
        var file = Planner.FileFor(Design.Folder, idea, Files, Agents.PlanFiles);
        var plans = Directory.EnumerateFiles(Design.Folder, "*.md").OrderBy(f => f, StringComparer.OrdinalIgnoreCase).ToList();
        var prompt = Planner.Prompt(Name, idea, kind, file, Config.Docs, Config.Boards, plans, PlanCommits(), parent);
        var agent = Agents.StartPlanner(prompt, file, $"Plan: {ChatTitle.Guess(idea)}", idea, PlanDirs());
        if (show) Design.Drafting(agent, file);
        return (agent, file);
    }

    AgentViewModel? StartReviser(string file, string message)
    {
        if (Agents is null) return null;
        var prompt = Planner.ReviseFirst(Name, file, PlanCommits()) + Environment.NewLine + message;
        var title = Path.GetFileNameWithoutExtension(file);
        return Agents.StartPlanner(prompt, file, $"Plan: {title}", message, PlanDirs());
    }

    AgentViewModel? AdoptPlanner(string file, string session)
    {
        if (Agents is null) return null;
        var title = Path.GetFileNameWithoutExtension(file);
        try { if (PlanDoc.Load(file, Files) is { Title.Length: > 0 } p) title = p.Title; }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException) { }
        return Agents.AdoptPlanner(file, session, $"Plan: {title}", PlanDirs());
    }

    string? PlanCommits() =>
        Design is not null && Commits.For(Config, Design.Folder) is { } rule ? Commits.Describe(rule, Design.Folder) : null;

    List<string> PlanDirs() =>
        new[] { Design?.Folder, Config.Boards }.OfType<string>().Where(d => d.Length > 0).ToList();
}
