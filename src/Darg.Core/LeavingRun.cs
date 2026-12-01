namespace Darg.Core;

/// <summary>A card agent's work as the leaving check reads it: the repo the agent works in (its main checkout) and its
/// card's branch (<see cref="CardBranch.Of"/>).</summary>
public sealed record LeavingCardWork(string Repo, string Branch);

/// <summary>Reading a real project for the leaving check (LEA-0007's API command): <see cref="Read"/> gathers its
/// <see cref="LeavingState"/> with git, for <see cref="LeavingCheck.Check"/> or the push step (<see cref="LeavingCheck.Push"/>).
/// Runs git, so off the UI thread. <c>.darg</c> isn't read here yet (LEA-0003).</summary>
public static class LeavingRun
{
    /// <summary>The project's state: every repo of it on this machine, in order, with its commit rule and the card
    /// branches of <paramref name="cardWork"/> in it, plus the agents given.</summary>
    public static LeavingState Read(ProjectConfig project, IReadOnlyList<LeavingAgent>? agents = null,
        IEnumerable<LeavingCardWork>? cardWork = null, string? otherMachine = null)
    {
        var work = (cardWork ?? []).ToList();
        var repos = project.ExistingRepos().Where(Repo.IsGit)
            .Select(path => LeavingRepo.Read(path, LeavingCheck.RuleFor(project, path),
                work.Where(w => Same(w.Repo, path)).Select(w => w.Branch)))
            .ToList();
        return new LeavingState(project.Id, repos, agents, null, otherMachine);
    }

    static bool Same(string a, string b) =>
        string.Equals(Path.GetFullPath(a).TrimEnd('\\', '/'), Path.GetFullPath(b).TrimEnd('\\', '/'),
            OperatingSystem.IsWindows() ? StringComparison.OrdinalIgnoreCase : StringComparison.Ordinal);
}
