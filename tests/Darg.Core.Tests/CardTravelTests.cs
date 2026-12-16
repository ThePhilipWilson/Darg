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
        var pushed = CardTravel.AfterTurn(new CardBranchAt(_pc, "age-0008", null, Darg.Core.Git.Adapters.HubClis.Real, Visibility: RepoVisibility.Private));
        Assert.Contains(pushed, l => l.StartsWith("Pushed age-0008 (1 commit) to origin", StringComparison.Ordinal));
        Assert.Equal(commit, Git(_remote, "rev-parse", "refs/heads/age-0008").Trim());

        var brought = CardTravel.Bring(new CardBranchAt(_mac, "age-0008", null, Darg.Core.Git.Adapters.HubClis.Real, Visibility: RepoVisibility.Private));
        Assert.True(brought.Done, brought.Note);
        var tree = Path.Combine(_mac, ".claude", "worktrees", "age-0008");
        Assert.Equal("age-0008", Git(tree, "branch", "--show-current").Trim());
        Assert.Equal(commit, Git(tree, "rev-parse", "HEAD").Trim());
        Assert.Equal("the card's work", File.ReadAllText(Path.Combine(tree, "work.txt")));
        Assert.Contains(".claude/worktrees/", File.ReadAllText(Path.Combine(_mac, ".git", "info", "exclude")));
        Assert.Empty(Git(_mac, "status", "--porcelain").Trim()); // the worktree doesn't show as untracked in the main checkout

        // carried on again: it is there, so nothing more is done
        Assert.Equal(CardTravel.Result.Nothing, CardTravel.Bring(new CardBranchAt(_mac, "age-0008", null, Darg.Core.Git.Adapters.HubClis.Real, Visibility: RepoVisibility.Private)));
    }

    [Fact]
    public void Nothing_new_is_nothing_pushed_and_nothing_said()
    {
        WorkOnThePc();
        var at = new CardBranchAt(_pc, "age-0008", null, Darg.Core.Git.Adapters.HubClis.Real, Visibility: RepoVisibility.Private);
        Assert.NotEmpty(CardTravel.AfterTurn(at));
        Assert.Empty(CardTravel.AfterTurn(at)); // pushed already
        Assert.Empty(CardTravel.AfterTurn(at with { Branch = "no-such-branch" }));
    }

    /// <summary>The git processes <paramref name="act"/> starts on this thread (WOR-0325).</summary>
    static (T Result, List<string[]> Started) Counting<T>(Func<T> act)
    {
        GitRunner.Started = [];
        try { return (act(), GitRunner.Started); }
        finally { GitRunner.Started = null; }
    }

    [Fact]
    public void A_turn_that_moved_nothing_starts_one_git_process_and_one_with_a_commit_still_pushes()
    {
        WorkOnThePc();
        var at = new CardBranchAt(_pc, "age-0008", null, Darg.Core.Git.Adapters.HubClis.Real, Visibility: RepoVisibility.Private);
        var (first, full) = Counting(() => (Lines: CardTravel.AfterTurn(at, null, out var s), Seen: s));
        Assert.Contains(first.Lines, l => l.StartsWith("Pushed age-0008 (1 commit)", StringComparison.Ordinal));
        Assert.NotNull(first.Seen);
        Assert.True(full.Count >= 5, $"a full look runs status, rev-parse, rev-list, remote and push: {full.Count}");

        // a turn that committed nothing and changed nothing: the look alone
        var (second, quiet) = Counting(() => (Lines: CardTravel.AfterTurn(at, first.Seen, out var s), Seen: s));
        Assert.Empty(second.Lines);
        Assert.Equal(first.Seen, second.Seen);
        Assert.Single(quiet);
        Assert.Equal("status", quiet[0][0]);

        // a turn that left a file uncommitted is looked at in full and says so
        var tree = Path.Combine(_pc, ".claude", "worktrees", "age-0008");
        File.WriteAllText(Path.Combine(tree, "half.txt"), "not committed");
        var third = CardTravel.AfterTurn(at, second.Seen, out var thirdSeen);
        Assert.Contains(third, l => l.Contains("1 uncommitted change"));

        // a turn with a commit still pushes
        Git(tree, "add", "."); Git(tree, "commit", "-q", "-m", "AGE-0008: more");
        var fourth = CardTravel.AfterTurn(at, thirdSeen, out var fourthSeen);
        Assert.Contains(fourth, l => l.StartsWith("Pushed age-0008 (1 commit)", StringComparison.Ordinal));
        Assert.Equal(Git(tree, "rev-parse", "HEAD").Trim(), Git(_remote, "rev-parse", "refs/heads/age-0008").Trim());
        Assert.Empty(Counting(() => CardTravel.AfterTurn(at, fourthSeen, out _)).Result);
    }

    [Fact]
    public void A_branch_with_no_worktree_is_looked_at_by_its_ref_alone()
    {
        WorkOnThePc();
        Git(_pc, "worktree", "remove", Path.Combine(_pc, ".claude", "worktrees", "age-0008"));
        var at = new CardBranchAt(_pc, "age-0008", null, Darg.Core.Git.Adapters.HubClis.Real, Visibility: RepoVisibility.Private);
        CardTravel.AfterTurn(at, null, out var seen);
        var (lines, started) = Counting(() => CardTravel.AfterTurn(at, seen, out _));
        Assert.Empty(lines);
        Assert.Equal(["rev-parse"], started.Select(a => a[0]));

        // the branch moved without a worktree (a commit made from elsewhere): pushed
        Git(_pc, "branch", "-f", "age-0008", Git(_pc, "commit-tree", "-p", "age-0008", "-m", "more", "age-0008^{tree}").Trim());
        Assert.Contains(CardTravel.AfterTurn(at, seen, out _), l => l.StartsWith("Pushed age-0008", StringComparison.Ordinal));
    }

    [Fact]
    public void A_push_that_failed_is_tried_again_next_turn_even_with_nothing_moved()
    {
        WorkOnThePc();
        Git(_pc, "remote", "set-url", "origin", Path.Combine(_dir, "nowhere.git"));
        var at = new CardBranchAt(_pc, "age-0008", null, Darg.Core.Git.Adapters.HubClis.Real, Visibility: RepoVisibility.Private);
        var failed = CardTravel.AfterTurn(at, null, out var seen);
        Assert.Contains(failed, l => l.StartsWith("Couldn't push", StringComparison.Ordinal));
        Assert.Null(seen);
        Git(_pc, "remote", "set-url", "origin", _remote);
        Assert.Contains(CardTravel.AfterTurn(at, seen, out var after), l => l.StartsWith("Pushed age-0008", StringComparison.Ordinal));
        Assert.NotNull(after);
    }

    [Fact]
    public void Uncommitted_changes_stay_and_the_transcript_says_so()
    {
        WorkOnThePc();
        File.WriteAllText(Path.Combine(_pc, ".claude", "worktrees", "age-0008", "half.txt"), "not committed");
        var lines = CardTravel.AfterTurn(new CardBranchAt(_pc, "age-0008", null, Darg.Core.Git.Adapters.HubClis.Real, Visibility: RepoVisibility.Private));
        Assert.Contains(lines, l => l.StartsWith("1 uncommitted change in .claude/worktrees/age-0008 stays", StringComparison.Ordinal));
        CardTravel.Bring(new CardBranchAt(_mac, "age-0008", null, Darg.Core.Git.Adapters.HubClis.Real, Visibility: RepoVisibility.Private));
        Assert.False(File.Exists(Path.Combine(_mac, ".claude", "worktrees", "age-0008", "half.txt")));
    }

    [Fact]
    public void A_public_repo_pushes_only_to_its_private_darg_remote()
    {
        WorkOnThePc();
        var at = new CardBranchAt(_pc, "age-0008", null, Darg.Core.Git.Adapters.HubClis.Real, Visibility: RepoVisibility.Public);
        var refused = CardTravel.Push(at.Repo, at.Branch, null, Darg.Core.Git.Adapters.HubClis.Real, RepoVisibility.Public);
        Assert.False(refused.Done);
        Assert.Contains("public", refused.Note);
        Assert.Equal("", Git(_remote, "branch", "--list", "age-0008").Trim()); // never to the public one

        var dargRemote = Path.Combine(_dir, "remote-darg.git");
        Git(_dir, "init", "-q", "--bare", dargRemote);
        Git(_pc, "remote", "add", CardTravel.DargRemote, dargRemote);
        Assert.True(CardTravel.Push(at.Repo, at.Branch, null, Darg.Core.Git.Adapters.HubClis.Real, RepoVisibility.Public).Done);
        Assert.Equal("", Git(_remote, "branch", "--list", "age-0008").Trim());
        Assert.NotEqual("", Git(dargRemote, "branch", "--list", "age-0008").Trim());

        // the Mac, with the same private remote, finds it there
        Git(_mac, "remote", "add", CardTravel.DargRemote, dargRemote);
        Assert.True(CardTravel.Bring(new CardBranchAt(_mac, "age-0008", null, Darg.Core.Git.Adapters.HubClis.Real, Visibility: RepoVisibility.Public)).Done);
        Assert.True(File.Exists(Path.Combine(_mac, ".claude", "worktrees", "age-0008", "work.txt")));
    }

    [Theory]
    [InlineData(RepoVisibility.Unknown, null)]
    [InlineData(RepoVisibility.Private, CommitRule.Commit)]
    [InlineData(RepoVisibility.Private, CommitRule.Never)]
    public void Unknown_visibility_or_a_no_push_rule_keeps_the_branch_here_and_says_why(RepoVisibility visibility, CommitRule? rule)
    {
        WorkOnThePc();
        var r = CardTravel.Push(_pc, "age-0008", null, Darg.Core.Git.Adapters.HubClis.Real, visibility, rule);
        Assert.False(r.Done);
        Assert.Contains("only this machine has", r.Note);
        Assert.Equal("", Git(_remote, "branch", "--list", "age-0008").Trim());
    }

    [Fact]
    public void A_local_branch_behind_the_pushed_one_is_moved_up_and_one_merged_already_is_left_alone()
    {
        WorkOnThePc();
        var at = new CardBranchAt(_pc, "age-0008", null, Darg.Core.Git.Adapters.HubClis.Real, Visibility: RepoVisibility.Private);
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
        Assert.Equal(CardTravel.Result.Nothing, CardTravel.Bring(new CardBranchAt(_mac, "age-0008", null, Darg.Core.Git.Adapters.HubClis.Real, Visibility: RepoVisibility.Private)));
        Assert.Equal(CardTravel.Result.Nothing, CardTravel.Bring(new CardBranchAt(_mac, "age-0008", null, Darg.Core.Git.Adapters.HubClis.Real, Visibility: RepoVisibility.Unknown)));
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
        var (o, e, code) = BoundedGit.Git(cwd, args, before: new[] { "-c", "user.name=t", "-c", "user.email=t@example.com" });
        if (code != 0) throw new InvalidOperationException($"git {string.Join(' ', args)}: {e}");
        return o;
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
