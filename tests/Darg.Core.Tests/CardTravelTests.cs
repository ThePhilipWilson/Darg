using System.Diagnostics;
using Darg.Core;

namespace Darg.Core.Tests;

/// <summary>AGE-0008: a card agent's branch is pushed when its turn ends and checked out on Carry on on another machine,
/// played by two clones of one bare remote.</summary>
public sealed class CardTravelTests : IDisposable
{
    readonly string _dir = Directory.CreateTempSubdirectory("darg-travel-").FullName;
    readonly string _remote, _pc, _mac;

    public CardTravelTests()
    {
        _remote = Path.Combine(_dir, "remote.git");
        Git(_dir, "init", "-q", "--bare", "-b", "main", _remote);
        var seed = Path.Combine(_dir, "seed");
        Git(_dir, "clone", "-q", _remote, seed);
        File.WriteAllText(Path.Combine(seed, "a.txt"), "one");
        Git(seed, "add", "."); Git(seed, "commit", "-q", "-m", "one"); Git(seed, "push", "-q", "origin", "main");
        _pc = Path.Combine(_dir, "pc", "Repo");
        _mac = Path.Combine(_dir, "mac", "Repo");
        Git(_dir, "clone", "-q", _remote, _pc);
        Git(_dir, "clone", "-q", _remote, _mac);
    }

    /// <summary>The PC's agent at work on its card branch in its worktree, one commit made.</summary>
    string WorkOnThePc(string branch = "age-0008")
    {
        var tree = Path.Combine(_pc, ".claude", "worktrees", branch);
        Git(_pc, "worktree", "add", "-q", tree, "-b", branch, "HEAD");
        File.WriteAllText(Path.Combine(tree, "work.txt"), "the card's work");
        Git(tree, "add", "."); Git(tree, "commit", "-q", "-m", "AGE-0008: the work");
        return Git(tree, "rev-parse", "HEAD").Trim();
    }

    [Fact]
    public void A_branch_pushed_after_a_turn_on_one_machine_is_checked_out_on_carry_on_in_the_other()
    {
        var commit = WorkOnThePc();
        var pushed = CardTravel.AfterTurn(new CardBranchAt(_pc, "age-0008", null, Visibility: RepoVisibility.Private));
        Assert.Contains(pushed, l => l.StartsWith("Pushed age-0008 (1 commit) to origin", StringComparison.Ordinal));
        Assert.Equal(commit, Git(_remote, "rev-parse", "refs/heads/age-0008").Trim());

        var brought = CardTravel.Bring(new CardBranchAt(_mac, "age-0008", null, Visibility: RepoVisibility.Private));
        Assert.True(brought.Done, brought.Note);
        var tree = Path.Combine(_mac, ".claude", "worktrees", "age-0008");
        Assert.Equal("age-0008", Git(tree, "branch", "--show-current").Trim());
        Assert.Equal(commit, Git(tree, "rev-parse", "HEAD").Trim());
        Assert.Equal("the card's work", File.ReadAllText(Path.Combine(tree, "work.txt")));
        Assert.Contains(".claude/worktrees/", File.ReadAllText(Path.Combine(_mac, ".git", "info", "exclude")));
        Assert.Empty(Git(_mac, "status", "--porcelain").Trim()); // the worktree doesn't show as untracked in the main checkout

        // carried on again: it is there, so nothing more is done
        Assert.Equal(CardTravel.Result.Nothing, CardTravel.Bring(new CardBranchAt(_mac, "age-0008", null, Visibility: RepoVisibility.Private)));
    }

    [Fact]
    public void Nothing_new_is_nothing_pushed_and_nothing_said()
    {
        WorkOnThePc();
        var at = new CardBranchAt(_pc, "age-0008", null, Visibility: RepoVisibility.Private);
        Assert.NotEmpty(CardTravel.AfterTurn(at));
        Assert.Empty(CardTravel.AfterTurn(at)); // pushed already
        Assert.Empty(CardTravel.AfterTurn(at with { Branch = "no-such-branch" }));
    }

    [Fact]
    public void Uncommitted_changes_stay_and_the_transcript_says_so()
    {
        WorkOnThePc();
        File.WriteAllText(Path.Combine(_pc, ".claude", "worktrees", "age-0008", "half.txt"), "not committed");
        var lines = CardTravel.AfterTurn(new CardBranchAt(_pc, "age-0008", null, Visibility: RepoVisibility.Private));
        Assert.Contains(lines, l => l.StartsWith("1 uncommitted change in .claude/worktrees/age-0008 stays", StringComparison.Ordinal));
        CardTravel.Bring(new CardBranchAt(_mac, "age-0008", null, Visibility: RepoVisibility.Private));
        Assert.False(File.Exists(Path.Combine(_mac, ".claude", "worktrees", "age-0008", "half.txt")));
    }

    [Fact]
    public void A_public_repo_pushes_only_to_its_private_darg_remote()
    {
        WorkOnThePc();
        var at = new CardBranchAt(_pc, "age-0008", null, Visibility: RepoVisibility.Public);
        var refused = CardTravel.Push(at.Repo, at.Branch, null, RepoVisibility.Public);
        Assert.False(refused.Done);
        Assert.Contains("public", refused.Note);
        Assert.Equal("", Git(_remote, "branch", "--list", "age-0008").Trim()); // never to the public one

        var dargRemote = Path.Combine(_dir, "remote-darg.git");
        Git(_dir, "init", "-q", "--bare", dargRemote);
        Git(_pc, "remote", "add", CardTravel.DargRemote, dargRemote);
        Assert.True(CardTravel.Push(at.Repo, at.Branch, null, RepoVisibility.Public).Done);
        Assert.Equal("", Git(_remote, "branch", "--list", "age-0008").Trim());
        Assert.NotEqual("", Git(dargRemote, "branch", "--list", "age-0008").Trim());

        // the Mac, with the same private remote, finds it there
        Git(_mac, "remote", "add", CardTravel.DargRemote, dargRemote);
        Assert.True(CardTravel.Bring(new CardBranchAt(_mac, "age-0008", null, Visibility: RepoVisibility.Public)).Done);
        Assert.True(File.Exists(Path.Combine(_mac, ".claude", "worktrees", "age-0008", "work.txt")));
    }

    [Theory]
    [InlineData(RepoVisibility.Unknown, null)]
    [InlineData(RepoVisibility.Private, CommitRule.Commit)]
    [InlineData(RepoVisibility.Private, CommitRule.Never)]
    public void Unknown_visibility_or_a_no_push_rule_keeps_the_branch_here_and_says_why(RepoVisibility visibility, CommitRule? rule)
    {
        WorkOnThePc();
        var r = CardTravel.Push(_pc, "age-0008", null, visibility, rule);
        Assert.False(r.Done);
        Assert.Contains("only this machine has", r.Note);
        Assert.Equal("", Git(_remote, "branch", "--list", "age-0008").Trim());
    }

    [Fact]
    public void A_local_branch_behind_the_pushed_one_is_moved_up_and_one_merged_already_is_left_alone()
    {
        WorkOnThePc();
        var at = new CardBranchAt(_pc, "age-0008", null, Visibility: RepoVisibility.Private);
        CardTravel.AfterTurn(at);
        // the Mac has the branch from before (a first carry on), and its worktree was cleaned up since
        var mac = at with { Repo = _mac };
        Assert.True(CardTravel.Bring(mac).Done);
        Git(_mac, "worktree", "remove", Path.Combine(_mac, ".claude", "worktrees", "age-0008"));
        // the PC went further
        var tree = Path.Combine(_pc, ".claude", "worktrees", "age-0008");
        File.WriteAllText(Path.Combine(tree, "work.txt"), "more work");
        Git(tree, "commit", "-q", "-am", "AGE-0008: more");
        CardTravel.AfterTurn(at);
        Assert.True(CardTravel.Bring(mac).Done);
        Assert.Equal("more work", File.ReadAllText(Path.Combine(_mac, ".claude", "worktrees", "age-0008", "work.txt")));

        // a branch the PC merged and pushed main with: carrying on doesn't bring the finished branch back
        Git(_pc, "merge", "-q", "--ff-only", "age-0008"); Git(_pc, "push", "-q", "origin", "main");
        var other = Path.Combine(_dir, "other", "Repo");
        Git(_dir, "clone", "-q", _remote, other);
        Assert.Equal(CardTravel.Result.Nothing, CardTravel.Bring(at with { Repo = other }));
        Assert.False(Directory.Exists(Path.Combine(other, ".claude", "worktrees", "age-0008")));
    }

    [Fact]
    public void A_branch_never_pushed_is_nothing_to_bring()
    {
        Assert.Equal(CardTravel.Result.Nothing, CardTravel.Bring(new CardBranchAt(_mac, "age-0008", null, Visibility: RepoVisibility.Private)));
        Assert.Equal(CardTravel.Result.Nothing, CardTravel.Bring(new CardBranchAt(_mac, "age-0008", null, Visibility: RepoVisibility.Unknown)));
    }

    [Fact]
    public void The_worktree_path_is_the_one_card_agents_are_told()
    {
        var card = new Card("AGE-0008", "t", "To Do", "", "Task", [], "AGE-0008.md", "Carry on the existing branch feature/sync.");
        Assert.Equal("feature/sync", CardBranch.Of(card));
        Assert.Equal(".claude/worktrees/feature-sync", CardBranch.Worktree(CardBranch.Of(card)));
        Assert.Contains(CardBranch.Rules(card, "D:/r", false), l => l.Contains("git worktree add .claude/worktrees/feature-sync feature/sync"));
        Assert.Equal(".claude/worktrees/age-0008", CardBranch.Worktree(CardBranch.Of(card with { Description = "" })));
    }

    static string Git(string cwd, params string[] args)
    {
        var psi = new ProcessStartInfo("git") { WorkingDirectory = cwd, RedirectStandardOutput = true, RedirectStandardError = true, UseShellExecute = false };
        foreach (var a in new[] { "-c", "user.name=t", "-c", "user.email=t@example.com" }.Concat(args)) psi.ArgumentList.Add(a);
        using var p = Process.Start(psi)!;
        var output = p.StandardOutput.ReadToEndAsync();
        var error = p.StandardError.ReadToEnd();
        p.WaitForExit();
        if (p.ExitCode != 0) throw new InvalidOperationException($"git {string.Join(' ', args)}: {error}");
        return output.Result;
    }

    public void Dispose()
    {
        try
        {
            foreach (var f in Directory.EnumerateFiles(_dir, "*", SearchOption.AllDirectories)) File.SetAttributes(f, FileAttributes.Normal);
            Directory.Delete(_dir, recursive: true);
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException) { }
    }
}
