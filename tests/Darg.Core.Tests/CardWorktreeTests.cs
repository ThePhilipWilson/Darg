using System.Diagnostics;
using Darg.Core;

namespace Darg.Core.Tests;

/// <summary>WOR-0276: a done card's worktree is removed when safe, and stays with a reason when not. Real repos.</summary>
public sealed class CardWorktreeTests : IDisposable
{
    readonly string _dir = Directory.CreateTempSubdirectory("darg-wt-").FullName;
    readonly string _repo, _remote;

    public CardWorktreeTests()
    {
        _remote = Path.Combine(_dir, "remote.git");
        Git(_dir, "init", "-q", "--bare", "-b", "main", _remote);
        _repo = Path.Combine(_dir, "repo");
        Git(_dir, "clone", "-q", _remote, _repo);
        File.WriteAllText(Path.Combine(_repo, ".gitignore"), "deep/\nbin/\n");
        File.WriteAllText(Path.Combine(_repo, "a.txt"), "one");
        Git(_repo, "add", "."); Git(_repo, "commit", "-q", "-m", "one"); Git(_repo, "push", "-q", "origin", "main");
        File.WriteAllText(Path.Combine(_repo, ".git", "info", "exclude"), ".claude/worktrees/\n");
    }

    string Tree(string branch) => Path.Combine(_repo, ".claude", "worktrees", branch);

    string Make(string branch = "wor-0276", bool commit = false)
    {
        var tree = Tree(branch);
        Git(_repo, "worktree", "add", "-q", tree, "-b", branch, "HEAD");
        if (commit)
        {
            File.WriteAllText(Path.Combine(tree, "work.txt"), "done");
            Git(tree, "add", "."); Git(tree, "commit", "-q", "-m", "work");
        }
        return tree;
    }

    [Fact]
    public void A_clean_worktree_goes_and_its_branch_stays()
    {
        var tree = Make();
        Directory.CreateDirectory(Path.Combine(tree, "bin")); File.WriteAllText(Path.Combine(tree, "bin", "x.dll"), "build"); // ignored output
        var r = CardWorktree.Remove(_repo, "wor-0276");
        Assert.True(r.Removed, r.Why);
        Assert.False(Directory.Exists(tree));
        Assert.DoesNotContain("wor-0276", Git(_repo, "worktree", "list"));
        Assert.Contains("wor-0276", Git(_repo, "branch", "--list", "wor-0276"));
    }

    [Fact]
    public void An_uncommitted_file_keeps_it_and_says_why()
    {
        var tree = Make(commit: true);
        File.WriteAllText(Path.Combine(tree, "half.txt"), "not yet");
        var r = CardWorktree.Remove(_repo, "wor-0276");
        Assert.False(r.Removed);
        Assert.Contains("1 uncommitted change", r.Why);
        Assert.True(Directory.Exists(tree));
        Assert.Contains("wor-0276", Git(_repo, "worktree", "list"));
    }

    [Fact]
    public void A_commit_nowhere_else_keeps_it_and_says_why()
    {
        var tree = Make(commit: true);
        var r = CardWorktree.Remove(_repo, "wor-0276");
        Assert.False(r.Removed);
        Assert.Contains("1 commit is on no other branch or remote", r.Why);
        Assert.True(Directory.Exists(tree));
    }

    [Fact]
    public void A_commit_pushed_goes()
    {
        var tree = Make(commit: true);
        Git(tree, "push", "-q", "origin", "wor-0276");
        Assert.True(CardWorktree.Remove(_repo, "wor-0276").Removed);
        Assert.False(Directory.Exists(tree));
    }

    [Fact]
    public void A_commit_merged_into_another_local_branch_goes()
    {
        var tree = Make(commit: true);
        Git(_repo, "merge", "-q", "--ff-only", "wor-0276");
        Assert.True(CardWorktree.Remove(_repo, "wor-0276").Removed);
        Assert.False(Directory.Exists(tree));
    }

    /// <summary>WOR-0275: a held file used to stop git partway through, leaving a half-deleted folder git had forgotten.</summary>
    [Fact]
    public void A_worktree_a_program_holds_stays_whole()
    {
        if (!OperatingSystem.IsWindows()) return; // elsewhere nothing holds a folder
        var tree = Make();
        using (File.Open(Path.Combine(tree, "a.txt"), FileMode.Open, FileAccess.Read, FileShare.ReadWrite))
        {
            var r = CardWorktree.Remove(_repo, "wor-0276");
            Assert.False(r.Removed);
            Assert.Contains("a program has a file open in it", r.Why);
            Assert.True(File.Exists(Path.Combine(tree, ".git")), "whole, .git and all");
            Assert.Contains(tree.Replace('\\', '/'), Git(_repo, "worktree", "list"), StringComparison.OrdinalIgnoreCase);
        }
        Assert.True(CardWorktree.Remove(_repo, "wor-0276").Removed);
    }

    /// <summary>WOR-0419: on a loaded machine a git can die before it starts (0xC0000142). The status read dying was taken
    /// as no changes, and the worktree was then removed with --force, uncommitted work and all.</summary>
    [Fact]
    public void A_status_git_couldnt_read_keeps_the_worktree()
    {
        var tree = Make(commit: true);
        File.WriteAllText(Path.Combine(tree, "half.txt"), "not yet");
        var git = Path.Combine(_dir, "fakegit");
        Directory.CreateDirectory(git);
        var fake = RepoGitHeldTests.MakeGit(git);
        FakeRules(git, ("status", 9));

        CardWorktree.Result r;
        using (GitRunner.UseGit(fake)) r = CardWorktree.Remove(_repo, "wor-0276");

        Assert.False(r.Removed);
        Assert.Contains("couldn't read its changes", r.Why);
        Assert.True(File.Exists(Path.Combine(tree, "half.txt")));
    }

    /// <summary>WOR-0419: a read that dies once is run again, so the held worktree is still told apart by what holds it.</summary>
    [Fact]
    public void Reads_that_die_once_are_run_again()
    {
        if (!OperatingSystem.IsWindows()) return;
        var tree = Make();
        var git = Path.Combine(_dir, "fakegit");
        Directory.CreateDirectory(git);
        var fake = RepoGitHeldTests.MakeGit(git);
        FakeRules(git, ("worktree", 1), ("status", 1), ("rev-parse", 1), ("for-each-ref", 1), ("rev-list", 1));

        using (File.Open(Path.Combine(tree, "a.txt"), FileMode.Open, FileAccess.Read, FileShare.ReadWrite))
        using (GitRunner.UseGit(fake))
        {
            var r = CardWorktree.Remove(_repo, "wor-0276");
            Assert.False(r.Removed);
            Assert.Contains("a program has a file open in it", r.Why);
        }
        // at least twice, not exactly: on a loaded machine a real git (or the fake's python) can die or run past its time
        // as well, and GitRunner.Read runs that one again too, which failed this once with three calls (WOR-0419)
        var calls = File.ReadAllLines(Path.Combine(git, "calls.log"));
        foreach (var c in new[] { "worktree", "status", "rev-parse", "for-each-ref", "rev-list" })
            Assert.True(calls.Count(l => l == c) >= 2, $"{c} ran {calls.Count(l => l == c)} times");
        Assert.DoesNotContain("\"times\":1", File.ReadAllText(Path.Combine(git, "rules.json")).Replace(" ", ""));
    }

    static void FakeRules(string dir, params (string Cmd, int Times)[] rules) =>
        File.WriteAllText(Path.Combine(dir, "rules.json"),
            System.Text.Json.JsonSerializer.Serialize(rules.Select(r => new { cmd = r.Cmd, what = "die", times = r.Times })));

    [Fact]
    public void No_worktree_is_nothing()
    {
        var r = CardWorktree.Remove(_repo, "wor-0999");
        Assert.False(r.Removed);
        Assert.Equal("", r.Why);
    }

    [Fact]
    public void A_path_too_long_for_git_is_still_cleared()
    {
        if (!OperatingSystem.IsWindows()) return;
        var tree = Make();
        var deep = Long(Path.Combine(tree, "deep"));
        for (var i = 0; i < 12; i++) deep = Path.Combine(deep, new string((char)('a' + i), 40));
        Directory.CreateDirectory(deep);
        File.WriteAllText(Path.Combine(deep, "f.txt"), "x");
        Assert.True(deep.Length > 400);
        var r = CardWorktree.Remove(_repo, "wor-0276");
        Assert.True(r.Removed, r.Why);
        Assert.False(Directory.Exists(tree));
        Assert.DoesNotContain("wor-0276", Git(_repo, "worktree", "list"));
    }

    public void Dispose()
    {
        try { foreach (var f in Directory.EnumerateFiles(Long(_dir), "*", SearchOption.AllDirectories)) File.SetAttributes(f, FileAttributes.Normal); Directory.Delete(Long(_dir), true); } catch { }
    }

    static string Long(string path) => OperatingSystem.IsWindows() ? new string(Path.DirectorySeparatorChar, 2) + "?" + Path.DirectorySeparatorChar + path : path;

    static string Git(string cwd, params string[] args)
    {
        var psi = new ProcessStartInfo("git") { WorkingDirectory = cwd, RedirectStandardOutput = true, RedirectStandardError = true, UseShellExecute = false };
        foreach (var a in new[] { "-c", "user.name=t", "-c", "user.email=t@t", "-c", "commit.gpgsign=false" }.Concat(args)) psi.ArgumentList.Add(a);
        using var p = Process.Start(psi)!;
        var o = p.StandardOutput.ReadToEnd(); var e = p.StandardError.ReadToEnd(); p.WaitForExit();
        if (p.ExitCode != 0) throw new Exception($"git {string.Join(' ', args)}: {e}{o}");
        return o.Trim();
    }
}
