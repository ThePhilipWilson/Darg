namespace Darg.Core.Git;

public sealed record LeavingCardWork(string Repo, string Branch);

public static class LeavingRun
{
    public static LeavingState Read(ProjectConfig project, IFileStore files, IReadOnlyList<LeavingAgent>? agents = null,
        IEnumerable<LeavingCardWork>? cardWork = null, string? otherMachine = null)
    {
        var work = (cardWork ?? []).ToList();
        var repos = project.ExistingRepos(files).Where(Repo.IsGit)
            .Select(path => LeavingRepo.Read(path, LeavingCheck.RuleFor(project, path), GitRunner.Default.Git,
                work.Where(w => Same(w.Repo, path)).Select(w => w.Branch)))
            .ToList();
        var darg = project.ExistingRepos(files).FirstOrDefault() is { } first ? LeavingDarg.Read(Path.Combine(first, ProjectData.FolderName)) : null;
        return new LeavingState(project.Id, repos, agents, darg, otherMachine);
    }

    static bool Same(string a, string b) =>
        string.Equals(Path.GetFullPath(a).TrimEnd('\\', '/'), Path.GetFullPath(b).TrimEnd('\\', '/'),
            OperatingSystem.IsWindows() ? StringComparison.OrdinalIgnoreCase : StringComparison.Ordinal);
}
