using System.Diagnostics;
using Darg.Core;

namespace Darg.Core.Tests;

/// <summary>WOR-0275: agents' worktrees go once their card is done with, unless they hold work; what a removal a held file
/// stopped partway left is deleted; the folder's size is warned about.</summary>
public sealed class AgentWorktreesTests : IDisposable
{
    readonly string _dir = Directory.CreateTempSubdirectory("darg-worktrees-").FullName;
    readonly string _repo, _remote;

    public AgentWorktreesTests()
    {
        _remote = Path.Combine(_dir, "remote.git");
        Git(_dir, "init", "-q", "--bare", "-b", "main", _remote);
        _repo = Path.Combine(_dir, "Repo");
        Git(_dir, "clone", "-q", _remote, _repo);
        File.WriteAllText(Path.Combine(_repo, ".gitignore"), "bin/\n");
        File.WriteAllText(Path.Combine(_repo, "a.txt"), "one");
        Git(_repo, "add", "."); Git(_repo, "commit", "-q", "-m", "one"); Git(_repo, "push", "-q", "origin", "main");
        File.AppendAllText(Path.Combine(_repo, ".git", "info", "exclude"), ".claude/worktrees/\n");
    }

    string Tree(string name) => Path.Combine(_repo, ".claude", "worktrees", name);

    /// <summary>A worktree as a card agent makes one: a new branch from HEAD, with build output in it.</summary>
    string Add(string name, string? branch = null, bool detached = false)
    {
        var tree = Tree(name);
        if (detached) Git(_repo, "worktree", "add", "-q", "--detach", tree, "HEAD");
        else Git(_repo, "worktree", "add", "-q", tree, "-b", branch ?? name, "HEAD");
        Directory.CreateDirectory(Path.Combine(tree, "bin"));
        File.WriteAllText(Path.Combine(tree, "bin", "app.dll"), new string('x', 4096)); // ignored: not work
        return tree;
    }

    static WorktreeSweep SweepNow(string repo, params string[] busy) =>
        AgentWorktrees.Sweep(repo, c => busy.Contains(c, StringComparer.OrdinalIgnoreCase), idle: TimeSpan.Zero, leftoverAge: TimeSpan.Zero);

    [Theory]
    [InlineData("wor-0275", "WOR-0275")]
    [InlineData("qa-wor0253-mut", "WOR-0253")]
    [InlineData("dar-0006-s", "DAR-0006")]
    [InlineData("qa-age-0003b", "AGE-0003")]
    [InlineData("lea-0005-qa", "LEA-0005")]
    [InlineData("t-0001", "T-0001")]
    [InlineData("live", null)]
    [InlineData("b201", null)]
    public void A_worktrees_name_says_its_card(string name, string? card) => Assert.Equal(card, AgentWorktrees.CardOf(name));

    [Fact]
    public void A_merged_worktree_whose_card_is_done_with_goes_and_its_branch_stays()
    {
        var tree = Add("wor-0001");
        File.WriteAllText(Path.Combine(tree, "work.txt"), "work");
        Git(tree, "add", "."); Git(tree, "commit", "-q", "-m", "WOR-0001: work");
        Git(_repo, "merge", "-q", "--ff-only", "wor-0001");

        var done = AgentWorktrees.ForCard(_repo, "WOR-0001");

        Assert.Equal(["wor-0001"], done.Removed);
        Assert.Empty(done.Kept);
        Assert.False(Directory.Exists(tree));
        Assert.DoesNotContain(tree.Replace('\\', '/'), Git(_repo, "worktree", "list"), StringComparison.OrdinalIgnoreCase);
        Assert.Contains("wor-0001", Git(_repo, "branch", "--list", "wor-0001")); // its commits stay on its branch
    }

    [Fact]
    public void A_pushed_branch_counts_as_saved_too()
    {
        var tree = Add("wor-0002");
        File.WriteAllText(Path.Combine(tree, "work.txt"), "work");
        Git(tree, "add", "."); Git(tree, "commit", "-q", "-m", "WOR-0002: work");
        Git(tree, "push", "-q", "origin", "wor-0002");

        Assert.Equal(["wor-0002"], AgentWorktrees.ForCard(_repo, "WOR-0002").Removed);
    }

    [Fact]
    public void A_worktree_with_changes_not_committed_is_kept_and_flagged()
    {
        var tree = Add("wor-0003");
        File.WriteAllText(Path.Combine(tree, "a.txt"), "changed");
        File.WriteAllText(Path.Combine(tree, "new.txt"), "untracked");

        var done = AgentWorktrees.ForCard(_repo, "WOR-0003");

        Assert.Empty(done.Removed);
        var kept = Assert.Single(done.Kept);
        Assert.True(kept.HoldsWork);
        Assert.Equal("wor-0003: 2 changes not committed", kept.Text);
        Assert.Equal("changed", File.ReadAllText(Path.Combine(tree, "a.txt")));
    }

    [Fact]
    public void A_worktree_whose_commits_are_on_no_other_branch_or_remote_is_kept()
    {
        var tree = Add("wor-0004");
        File.WriteAllText(Path.Combine(tree, "work.txt"), "work");
        Git(tree, "add", "."); Git(tree, "commit", "-q", "-m", "WOR-0004: work");

        var kept = Assert.Single(AgentWorktrees.ForCard(_repo, "WOR-0004").Kept);
        Assert.True(kept.HoldsWork);
        Assert.Equal("1 commit on no other branch or remote", kept.Why);
        Assert.True(Directory.Exists(tree));
    }

    [Fact]
    public void A_detached_worktree_with_a_commit_of_its_own_is_kept_and_one_at_a_merged_commit_goes()
    {
        var qa = Add("qa-wor0005", detached: true);
        var mine = Add("qa-wor0006", detached: true);
        File.WriteAllText(Path.Combine(mine, "note.txt"), "x");
        Git(mine, "add", "."); Git(mine, "commit", "-q", "-m", "a commit on no branch");

        var swept = SweepNow(_repo);

        Assert.Contains("qa-wor0005", swept.Removed);
        Assert.False(Directory.Exists(qa));
        Assert.Contains(swept.Kept, k => k.Name == "qa-wor0006" && k.HoldsWork);
    }

    [Fact]
    public void The_sweep_leaves_a_card_an_agent_is_still_on_the_live_copy_and_one_naming_no_card()
    {
        var busy = Add("wor-0007");
        var live = Add("live", "live-branch");
        var other = Add("scratch");

        var swept = SweepNow(_repo, "WOR-0007");

        Assert.Empty(swept.Removed);
        Assert.True(Directory.Exists(busy) && Directory.Exists(live) && Directory.Exists(other));
        Assert.Contains(swept.Kept, k => k.Name == "wor-0007" && k.Why.Contains("still at it"));
        Assert.Contains(swept.Kept, k => k.Name == "scratch" && k.Card is null);
        Assert.DoesNotContain(swept.Kept, k => k.Name == "live");
    }

    [Fact]
    public void The_sweep_leaves_a_worktree_git_has_just_been_used_in()
    {
        var tree = Add("wor-0008");
        var swept = AgentWorktrees.Sweep(_repo, _ => false, idle: TimeSpan.FromHours(1), leftoverAge: TimeSpan.Zero);
        Assert.Empty(swept.Removed);
        Assert.True(Directory.Exists(tree));
    }

    [Fact]
    public void ForCard_takes_only_that_cards_worktrees()
    {
        Add("wor-0009");
        Add("qa-wor0009", detached: true);
        var other = Add("wor-0010");

        var done = AgentWorktrees.ForCard(_repo, "WOR-0009");

        Assert.Equal(["qa-wor0009", "wor-0009"], done.Removed.Order());
        Assert.True(Directory.Exists(other));
    }

    /// <summary>The bug: git's own removal stopped at a held file but forgot the worktree, leaving a half-deleted folder git
    /// no longer knows. A folder like that is deleted by the sweep, and one just made is left (git makes the folder a
    /// moment before its .git file).</summary>
    [Fact]
    public void A_leftover_folder_git_forgot_is_deleted_and_a_new_one_is_left()
    {
        var leftover = Tree("wor-0011");
        Directory.CreateDirectory(Path.Combine(leftover, "src", "bin"));
        File.WriteAllText(Path.Combine(leftover, "src", "bin", "held.dll"), "x");
        File.SetAttributes(Path.Combine(leftover, "src", "bin", "held.dll"), FileAttributes.ReadOnly);

        Assert.Empty(AgentWorktrees.Sweep(_repo, _ => false, idle: TimeSpan.Zero).LeftoversDeleted); // too new: left
        Assert.True(Directory.Exists(leftover));

        var swept = SweepNow(_repo);
        Assert.Equal(["wor-0011"], swept.LeftoversDeleted);
        Assert.False(Directory.Exists(leftover));
    }

    /// <summary>QA agents make their worktrees under <c>qa/&lt;agent&gt;/</c> (WOR-0277): <c>qa</c> has no .git of its own
    /// and git doesn't list it, yet it holds live worktrees, so it is no leftover.</summary>
    [Fact]
    public void A_folder_holding_worktrees_further_down_is_no_leftover()
    {
        var qa = Path.Combine(_repo, ".claude", "worktrees", "qa", "agent1", "check");
        Git(_repo, "worktree", "add", "-q", "--detach", qa, "HEAD");
        File.WriteAllText(Path.Combine(qa, "half-checked.txt"), "a QA agent's scratch");

        var swept = SweepNow(_repo);

        Assert.DoesNotContain("qa", swept.LeftoversDeleted);
        Assert.True(File.Exists(Path.Combine(qa, "half-checked.txt")));
        Assert.Contains(swept.Kept, k => k.Name == "check"); // and its own work keeps it
    }

    /// <summary>A removal that ended between deleting the folder and forgetting it: that one entry goes, and another
    /// worktree whose folder can't be seen (a .darg on a drive not mounted, say) keeps its own, as prune wouldn't.</summary>
    [Fact]
    public void A_gone_worktrees_entry_alone_is_forgotten()
    {
        var gone = Add("wor-0015");
        var elsewhere = Path.Combine(_dir, "elsewhere");
        Git(_repo, "worktree", "add", "-q", "--detach", elsewhere, "HEAD");
        AgentWorktrees.DeleteTree(gone);
        AgentWorktrees.DeleteTree(elsewhere);

        AgentWorktrees.ForgetGone(_repo, gone);

        var listed = Git(_repo, "worktree", "list", "--porcelain");
        Assert.DoesNotContain("wor-0015", listed);
        Assert.Contains("elsewhere", listed);
    }

    /// <summary>Never a repo-wide prune (WOR-0275, the briefing's rule for .darg): it acts on every worktree of the repo.</summary>
    [Fact]
    public void Darg_never_runs_git_worktree_prune()
    {
        var d = new DirectoryInfo(AppContext.BaseDirectory);
        while (d is not null && !File.Exists(Path.Combine(d.FullName, "Darg.sln"))) d = d.Parent;
        Assert.NotNull(d);
        var calls = Directory.EnumerateFiles(Path.Combine(d!.FullName, "src"), "*.cs", SearchOption.AllDirectories)
            .Where(f => !f.Contains($"{Path.DirectorySeparatorChar}obj{Path.DirectorySeparatorChar}") && !f.Contains($"{Path.DirectorySeparatorChar}bin{Path.DirectorySeparatorChar}"))
            .SelectMany(f => File.ReadLines(f).Select((l, i) => (f, i, l)))
            .Where(x => System.Text.RegularExpressions.Regex.IsMatch(x.l, "\"worktree\"\\s*,\\s*\"prune\""))
            .Select(x => $"{Path.GetFileName(x.f)}:{x.i + 1}").ToList();
        Assert.Empty(calls);
    }

    [Fact]
    public void A_folder_with_a_git_of_its_own_is_no_leftover()
    {
        var clone = Tree("someones-clone");
        Git(_dir, "init", "-q", clone);
        Assert.Empty(SweepNow(_repo).LeftoversDeleted);
        Assert.True(Directory.Exists(clone));
    }

    /// <summary>The cause, on Windows: a program holding a file in the worktree (a build server, a test host, a session
    /// still in it) made git delete what it could and give up. Now nothing is touched until nothing holds it.</summary>
    [Fact]
    public void A_worktree_something_holds_is_left_whole_and_goes_once_it_is_let_go()
    {
        if (!OperatingSystem.IsWindows()) return; // elsewhere nothing holds a folder
        var tree = Add("wor-0012");
        Git(_repo, "merge", "-q", "--ff-only", "wor-0012");
        var held = File.Open(Path.Combine(tree, "bin", "app.dll"), FileMode.Open, FileAccess.Read, FileShare.ReadWrite);
        try
        {
            var kept = Assert.Single(AgentWorktrees.ForCard(_repo, "WOR-0012").Kept);
            Assert.True(kept.InUse);
            Assert.False(kept.HoldsWork);
            Assert.True(File.Exists(Path.Combine(tree, ".git"))); // whole: not half-deleted
            Assert.True(File.Exists(Path.Combine(tree, "a.txt")));
        }
        finally { held.Dispose(); }
        Assert.Equal(["wor-0012"], AgentWorktrees.ForCard(_repo, "WOR-0012").Removed);
        Assert.False(Directory.Exists(tree));
    }

    [Fact]
    public void A_leftover_with_a_held_file_is_deleted_as_far_as_it_goes()
    {
        if (!OperatingSystem.IsWindows()) return;
        var leftover = Tree("wor-0013");
        Directory.CreateDirectory(Path.Combine(leftover, "a"));
        Directory.CreateDirectory(Path.Combine(leftover, "z"));
        File.WriteAllText(Path.Combine(leftover, "a", "held.dll"), "x");
        File.WriteAllText(Path.Combine(leftover, "z", "free.dll"), new string('x', 10_000));
        using (File.Open(Path.Combine(leftover, "a", "held.dll"), FileMode.Open, FileAccess.Read, FileShare.Read))
        {
            var swept = SweepNow(_repo);
            Assert.Equal(["wor-0013"], swept.LeftoversHeld);
            Assert.False(File.Exists(Path.Combine(leftover, "z", "free.dll"))); // past the held file, unlike git
        }
        Assert.Equal(["wor-0013"], SweepNow(_repo).LeftoversDeleted);
    }

    [Fact]
    public void The_folders_size_is_warned_about_past_the_limit()
    {
        Add("wor-0014");
        var size = AgentWorktrees.Measure(_repo);
        Assert.Equal(1, size.Folders);
        Assert.True(size.Bytes >= 4096);

        Assert.Null(AgentWorktrees.Warning(size, 20));
        Assert.Null(AgentWorktrees.Warning(new WorktreeSize(107L << 30, 149), 0)); // 0: never
        Assert.Equal("agent worktrees take 107 GB in 149 folders, over the 20 GB warning",
            AgentWorktrees.Warning(new WorktreeSize(107L << 30, 149), 20));
        Assert.Equal("1.5 GB", AgentWorktrees.Bytes(3L << 29));
    }

    /// <summary>git through <see cref="GitRunner"/>, run again after each of <see cref="StartFailure.Pauses"/> when Windows
    /// couldn't start it for want of memory (WOR-0437: an empty failure from `git init` with commit near 90% under other
    /// agents' suites). A git that never ran changed nothing, so running it again is safe.</summary>
    static string Git(string cwd, params string[] args)
    {
        string[] all = ["-c", "user.name=t", "-c", "user.email=t@example.com", .. args];
        var r = GitRunner.Default.Run(cwd, all);
        foreach (var pause in StartFailure.Pauses)
        {
            if (r.Ok || !r.DidNotRun || r.TimedOut) break;
            Thread.Sleep(pause);
            r = GitRunner.Default.Run(cwd, all);
        }
        if (!r.Ok) throw new InvalidOperationException($"git {string.Join(' ', args)} (exit {r.Code}): {r.Error}");
        return r.Output;
    }

    public void Dispose()
    {
        try { AgentWorktrees.DeleteTree(_dir); } catch (Exception e) when (e is IOException or UnauthorizedAccessException) { }
    }
}
