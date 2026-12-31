namespace Darg.Core.Agents;

public static class QaWorktrees
{
    public const string Folder = ".claude/worktrees/qa";

    public static string FolderFor(string repo, string agentId) =>
        Path.GetFullPath(Path.Combine(repo, Folder, agentId)).Replace('\\', '/');

    public static string Rule(string folder) =>
        $"If you need a git worktree, make every one inside {folder}/ and nowhere else (for example `git worktree add {folder}/check HEAD`), " +
        "not in .shots, your home folder or beside the repo, and never make a copy of the repo or a build of it there (each is about 1.5 GB and nothing removes it; " +
        ".shots is only for small scratch output such as screenshots, logs and throwaway instances): Darg removes that folder's worktrees when you finish, but only ones with nothing uncommitted " +
        "and whose commits are on a branch (anything else stays, and is named to me), so commit or push whatever you want kept.";

    public sealed record Outcome(IReadOnlyList<string> Removed, IReadOnlyList<string> Kept)
    {
        public static readonly Outcome None = new([], []);
    }

    public static Outcome Clear(IFileStore files, string repo, string agentId)
    {
        if (!Repo.IsGit(repo)) return Outcome.None;
        var folder = FolderFor(repo, agentId);
        if (!files.DirectoryExists(folder)) return Outcome.None;
        var removed = new List<string>();
        var kept = new List<string>();
        foreach (var tree in Trees(repo, folder))
        {
            var why = Unsafe(tree);
            if (why is not null) { kept.Add($"QA worktree {Path.GetFileName(tree)} stays in {folder}: {why}."); continue; }
            if (AgentWorktrees.Held(files, tree)) { kept.Add($"QA worktree {Path.GetFileName(tree)} stays in {folder} for now: a program has a file open in it."); continue; }
            var gone = CardTravel.Git(repo, AgentWorktrees.RemoveWait, "-c", "core.longpaths=true", "worktree", "remove", tree);
            if (gone.Code == 0 || !files.DirectoryExists(tree)) removed.Add(tree);
            else kept.Add($"QA worktree {Path.GetFileName(tree)} stays in {folder}: {FirstLine(gone.Output)}");
            AgentWorktrees.ForgetGone(files, repo, tree);
        }
        try { if (kept.Count == 0 && files.DirectoryExists(folder)) files.DeleteTree(folder); }
        catch (IOException) { } catch (UnauthorizedAccessException) { }
        return new(removed, kept);
    }

    static List<string> Trees(string repo, string folder)
    {
        var list = new List<string>();
        foreach (var line in CardTravel.Git(repo, "worktree", "list", "--porcelain").Output.Split('\n'))
        {
            if (!line.StartsWith("worktree ", StringComparison.Ordinal)) continue;
            var path = line[9..].Trim().Replace('\\', '/');
            if (path.Equals(folder, StringComparison.OrdinalIgnoreCase) || path.StartsWith(folder + "/", StringComparison.OrdinalIgnoreCase))
                list.Add(path);
        }
        return list;
    }

    static string? Unsafe(string tree)
    {
        if (!Repo.IsGit(tree)) return null;
        var changed = Repo.Status(tree, GitRunner.Default.Git).Changed.Count;
        if (changed > 0) return $"{changed} uncommitted {(changed == 1 ? "change" : "changes")}";
        var held = CardTravel.Git(tree, "for-each-ref", "--contains", "HEAD", "--count=1", "--format=%(refname)", "refs/heads", "refs/remotes");
        return held.Code == 0 && held.Output.Trim().Length > 0 ? null : "its commits are on no branch";
    }

    static string FirstLine(string s) => s.Split('\n', StringSplitOptions.RemoveEmptyEntries).FirstOrDefault()?.Trim() ?? "";
}
