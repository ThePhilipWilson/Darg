using System.Runtime.InteropServices;

namespace Darg.Core.Agents;

/// <summary>Removing a card agent's worktree once its card is done (WOR-0276). Each holds a build of its own (about 1.5 GB), and
/// they were never removed, so 126 piled up past 100 GB. A worktree goes only when it is safe: no uncommitted change (ignored
/// build output doesn't count) and every commit already on another branch or a remote. Otherwise it stays and <see cref="Result.Why"/>
/// says why. The branch is never deleted. Every call runs git, so off the UI thread.</summary>
public static class CardWorktree
{
    /// <summary>Whether it went, and when not why (empty when there was no worktree to remove).</summary>
    public sealed record Result(bool Removed, string Why)
    {
        public static readonly Result Nothing = new(false, "");
    }

    /// <summary>Remove the worktree of <paramref name="branch"/> under <paramref name="repo"/> if it is safe to.</summary>
    public static Result Remove(string repo, string branch, IGit? git = null)
    {
        var client = GitRunner.Default.With(git);
        if (!Repo.IsGit(repo)) return Result.Nothing;
        var rel = CardBranch.Worktree(branch);
        var tree = Path.GetFullPath(Path.Combine(repo, rel));
        if (!Directory.Exists(tree)) { Prune(repo, tree); return Result.Nothing; }
        if (!Repo.IsGit(tree)) return Result.Nothing; // not a worktree: not ours to delete
        // WOR-0419: on a loaded machine a git can run past its time or die before it starts (WOR-0383, WOR-0395), so every
        // read here goes through GitClient.Read, which runs such a one again, and a read that still fails keeps the
        // worktree: a failed status read as clean would have let --force delete uncommitted work
        var list = Read(client, repo, "worktree", "list", "--porcelain");
        if (!list.Ok) return new(false, $"{rel} stays: couldn't list the repo's worktrees ({Why(list)}).");
        if (!Listed(list.Output, tree)) return new(false, $"{rel} isn't a worktree of this repo, so it stays.");

        var status = Read(client, tree, "status", "--porcelain=v1", "-b", "-z", "--untracked-files=all");
        if (!status.Ok) return new(false, $"{rel} stays: couldn't read its changes ({Why(status)}).");
        var changed = Repo.ParseStatus(status.Output).Changed.Count;
        if (changed > 0)
            return new(false, $"{rel} stays: {changed} uncommitted {(changed == 1 ? "change" : "changes")}.");

        var head = Read(client, tree, "rev-parse", "HEAD");
        if (!head.Ok) return new(false, $"{rel} stays: couldn't read its commit ({Why(head)}).");
        // commits on no other branch and no remote are the only copy
        var refs = Read(client, repo, "for-each-ref", "--format=%(refname)", "refs/heads");
        if (!refs.Ok) return new(false, $"{rel} stays: couldn't list the repo's branches ({Why(refs)}).");
        var others = refs.Output
            .Split('\n', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries)
            .Where(r => r != $"refs/heads/{branch}").ToList();
        var args = new List<string> { "rev-list", "--count", head.Output.Trim(), "--not", "--remotes" };
        args.AddRange(others);
        var lone = Read(client, repo, [.. args]);
        if (!lone.Ok || !int.TryParse(lone.Output.Trim(), out var n))
            return new(false, $"{rel} stays: couldn't tell whether its commits are kept elsewhere ({Why(lone)}).");
        if (n > 0)
            return new(false, $"{rel} stays: {n} {(n == 1 ? "commit is" : "commits are")} on no other branch or remote.");

        // WOR-0275: git deletes what it can and forgets the worktree even when a held file stops it partway, which left
        // half-deleted folders no one cleaned up; so nothing is touched while anything holds it (the sweep tries again)
        if (AgentWorktrees.Held(tree)) return new(false, $"{rel} stays for now: a program has a file open in it. Darg removes it once nothing holds it.");
        var gone = CardTravel.Git(client, repo, TimeSpan.FromSeconds(30), "-c", "core.longpaths=true", "worktree", "remove", "--force", rel);
        if (Directory.Exists(tree)) // a path too long for git (deep node_modules, build output), or a held file
        {
            try { DeleteTree(tree); }
            catch (Exception e) when (e is IOException or UnauthorizedAccessException)
            {
                return new(false, $"{rel} stays: couldn't delete it ({e.Message}).");
            }
        }
        Prune(repo, tree);
        return Directory.Exists(tree)
            ? new(false, $"{rel} stays: couldn't delete it ({CardTravel.FirstLine(gone.Output)}).")
            : new(true, $"Removed the worktree {rel}; branch {branch} stays.");
    }

    /// <summary>git's entry for the worktree, once its folder is gone: that entry alone (WOR-0275), never a repo-wide
    /// <c>git worktree prune</c>, which would reach the project's <c>.darg</c> too.</summary>
    static void Prune(string repo, string tree) => AgentWorktrees.ForgetGone(repo, tree);

    /// <summary>How long one read may take before it counts as not run (and is run once more).</summary>
    internal static readonly TimeSpan ReadWait = TimeSpan.FromSeconds(30);

    static GitResult Read(GitClient client, string dir, params string[] args) => client.Read(dir, ReadWait, args);

    static string Why(GitResult r) => r.TimedOut ? "git took too long" : CardTravel.FirstLine(r.Text) is { Length: > 0 } line ? line : $"git exit code {r.Code}";

    static bool Listed(string porcelain, string tree) =>
        porcelain.Split('\n')
            .Where(l => l.StartsWith("worktree ", StringComparison.Ordinal))
            .Any(l => SamePath(l[9..].Trim(), tree));

    static bool SamePath(string a, string b) =>
        string.Equals(Path.GetFullPath(a).TrimEnd(Path.DirectorySeparatorChar, '/'), Path.GetFullPath(b).TrimEnd(Path.DirectorySeparatorChar, '/'),
            RuntimeInformation.IsOSPlatform(OSPlatform.Windows) ? StringComparison.OrdinalIgnoreCase : StringComparison.Ordinal);

    /// <summary>Delete a folder whatever its path length: on Windows through the extended-length prefix, read-only flags cleared.</summary>
    static void DeleteTree(string dir)
    {
        var prefix = new string(Path.DirectorySeparatorChar, 2) + "?" + Path.DirectorySeparatorChar;
        var path = RuntimeInformation.IsOSPlatform(OSPlatform.Windows) && !dir.StartsWith(prefix, StringComparison.Ordinal)
            ? prefix + dir.TrimEnd(Path.DirectorySeparatorChar) : dir;
        foreach (var f in Directory.EnumerateFiles(path, "*", SearchOption.AllDirectories))
            try { File.SetAttributes(f, FileAttributes.Normal); } catch (Exception e) when (e is IOException or UnauthorizedAccessException) { }
        Directory.Delete(path, recursive: true);
    }
}
