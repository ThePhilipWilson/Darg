#pragma warning disable RS0030, SEAM001 // contract test of WorktreeDecisions against real git worktrees, real renames and files a process holds open, which are the thing under test
using Darg.Core;
using Darg.Core.Platform.Adapters;

namespace Darg.Core.Tests;

public sealed class WorktreeDecisionsTests : IDisposable
{
    readonly string _dir = Directory.CreateTempSubdirectory("darg-worktree-decisions-").FullName;
    readonly string _repo, _boards, _main;
    readonly IFileStore _files = DiskFileStore.Instance;
    static readonly string[] Columns = ["To Do", "In Progress", "QA Ready", BoardStore.AttentionName, "needs more work", "Done"];

    public WorktreeDecisionsTests()
    {
        _repo = Path.Combine(_dir, "Repo");
        Directory.CreateDirectory(_repo);
        Git(_repo, "init", "-q", "-b", "main");
        File.WriteAllText(Path.Combine(_repo, ".gitignore"), "bin/\n");
        foreach (var n in new[] { "a", "b", "c", "d" }) File.WriteAllText(Path.Combine(_repo, n + ".txt"), n);
        Git(_repo, "add", "."); Git(_repo, "commit", "-q", "-m", "one");
        File.AppendAllText(Path.Combine(_repo, ".git", "info", "exclude"), ".claude/worktrees/\n");
        _boards = Path.Combine(_dir, "tasks");
        _main = BoardStore.CreateBoard(_files, _boards, "Main", Columns, "T");
    }

    string Add(string name)
    {
        var tree = Path.Combine(_repo, ".claude", "worktrees", name);
        Git(_repo, "worktree", "add", "-q", tree, "-b", name, "HEAD");
        return tree;
    }

    KeptWorktree[] Idle(TimeSpan? idle = null, params string[] busy) =>
        AgentWorktrees.Sweep(_files, _repo, c => busy.Contains(c, StringComparer.OrdinalIgnoreCase), idle ?? TimeSpan.Zero, TimeSpan.Zero).Kept.ToArray();

    List<Card> Ask(TimeSpan? idle = null) =>
        WorktreeDecisions.Make(_files, _boards, "Main", Idle(idle).Where(k => k is { Idle: true, HoldsWork: true })
            .Select(k => WorktreeDecisions.Look(_files, k)).OfType<WorktreeWork>(), new DateTime(2027, 1, 1, 9, 0, 0));

    int InAttention() => BoardStore.Load(_files, _main).Lists[BoardStore.Load(_files, _main).Columns.Single(c => c.Name == BoardStore.AttentionName).Id].Count;

    string CardText(Card c) => _files.ReadAllText(CardIndex.Find(_files, _boards, c.Id)!.File);

    [Fact]
    public void An_idle_worktree_with_an_uncommitted_change_makes_one_decision_card_and_no_second_while_it_is_open()
    {
        var tree = Add("wor-0003");
        File.WriteAllText(Path.Combine(tree, "a.txt"), "changed");
        File.WriteAllText(Path.Combine(tree, "new.txt"), "untracked");

        var made = Assert.Single(Ask());

        Assert.Equal(1, InAttention());
        var text = CardText(made);
        Assert.Contains(WorktreeDecisions.PathOf(tree), text, StringComparison.OrdinalIgnoreCase);
        Assert.Contains("**Branch:** `wor-0003`", text);
        Assert.Contains("**Card:** WOR-0003", text);
        Assert.Contains("1 untracked", text);
        Assert.Contains("`new.txt`", text);
        Assert.Contains("**Index:** looks fine", text);
        var decision = CardDecision.Read(text)!;
        Assert.Equal(["Discard", "Commit on its branch", "Keep"], decision.Options.Select(o => o.Label));
        Assert.All(decision.Options, o => Assert.Equal(DecisionAction.Run, o.Action));
        Assert.Single(decision.Options, o => o.Recommended);
        Assert.Contains("worktrees", made.Labels);

        Assert.Empty(Ask());
        Assert.Equal(1, InAttention());
    }

    [Fact]
    public void A_clean_worktree_makes_no_card()
    {
        Add("wor-0001");

        Assert.Empty(Ask());
        Assert.Equal(0, InAttention());
    }

    [Fact]
    public void A_worktree_git_was_used_in_a_moment_ago_makes_no_card_until_the_idle_time_has_passed()
    {
        var tree = Add("wor-0002");
        File.WriteAllText(Path.Combine(tree, "a.txt"), "changed");

        Assert.Empty(Ask(TimeSpan.FromHours(1)));
        Assert.Equal(0, InAttention());
        Assert.Single(Ask());
    }

    [Fact]
    public void A_worktree_with_an_agent_still_on_its_card_is_not_asked_about()
    {
        var tree = Add("wor-0004");
        File.WriteAllText(Path.Combine(tree, "a.txt"), "changed");
        Assert.DoesNotContain(Idle(null, "WOR-0004"), k => k.Idle);
    }

    [Fact]
    public void Once_the_card_is_done_a_worktree_still_holding_work_is_asked_about_again()
    {
        var tree = Add("wor-0005");
        File.WriteAllText(Path.Combine(tree, "a.txt"), "changed");
        var first = Assert.Single(Ask());
        BoardStore.MoveToDone(_files, _main, first.Id);

        var second = Assert.Single(Ask());
        Assert.NotEqual(first.Id, second.Id);
    }

    [Fact]
    public void A_damaged_index_is_said_on_the_card_and_discard_becomes_the_recommendation()
    {
        var tree = Add("wor-0006");
        Git(tree, "rm", "-q", "--cached", "a.txt", "b.txt", "c.txt");

        var made = Assert.Single(Ask());

        var text = CardText(made);
        Assert.Contains("**Index:** looks damaged", text);
        Assert.Equal("Discard", CardDecision.Read(text)!.Options.Single(o => o.Recommended).Label);
    }

    [Fact]
    public void Discard_removes_the_worktree_and_its_branch_stays()
    {
        var tree = Add("wor-0007");
        File.WriteAllText(Path.Combine(tree, "a.txt"), "changed");
        var text = CardText(Assert.Single(Ask()));

        var done = WorktreeDecisions.Answer(_files, text, "Discard");

        Assert.True(done.Ok, done.Text);
        Assert.False(Directory.Exists(tree));
        Assert.DoesNotContain("wor-0007", Git(_repo, "worktree", "list"));
        Assert.Contains("wor-0007", Git(_repo, "branch", "--list", "wor-0007"));
    }

    [Fact]
    public void Discard_never_removes_a_worktree_something_holds_open()
    {
        if (!OperatingSystem.IsWindows()) return;
        var tree = Add("wor-0008");
        File.WriteAllText(Path.Combine(tree, "a.txt"), "changed");
        var text = CardText(Assert.Single(Ask()));

        using (File.Open(Path.Combine(tree, "a.txt"), FileMode.Open, FileAccess.Read, FileShare.Read))
        {
            Assert.Contains("in use", WorktreeDecisions.Refusal(_files, text, "Discard"));
            var done = WorktreeDecisions.Answer(_files, text, "Discard");
            Assert.False(done.Ok);
            Assert.Equal("changed", File.ReadAllText(Path.Combine(tree, "a.txt"), System.Text.Encoding.UTF8).Trim());
        }

        Assert.True(Directory.Exists(tree));
        Assert.True(File.Exists(Path.Combine(tree, ".git")));
        Assert.True(WorktreeDecisions.Answer(_files, text, "Discard").Ok);
        Assert.False(Directory.Exists(tree));
    }

    [Fact]
    public void Discard_and_commit_are_refused_while_an_agent_is_on_the_card()
    {
        var tree = Add("wor-0009");
        File.WriteAllText(Path.Combine(tree, "a.txt"), "changed");
        var text = CardText(Assert.Single(Ask()));

        Assert.False(WorktreeDecisions.Answer(_files, text, "Discard", c => c == "WOR-0009").Ok);
        Assert.False(WorktreeDecisions.Answer(_files, text, "Commit on its branch", c => c == "WOR-0009").Ok);
        Assert.True(Directory.Exists(tree));
        Assert.Contains("changed", Git(tree, "status", "--porcelain") + File.ReadAllText(Path.Combine(tree, "a.txt")));
    }

    [Fact]
    public void Commit_makes_a_wip_commit_on_the_branch_that_is_not_pushed_and_is_not_asked_about_again()
    {
        var tree = Add("wor-0010");
        File.WriteAllText(Path.Combine(tree, "a.txt"), "changed");
        File.WriteAllText(Path.Combine(tree, "new.txt"), "untracked");
        var text = CardText(Assert.Single(Ask()));

        var done = WorktreeDecisions.Answer(_files, text, "Commit on its branch");

        Assert.True(done.Ok, done.Text);
        Assert.Equal("", Git(tree, "status", "--porcelain").Trim());
        Assert.StartsWith("WIP: WOR-0010", Git(tree, "log", "-1", "--format=%s").Trim());
        Assert.Equal("", Git(_repo, "remote").Trim());
        Assert.Contains("new.txt", Git(tree, "show", "--name-only", "--format=", "HEAD"));
        Assert.Empty(Ask());
    }

    [Fact]
    public void Keep_leaves_it_alone_and_it_is_asked_about_again_only_once_it_changes()
    {
        var tree = Add("wor-0011");
        File.WriteAllText(Path.Combine(tree, "a.txt"), "changed");
        var first = Assert.Single(Ask());
        var text = CardText(first);

        var done = WorktreeDecisions.Answer(_files, text, "Keep");
        BoardStore.MoveToDone(_files, _main, first.Id);

        Assert.True(done.Ok, done.Text);
        Assert.True(Directory.Exists(tree));
        Assert.Equal("changed", File.ReadAllText(Path.Combine(tree, "a.txt")));
        Assert.Empty(Ask());

        File.WriteAllText(Path.Combine(tree, "a.txt"), "changed again");
        Assert.Single(Ask());
    }

    [Fact]
    public void An_answer_that_is_none_of_the_three_or_a_card_naming_no_worktree_runs_nothing()
    {
        var tree = Add("wor-0012");
        File.WriteAllText(Path.Combine(tree, "a.txt"), "changed");
        var text = CardText(Assert.Single(Ask()));

        Assert.False(WorktreeDecisions.Answer(_files, text, "Delete everything").Ok);
        Assert.False(WorktreeDecisions.Answer(_files, "no worktree here", "Discard").Ok);
        Assert.True(Directory.Exists(tree));
    }

    public void Dispose()
    {
        try { Directory.Delete(_dir, true); } catch (IOException) { } catch (UnauthorizedAccessException) { }
    }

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
}
