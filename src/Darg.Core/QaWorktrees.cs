namespace Darg.Core.Agents;

/// <summary>QA agents' worktrees (WOR-0277): every QA agent is told to make its worktrees under one folder Darg names,
/// <c>.claude/worktrees/qa/&lt;agent id&gt;</c> in the card's repo (inside <c>.claude/worktrees/</c>, which agents already
/// keep out of git), and when the agent ends Darg removes the ones there that are safe to lose: nothing uncommitted and
/// every commit also on a branch or remote, the check a card's worktree gets before it travels. Any other stays and is named.</summary>
public static class QaWorktrees
{
    /// <summary>The folder QA agents' worktrees go under, relative to the repo, forward slashes.</summary>
    public const string Folder = ".claude/worktrees/qa";

    /// <summary>The folder one QA agent makes its worktrees in, absolute, forward slashes (it goes into a prompt).</summary>
    public static string FolderFor(string repo, string agentId) =>
        Path.GetFullPath(Path.Combine(repo, Folder, agentId)).Replace('\\', '/');

    /// <summary>What the QA prompts say about worktrees. Free of double quotes, angle brackets, ampersands and pipes.</summary>
    public static string Rule(string folder) =>
        $"If you need a git worktree, make every one inside {folder}/ and nowhere else (for example `git worktree add {folder}/check HEAD`), " +
        "not in .shots, your home folder or beside the repo: Darg removes that folder's worktrees when you finish, but only ones with nothing uncommitted " +
        "and whose commits are on a branch (anything else stays, and is named to me), so commit or push whatever you want kept.";

    /// <summary>What <see cref="Clear"/> did: the worktrees removed and a sentence for each one kept.</summary>
    public sealed record Outcome(IReadOnlyList<string> Removed, IReadOnlyList<string> Kept)
    {
        public static readonly Outcome None = new([], []);
    }

    /// <summary>The QA agent <paramref name="agentId"/> ended: remove its safe worktrees under <see cref="FolderFor"/> and
    /// the folder once empty. Blocking git, so off the UI thread.</summary>
    public static Outcome Clear(string repo, string agentId)
    {
        if (!Repo.IsGit(repo)) return Outcome.None;
        var folder = FolderFor(repo, agentId);
        if (!Directory.Exists(folder)) return Outcome.None;
        var removed = new List<string>();
        var kept = new List<string>();
        foreach (var tree in Trees(repo, folder))
        {
            var why = Unsafe(tree);
            if (why is not null) { kept.Add($"QA worktree {Path.GetFileName(tree)} stays in {folder}: {why}."); continue; }
            // WOR-0275: a held file stops git partway, leaving a half-deleted folder git has forgotten; the sweep takes it later
            if (AgentWorktrees.Held(tree)) { kept.Add($"QA worktree {Path.GetFileName(tree)} stays in {folder} for now: a program has a file open in it."); continue; }
            // the time a card's worktree is given (WOR-0368): cut off at git's default 30 s on a loaded machine, it stopped
            // partway, left a half-deleted folder and was named as kept
            var gone = CardTravel.Git(repo, AgentWorktrees.RemoveWait, "-c", "core.longpaths=true", "worktree", "remove", tree);
            if (gone.Code == 0 || !Directory.Exists(tree)) removed.Add(tree);
            else kept.Add($"QA worktree {Path.GetFileName(tree)} stays in {folder}: {FirstLine(gone.Output)}");
            AgentWorktrees.ForgetGone(repo, tree); // its entry alone, never a repo-wide prune (WOR-0275)
        }
        // the folder goes once nothing is left in it (an empty one or one of leftover build output is not worth keeping)
        try { if (kept.Count == 0 && Directory.Exists(folder)) Directory.Delete(folder, recursive: true); }
        catch (IOException) { } catch (UnauthorizedAccessException) { }
        return new(removed, kept);
    }

    /// <summary>The repo's worktrees at or under <paramref name="folder"/>.</summary>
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

    /// <summary>Why a worktree can't just go, or null when it can: uncommitted changes, or a HEAD no branch or remote has.</summary>
    static string? Unsafe(string tree)
    {
        if (!Repo.IsGit(tree)) return null; // already gone from disk: prune takes it
        var changed = Repo.Status(tree, GitRunner.Default.Git).Changed.Count;
        if (changed > 0) return $"{changed} uncommitted {(changed == 1 ? "change" : "changes")}";
        var held = CardTravel.Git(tree, "for-each-ref", "--contains", "HEAD", "--count=1", "--format=%(refname)", "refs/heads", "refs/remotes");
        return held.Code == 0 && held.Output.Trim().Length > 0 ? null : "its commits are on no branch";
    }

    static string FirstLine(string s) => s.Split('\n', StringSplitOptions.RemoveEmptyEntries).FirstOrDefault()?.Trim() ?? "";
}
