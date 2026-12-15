namespace Darg.Core.Git;

/// <summary>A card agent's work as the leaving check reads it: the repo the agent works in (its main checkout) and its
/// card's branch (<see cref="CardBranch.Of"/>).</summary>
public sealed record LeavingCardWork(string Repo, string Branch);

/// <summary>Reading a real project for the leaving check (LEA-0007's API command): <see cref="Read"/> gathers its
/// <see cref="LeavingState"/> with git, for <see cref="LeavingCheck.Check"/> or the push step (<see cref="LeavingCheck.Push"/>).
/// Runs git, so off the UI thread.</summary>
public static class LeavingRun
{
    /// <summary>The project's state: every repo of it on this machine, in order, with its commit rule and the card
    /// branches of <paramref name="cardWork"/> in it, the agents given, and the <c>.darg</c> in its first repo (none for a
    /// project with no repo here, whose working files stay in the instance's data).</summary>
    public static LeavingState Read(ProjectConfig project, IReadOnlyList<LeavingAgent>? agents = null,
        IEnumerable<LeavingCardWork>? cardWork = null, string? otherMachine = null)
    {
        var work = (cardWork ?? []).ToList();
        var repos = project.ExistingRepos().Where(Repo.IsGit)
            .Select(path => LeavingRepo.Read(path, LeavingCheck.RuleFor(project, path), GitRunner.Default.Git,
                work.Where(w => Same(w.Repo, path)).Select(w => w.Branch)))
            .ToList();
        var darg = project.ExistingRepos().FirstOrDefault() is { } first ? LeavingDarg.Read(Path.Combine(first, ProjectData.FolderName)) : null;
        return new LeavingState(project.Id, repos, agents, darg, otherMachine);
    }

    static bool Same(string a, string b) =>
        string.Equals(Path.GetFullPath(a).TrimEnd('\\', '/'), Path.GetFullPath(b).TrimEnd('\\', '/'),
            OperatingSystem.IsWindows() ? StringComparison.OrdinalIgnoreCase : StringComparison.Ordinal);
}
