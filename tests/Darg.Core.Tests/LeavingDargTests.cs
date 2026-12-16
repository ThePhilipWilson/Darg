using System.Diagnostics;
using Darg.Core;

namespace Darg.Core.Tests;

/// <summary>LEA-0003: the leaving check reads a project's <c>.darg</c> with plain git on its worktree and pushes it, on a
/// real repo whose <c>.darg</c> is a worktree on an orphan <c>darg</c> branch, with a bare remote.</summary>
public sealed class LeavingDargTests : IDisposable
{
    readonly string _dir = Directory.CreateTempSubdirectory("darg-leaving-").FullName;
    readonly string _remote, _repo, _darg;

    /// <summary>WOR-0414: the wait for each push in tests that aren't about the wait. The product's 15 s (PushWait) is
    /// a remote's time to answer; under a loaded suite a push to a local bare repo took past it and read as offline.</summary>
    static readonly TimeSpan Patient = TimeSpan.FromMinutes(2);

    public LeavingDargTests()
    {
        _remote = Path.Combine(_dir, "remote.git");
        Git(_dir, "init", "-q", "--bare", "-b", "main", _remote);
        _repo = Path.Combine(_dir, "pc", "Repo");
        Git(_dir, "clone", "-q", _remote, _repo);
        Git(_repo, "config", "user.name", "t");
        Git(_repo, "config", "user.email", "t@example.com");
        File.WriteAllText(Path.Combine(_repo, "code.txt"), "code");
        Git(_repo, "add", "."); Git(_repo, "commit", "-q", "-m", "code"); Git(_repo, "push", "-q", "origin", "main");
        _darg = Path.Combine(_repo, ProjectData.FolderName);
        ProjectData.Exclude(_repo);
    }

    /// <summary>Puts <c>.darg</c> on an orphan <c>darg</c> branch in a worktree, as the .darg-on-its-own-branch plan does,
    /// with one card committed; pushed to origin with an upstream, without one (as that plan's push leaves it), or not at all.</summary>
    void Attach(string pushed = "upstream")
    {
        var root = Git(_repo, "commit-tree", "4b825dc642cb6eb9a060e54bf8d69288fbee4904", "-m", "darg").Trim();
        Git(_repo, "branch", "darg", root);
        Git(_repo, "worktree", "add", "-q", _darg, "darg");
        WriteCard("LEA-0001 - First card.md");
        Git(_darg, "add", "."); Git(_darg, "commit", "-q", "-m", "first card");
        if (pushed == "upstream") Git(_darg, "push", "-q", "-u", "origin", "darg");
        else if (pushed == "plain") Git(_darg, "push", "-q", "origin", "refs/heads/darg:refs/heads/darg");
    }

    void WriteCard(string name, string text = "a card")
    {
        var folder = Path.Combine(_darg, "tasks", "Main", "items");
        Directory.CreateDirectory(folder);
        File.WriteAllText(Path.Combine(folder, name), text);
    }

    /// <summary>One commit on the darg branch not pushed, and one card changed and not committed.</summary>
    void ChangeAndCommitOne()
    {
        WriteCard("LEA-0002 - Second card.md");
        Git(_darg, "add", "."); Git(_darg, "commit", "-q", "-m", "second card");
        WriteCard("LEA-0001 - First card.md", "moved to In Progress");
    }

    string RemoteDarg() => Git(_remote, "rev-parse", "--verify", "--quiet", "refs/heads/darg").Trim();

    static List<LeavingFinding> Check(LeavingDarg darg) => LeavingCheck.Check(new LeavingState("proj", [], null, darg, "the Mac"));

    [Fact]
    public void A_worktree_with_a_change_and_an_unpushed_commit_reports_both_and_pushes_after_the_step()
    {
        Attach();
        ChangeAndCommitOne();

        var darg = LeavingDarg.Read(_darg);
        Assert.Equal(new LeavingDarg(_darg, Synced: true, Changed: 1, Unpushed: 1, HasRemote: true), darg);
        var findings = Check(darg);
        Assert.Equal([LeavingKind.DargUncommitted, LeavingKind.DargUnpushed], findings.Select(f => f.Kind));
        Assert.All(findings, f => Assert.True(f.FixableByPush));

        var pushed = LeavingDargStep.Push(_darg, Darg.Core.Git.Adapters.HubClis.Real, wait: Patient);

        Assert.True(pushed.Done, pushed.Note);
        Assert.Equal("Pushed .darg to origin/darg.", pushed.Note);
        Assert.Equal(new LeavingDarg(_darg, Synced: true, Changed: 0, Unpushed: 0, HasRemote: true), pushed.After);
        Assert.Empty(Check(pushed.After));
        Assert.Equal(Git(_darg, "rev-parse", "HEAD").Trim(), RemoteDarg());
        Assert.Equal("moved to In Progress", Git(_remote, "show", "darg:tasks/Main/items/LEA-0001 - First card.md"));
    }

    [Fact]
    public async Task The_push_waits_for_an_auto_sync_round_holding_the_sync_lock()
    {
        Attach();
        ChangeAndCommitOne();
        var before = RemoteDarg();

        // an auto-sync round has the worktree: the push takes its turn after it, so neither commits under the other
        var round = SyncLock.Take(_darg, TimeSpan.FromSeconds(5));
        Assert.NotNull(round);
        // WOR-0414: on a thread of its own, started before the look, and given minutes once let go: under a loaded suite
        // a pool thread started late (so the look below proved nothing) and its commit and push took past 30 s
        using var started = new ManualResetEventSlim();
        var push = Task.Factory.StartNew(() => { started.Set(); return LeavingDargStep.Push(_darg, Darg.Core.Git.Adapters.HubClis.Real, wait: Patient); },
            CancellationToken.None, TaskCreationOptions.LongRunning, TaskScheduler.Default);
        Assert.True(started.Wait(TimeSpan.FromMinutes(1)), "the push's thread never started");
        await Task.Delay(1500);
        Assert.False(push.IsCompleted, "the push went ahead while a round held .darg");
        Assert.Equal(before, RemoteDarg());

        round.Dispose();
        var pushed = await push.WaitAsync(TimeSpan.FromMinutes(3));
        Assert.True(pushed.Done, pushed.Note);
        Assert.Equal(Git(_darg, "rev-parse", "HEAD").Trim(), RemoteDarg());
        Assert.Empty(Check(pushed.After));
        using var again = SyncLock.Take(_darg, TimeSpan.Zero);
        Assert.NotNull(again); // the push let the lock go
    }

    [Fact]
    public void A_branch_pushed_without_an_upstream_goes_back_to_the_remote_that_has_it()
    {
        Attach(pushed: "plain");
        ChangeAndCommitOne();
        Assert.True(LeavingDarg.Read(_darg).HasRemote);

        var pushed = LeavingDargStep.Push(_darg, Darg.Core.Git.Adapters.HubClis.Real, wait: Patient);

        Assert.True(pushed.Done, pushed.Note);
        Assert.Equal(Git(_darg, "rev-parse", "HEAD").Trim(), RemoteDarg());
        Assert.Empty(Check(pushed.After));
    }

    [Fact]
    public void A_plain_darg_folder_is_not_synced_yet_and_nothing_runs_in_it()
    {
        Directory.CreateDirectory(_darg);
        WriteCard("LEA-0001 - First card.md");
        File.WriteAllText(Path.Combine(_repo, "code.txt"), "half done");
        var head = Git(_repo, "rev-parse", "HEAD").Trim();

        var darg = LeavingDarg.Read(_darg);
        Assert.Equal(new LeavingDarg(_darg, Synced: false), darg);
        var f = Assert.Single(Check(darg));
        Assert.Equal(LeavingKind.DargNotSynced, f.Kind);
        Assert.Equal(".darg isn't synced yet, so its boards, notes and agents won't reach the Mac.", f.Sentence);

        var pushed = LeavingDargStep.Push(_darg, Darg.Core.Git.Adapters.HubClis.Real, wait: Patient);
        Assert.False(pushed.Done);
        Assert.Contains("isn't synced yet", pushed.Note);
        // git in a plain .darg would have read, and committed, the code repo around it
        Assert.Equal(head, Git(_repo, "rev-parse", "HEAD").Trim());
        Assert.Contains("code.txt", Git(_repo, "status", "--porcelain"));
        Assert.Equal("", RemoteDarg());
    }

    [Fact]
    public void A_missing_darg_folder_is_not_synced_yet_without_error()
    {
        var darg = LeavingDarg.Read(Path.Combine(_dir, "nowhere", ".darg"));
        Assert.False(darg.Synced);
        Assert.Equal(LeavingKind.DargNotSynced, Assert.Single(Check(darg)).Kind);
        Assert.False(LeavingDargStep.Push(darg.Path, Darg.Core.Git.Adapters.HubClis.Real, wait: Patient).Done);
    }

    [Fact]
    public void A_branch_never_pushed_is_reported_and_the_step_picks_no_remote_for_it()
    {
        Attach(pushed: "none");
        WriteCard("LEA-0002 - Second card.md");

        var darg = LeavingDarg.Read(_darg);
        Assert.Equal(new LeavingDarg(_darg, Synced: true, Changed: 1, Unpushed: 2, HasRemote: false), darg);
        var findings = Check(darg);
        Assert.Equal([LeavingKind.DargUncommitted, LeavingKind.DargUnpushed], findings.Select(f => f.Kind));
        Assert.All(findings, f => Assert.False(f.FixableByPush));
        Assert.Contains("its branch has no remote to push to", findings[1].Sentence);

        var pushed = LeavingDargStep.Push(_darg, Darg.Core.Git.Adapters.HubClis.Real, wait: Patient);

        Assert.False(pushed.Done);
        Assert.Contains("never been pushed anywhere", pushed.Note);
        // origin could be a public repo's: the darg branch must not land there, nor be committed for a push that won't happen
        Assert.Equal("", RemoteDarg());
        Assert.Equal(1, LeavingDarg.Read(_darg).Changed);
    }

    [Fact]
    public void The_commit_message_carries_counts_only_never_a_card_title()
    {
        Attach();
        WriteCard("LEA-0009 - Secret Name of a game.md", "Secret Name of a game");
        WriteCard("LEA-0001 - First card.md", "changed");

        var pushed = LeavingDargStep.Push(_darg, Darg.Core.Git.Adapters.HubClis.Real, wait: Patient);

        Assert.True(pushed.Done, pushed.Note);
        var message = Git(_darg, "log", "-1", "--format=%B").Trim();
        Assert.Equal(LeavingDargStep.Message(2), message);
        Assert.Equal("Darg: 2 changes to .darg, committed before leaving this machine", message);
        Assert.DoesNotContain("Secret", message);
        Assert.DoesNotContain("LEA-", message);
    }

    [Fact]
    public void Auto_syncs_push_now_takes_over_when_handed_in()
    {
        Attach();
        ChangeAndCommitOne();
        var remoteBefore = RemoteDarg();
        string? asked = null;

        var pushed = LeavingDargStep.Push(_darg, Darg.Core.Git.Adapters.HubClis.Real, pushNow: folder =>
        {
            asked = folder;
            Git(folder, "add", "-A"); Git(folder, "commit", "-q", "-m", "Darg: 1 card moved");
            Git(folder, "push", "-q");
            return (true, "synced");
        });

        Assert.Equal(_darg, asked);
        Assert.True(pushed.Done);
        Assert.Equal("synced", pushed.Note);
        Assert.Equal("Darg: 1 card moved", Git(_darg, "log", "-1", "--format=%s").Trim());
        Assert.NotEqual(remoteBefore, RemoteDarg());
        Assert.Empty(Check(pushed.After));
    }

    [Fact]
    public void A_push_the_remote_refuses_is_a_note_and_the_finding_stays()
    {
        Attach();
        // the other machine pushed first
        var mac = Path.Combine(_dir, "mac", "Repo");
        Git(_dir, "clone", "-q", "-b", "darg", _remote, mac);
        File.WriteAllText(Path.Combine(mac, "from-the-mac.md"), "mac");
        Git(mac, "add", "."); Git(mac, "-c", "user.name=t", "-c", "user.email=t@example.com", "commit", "-q", "-m", "mac");
        Git(mac, "push", "-q", "origin", "darg");
        ChangeAndCommitOne();

        var pushed = LeavingDargStep.Push(_darg, Darg.Core.Git.Adapters.HubClis.Real, wait: Patient);

        Assert.False(pushed.Done);
        Assert.StartsWith("Couldn't push .darg to origin/darg:", pushed.Note);
        Assert.Equal(LeavingCheck.PushOutcome.Behind, pushed.Outcome);
        Assert.Equal(new LeavingDarg(_darg, Synced: true, Changed: 0, Unpushed: 2, HasRemote: true), pushed.After);
        Assert.Equal([LeavingKind.DargUnpushed], Check(pushed.After).Select(f => f.Kind));
    }

    [Fact]
    public void An_unreachable_remote_is_a_note_not_an_exception()
    {
        Attach();
        ChangeAndCommitOne();
        Git(_repo, "remote", "set-url", "origin", Path.Combine(_dir, "gone.git"));

        var pushed = LeavingDargStep.Push(_darg, Darg.Core.Git.Adapters.HubClis.Real, wait: Patient);

        Assert.False(pushed.Done);
        Assert.StartsWith("Couldn't push .darg to origin/darg:", pushed.Note);
        Assert.NotEqual(LeavingCheck.PushOutcome.Pushed, pushed.Outcome);
        Assert.Equal(2, pushed.After.Unpushed);
    }

    [Fact]
    public void The_check_s_push_step_pushes_darg_and_its_lines_go()
    {
        Attach();
        ChangeAndCommitOne();
        var state = new LeavingState("proj", [], null, LeavingDarg.Read(_darg), "the Mac");
        Assert.Equal([LeavingKind.DargUncommitted, LeavingKind.DargUnpushed], LeavingCheck.Check(state).Select(f => f.Kind));

        var result = LeavingCheck.Push(state, account: null, Darg.Core.Git.Adapters.HubClis.Real, Patient);

        Assert.Empty(result.Findings);
        var p = Assert.Single(result.Pushed);
        Assert.Equal((_darg, "darg", "origin/darg", 2), (p.Repo, p.Branch, p.To, p.Commits));
        Assert.Equal(Git(_darg, "rev-parse", "HEAD").Trim(), RemoteDarg());
    }

    [Fact]
    public void In_the_check_s_push_step_a_refused_darg_push_stands_in_for_its_unpushed_line()
    {
        Attach();
        var mac = Path.Combine(_dir, "mac", "Repo");
        Git(_dir, "clone", "-q", "-b", "darg", _remote, mac);
        File.WriteAllText(Path.Combine(mac, "from-the-mac.md"), "mac");
        Git(mac, "add", "."); Git(mac, "commit", "-q", "-m", "mac");
        Git(mac, "push", "-q", "origin", "darg");
        ChangeAndCommitOne();

        var result = LeavingCheck.Push(new LeavingState("proj", [], null, LeavingDarg.Read(_darg), "the Mac"), account: null, Darg.Core.Git.Adapters.HubClis.Real, Patient);

        Assert.Empty(result.Pushed);
        var f = Assert.Single(result.Findings);
        Assert.Equal(LeavingKind.Behind, f.Kind);
        Assert.Equal(_darg, f.Repo);
        Assert.StartsWith(".darg: origin/darg has moved on", f.Sentence);
    }

    [Fact]
    public void The_check_s_push_step_leaves_a_plain_darg_alone()
    {
        Directory.CreateDirectory(_darg);
        WriteCard("LEA-0001 - First card.md");
        var plain = LeavingCheck.Push(new LeavingState("proj", [], null, LeavingDarg.Read(_darg)), account: null, Darg.Core.Git.Adapters.HubClis.Real, Patient);
        Assert.Equal([LeavingKind.DargNotSynced], plain.Findings.Select(f => f.Kind));
        Assert.Empty(plain.Pushed);
    }

    static string Git(string cwd, params string[] args)
    {
        var (o, e, code) = BoundedGit.Git(cwd, args, before: new[] { "-c", "user.name=t", "-c", "user.email=t@example.com" });
        if (code != 0 && !(args.Length > 1 && args[0] == "rev-parse" && args[1] == "--verify"))
            throw new InvalidOperationException($"git {string.Join(' ', args)}: {e}");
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
