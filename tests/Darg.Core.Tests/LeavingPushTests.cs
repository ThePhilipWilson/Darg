using System.Diagnostics;
using Darg.Core;

namespace Darg.Core.Tests;

/// <summary>LEA-0002: the leaving check's push step, on real throwaway repos cloned from a bare remote.</summary>
public sealed class LeavingPushTests : IDisposable
{
    readonly string _dir = Directory.CreateTempSubdirectory("darg-leaving-push-").FullName;
    readonly string _remote, _pc;

    /// <summary>WOR-0414: the wait for each push in tests that aren't about the wait. The product's 15 s (PushWait) is
    /// a remote's time to answer; under a loaded suite a push to a local bare repo took past it and read as offline.</summary>
    static readonly TimeSpan Patient = TimeSpan.FromMinutes(2);

    public LeavingPushTests()
    {
        _remote = Path.Combine(_dir, "remote.git");
        Git(_dir, "init", "-q", "--bare", "-b", "main", _remote);
        _pc = Path.Combine(_dir, "Site");
        Git(_dir, "clone", "-q", _remote, _pc);
        Commit(_pc, "a.txt");
        Git(_pc, "push", "-q", "origin", "main");
        File.AppendAllText(Path.Combine(_pc, ".git", "info", "exclude"), "\n.claude/worktrees/\n"); // as card agents are told to
    }

    void Commit(string repo, string file)
    {
        File.WriteAllText(Path.Combine(repo, file), file);
        Git(repo, "add", "."); Git(repo, "commit", "-q", "-m", file);
    }

    /// <summary>A card branch with one commit, made in a worktree as a card agent makes it (no upstream).</summary>
    void CardBranch(string branch)
    {
        var tree = Path.Combine(_pc, ".claude", "worktrees", branch);
        Git(_pc, "worktree", "add", "-q", tree, "-b", branch, "HEAD");
        Commit(tree, branch + ".txt");
    }

    string RemoteHas(string branch) => Git(_remote, "rev-parse", "--verify", "--quiet", $"refs/heads/{branch}").Trim();
    string Head(string branch) => Git(_pc, "rev-parse", $"refs/heads/{branch}").Trim();

    LeavingState State(CommitRule? rule, params string[] cards) =>
        new("site", [LeavingRepo.Read(_pc, rule, GitRunner.Default.Git, cards)], OtherMachine: "the Mac");

    [Fact]
    public void A_push_repo_is_pushed_and_its_findings_go()
    {
        CardBranch("lea-0002");
        Commit(_pc, "b.txt");
        var state = State(CommitRule.Push, "lea-0002");
        Assert.Equal([LeavingKind.Unpushed, LeavingKind.CardBranch], LeavingCheck.Check(state).Select(f => f.Kind));

        var result = LeavingCheck.Push(state, account: null, Darg.Core.Git.Adapters.HubClis.Real, Patient, visibility: RepoVisibility.Private);

        Assert.Empty(result.Findings);
        Assert.Equal([new LeavingPushed(_pc, "main", "origin/main", 1), new LeavingPushed(_pc, "lea-0002", "origin/lea-0002", 1)], result.Pushed);
        Assert.Equal(Head("main"), RemoteHas("main"));
        Assert.Equal(Head("lea-0002"), RemoteHas("lea-0002"));
    }

    [Theory]
    [InlineData(CommitRule.Commit)]
    [InlineData(CommitRule.Ask)]
    [InlineData(CommitRule.Never)]
    [InlineData(null)]
    public void A_repo_whose_rule_is_not_push_is_left_alone_and_reported(CommitRule? rule)
    {
        var before = RemoteHas("main");
        Commit(_pc, "b.txt");
        CardBranch("lea-0002");

        var result = LeavingCheck.Push(State(rule, "lea-0002"), account: null, Darg.Core.Git.Adapters.HubClis.Real, Patient, visibility: RepoVisibility.Private);

        Assert.Empty(result.Pushed);
        Assert.Equal(before, RemoteHas("main"));
        Assert.Equal("", RemoteHas("lea-0002"));
        Assert.Equal([LeavingKind.Unpushed, LeavingKind.CardBranch], result.Findings.Select(f => f.Kind));
        Assert.All(result.Findings, f => Assert.False(f.FixableByPush));
    }

    [Fact]
    public void A_remote_that_moved_on_is_a_finding_not_a_force()
    {
        var mac = Path.Combine(_dir, "Mac");
        Git(_dir, "clone", "-q", _remote, mac);
        Commit(mac, "from-the-mac.txt");
        Git(mac, "push", "-q", "origin", "main");
        var theirs = RemoteHas("main");
        Commit(_pc, "b.txt"); // the PC hasn't fetched: it doesn't know it is behind

        var result = LeavingCheck.Push(State(CommitRule.Push), account: null, Darg.Core.Git.Adapters.HubClis.Real, Patient);

        Assert.Empty(result.Pushed);
        Assert.Equal(theirs, RemoteHas("main")); // never forced over
        var f = Assert.Single(result.Findings); // stands in for the unpushed line
        Assert.Equal(LeavingKind.Behind, f.Kind);
        Assert.Equal("main", f.Branch);
        Assert.False(f.FixableByPush);
        Assert.Equal("Site: origin/main has moved on since this machine last fetched, so main's 1 commit couldn't be pushed; pull and merge, then push, or the Mac won't have it.", f.Sentence);
    }

    [Fact]
    public void A_remote_that_does_not_answer_in_time_is_offline()
    {
        // the remote's hook holds the push past the wait, then lets it through: a push that isn't ended lands on the remote
        // (its msys sleep outlives the kill, so keep it short)
        var hook = Path.Combine(_remote, "hooks", "pre-receive");
        File.WriteAllText(hook, "#!/bin/sh\nsleep 15\n");
        CardBranch("lea-0002");
        Commit(_pc, "b.txt");
        var before = RemoteHas("main");
        var state = State(CommitRule.Push, "lea-0002");

        // WOR-0371: no bound on the whole call's time. Under a loaded suite (commit at 87%) every git start takes seconds,
        // and the dozen around the push (and, timed before, reading the state) took 28.9 s with the push itself ended at
        // its wait. What's meant is checked instead: one push, ended, and none to the remote that didn't answer.
        GitRunner.Started = [];
        GitRunner.Processes = [];
        LeavingPushResult result;
        List<string[]> started;
        List<(int Pid, DateTime Start, string[] Args)> processes;
        try
        {
            result = LeavingCheck.Push(state, account: null, Darg.Core.Git.Adapters.HubClis.Real, TimeSpan.FromSeconds(2), RepoVisibility.Private);
            (started, processes) = (GitRunner.Started, GitRunner.Processes);
        }
        finally { GitRunner.Started = null; GitRunner.Processes = null; }

        Assert.Single(started, a => a.Contains("push")); // the card branch isn't tried once origin is offline
        var push = Assert.Single(processes, p => p.Args.Contains("push"));
        Assert.True(Ended(push.Pid, push.Start, TimeSpan.FromSeconds(10)), "the push that didn't answer is still running");
        Assert.Empty(result.Pushed);
        Assert.Equal([LeavingKind.Offline, LeavingKind.Offline], result.Findings.Select(f => f.Kind));
        Assert.Equal(["main", "lea-0002"], result.Findings.Select(f => f.Branch));
        Assert.All(result.Findings, f => Assert.True(f.FixableByPush)); // pushing again later may work
        Assert.Equal("Site: offline: origin/main didn't answer in 2 seconds, so main's 1 commit is still only here.", result.Findings[0].Sentence);
        Assert.Equal(before, RemoteHas("main"));
        Assert.Equal("Site: offline: origin/lea-0002 had already failed to answer, so lea-0002's 1 commit is still only here.", result.Findings[1].Sentence);
    }

    [Fact]
    public void A_remote_that_cannot_be_reached_is_offline()
    {
        Git(_pc, "remote", "set-url", "origin", "https://127.0.0.1:1/nobody/site.git");
        Commit(_pc, "b.txt");

        var result = LeavingCheck.Push(State(CommitRule.Push), account: null, Darg.Core.Git.Adapters.HubClis.Real, TimeSpan.FromSeconds(30));

        var f = Assert.Single(result.Findings);
        Assert.Equal(LeavingKind.Offline, f.Kind);
        Assert.StartsWith("Site: offline: couldn't reach origin/main (", f.Sentence);
    }

    [Fact]
    public void A_hook_refusing_the_push_is_a_finding()
    {
        File.WriteAllText(Path.Combine(_remote, "hooks", "pre-receive"), "#!/bin/sh\necho 'no pushes today' >&2\nexit 1\n");
        Commit(_pc, "b.txt");

        var result = LeavingCheck.Push(State(CommitRule.Push), account: null, Darg.Core.Git.Adapters.HubClis.Real, Patient);

        var f = Assert.Single(result.Findings);
        Assert.Equal(LeavingKind.PushRejected, f.Kind);
        Assert.Equal("Site: pushing main to origin/main was refused ([remote rejected] (pre-receive hook declined)), so its 1 commit won't reach the Mac.", f.Sentence);
    }

    [Fact]
    public void A_card_branch_with_nowhere_safe_to_go_is_reported_not_pushed()
    {
        CardBranch("lea-0002");

        var unknown = LeavingCheck.Push(State(CommitRule.Push, "lea-0002"), account: null, Darg.Core.Git.Adapters.HubClis.Real, Patient, visibility: RepoVisibility.Unknown);
        var f = Assert.Single(unknown.Findings);
        Assert.Equal((LeavingKind.PushRejected, "lea-0002", false), (f.Kind, f.Branch, f.FixableByPush));
        Assert.Contains("couldn't tell whether the repo's origin is private", f.Sentence);

        var open = LeavingCheck.Push(State(CommitRule.Push, "lea-0002"), account: null, Darg.Core.Git.Adapters.HubClis.Real, Patient, visibility: RepoVisibility.Public);
        Assert.Contains("never goes to the public one", Assert.Single(open.Findings).Sentence);
        Assert.Equal("", RemoteHas("lea-0002"));
    }

    [Fact]
    public void A_card_branch_with_its_own_upstream_goes_there()
    {
        CardBranch("lea-0002");
        Git(_pc, "push", "-q", "origin", "lea-0002:card/lea-0002");
        Git(_pc, "branch", "--set-upstream-to", "origin/card/lea-0002", "lea-0002");
        Commit(Path.Combine(_pc, ".claude", "worktrees", "lea-0002"), "more.txt");

        var result = LeavingCheck.Push(State(CommitRule.Push, "lea-0002"), account: null, Darg.Core.Git.Adapters.HubClis.Real, Patient, visibility: RepoVisibility.Unknown);

        Assert.Empty(result.Findings);
        Assert.Equal([new LeavingPushed(_pc, "lea-0002", "origin/card/lea-0002", 1)], result.Pushed);
        Assert.Equal(Head("lea-0002"), RemoteHas("card/lea-0002"));
        Assert.Equal("", RemoteHas("lea-0002"));
    }

    [Theory]
    [InlineData(1, "", "fatal: Authentication failed for 'https://github.com/a/b.git/'", LeavingCheck.PushOutcome.SignIn)]
    [InlineData(128, "", "fatal: could not read Username for 'https://github.com': terminal prompts disabled", LeavingCheck.PushOutcome.SignIn)]
    [InlineData(128, "", "git@github.com: Permission denied (publickey).\r\nfatal: Could not read from remote repository.", LeavingCheck.PushOutcome.SignIn)]
    [InlineData(128, "", "remote: Write access to repository not granted.\nfatal: unable to access 'https://github.com/a/b.git/': The requested URL returned error: 403", LeavingCheck.PushOutcome.SignIn)]
    [InlineData(128, "", "fatal: unable to access 'https://github.com/a/b.git/': Could not resolve host: github.com", LeavingCheck.PushOutcome.Offline)]
    [InlineData(128, "", "ssh: Could not resolve hostname github.com: No such host is known.\r\nfatal: Could not read from remote repository.", LeavingCheck.PushOutcome.Offline)]
    [InlineData(128, "", "fatal: unable to access 'https://github.com/a/b.git/': Failed to connect to github.com port 443 after 21 ms: Couldn't connect to server", LeavingCheck.PushOutcome.Offline)]
    [InlineData(1, "To x\n!\trefs/heads/main:refs/heads/main\t[rejected] (fetch first)\nDone", "error: failed to push some refs", LeavingCheck.PushOutcome.Behind)]
    [InlineData(1, "To x\n!\trefs/heads/main:refs/heads/main\t[rejected] (non-fast-forward)\nDone", "", LeavingCheck.PushOutcome.Behind)]
    [InlineData(1, "To x\n!\trefs/heads/main:refs/heads/main\t[remote rejected] (protected branch hook declined)\nDone", "", LeavingCheck.PushOutcome.Rejected)]
    [InlineData(1, "", "error: failed to push some refs to 'x'", LeavingCheck.PushOutcome.Rejected)]
    [InlineData(0, "To x\n \trefs/heads/main:refs/heads/main\t1a..2b\nDone", "", LeavingCheck.PushOutcome.Pushed)]
    [InlineData(0, "To x\n=\trefs/heads/main:refs/heads/main\t[up to date]\nDone", "", LeavingCheck.PushOutcome.Pushed)]
    public void A_push_reply_is_read_into_its_outcome(int code, string output, string error, LeavingCheck.PushOutcome outcome) =>
        Assert.Equal(outcome, LeavingCheck.Outcome(new GitReply(code, output, error)));

    [Fact]
    public void A_timed_out_reply_is_offline() =>
        Assert.Equal(LeavingCheck.PushOutcome.Offline, LeavingCheck.Outcome(new GitReply(-1, "", "git took too long", TimedOut: true)));

    static string Git(string cwd, params string[] args)
    {
        var (o, e, code) = BoundedGit.Git(cwd, args, before: new[] { "-c", "user.name=t", "-c", "user.email=t@example.com" });
        if (code != 0 && !(args.Length > 0 && args[0] == "rev-parse" && args.Contains("--quiet")))
            throw new InvalidOperationException($"git {string.Join(' ', args)}: {e}");
        return o;
    }

    /// <summary>Process <paramref name="pid"/>, started at <paramref name="start"/>, has ended within <paramref name="within"/>
    /// (a kill takes a moment to land). Another process given the id since doesn't count as it.</summary>
    static bool Ended(int pid, DateTime start, TimeSpan within)
    {
        var clock = Stopwatch.StartNew();
        while (true)
        {
            try
            {
                using var p = Process.GetProcessById(pid);
                if (p.HasExited || p.StartTime != start) return true;
            }
            catch (ArgumentException) { return true; } // no such process now
            catch (InvalidOperationException) { return true; }
            if (clock.Elapsed > within) return false;
            Thread.Sleep(100);
        }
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
