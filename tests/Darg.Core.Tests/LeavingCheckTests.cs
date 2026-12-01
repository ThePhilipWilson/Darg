using System.Diagnostics;
using Darg.Core;

namespace Darg.Core.Tests;

/// <summary>LEA-0001: the leaving check's report, built from fake repo statuses, rules, agents and .darg state.</summary>
public sealed class LeavingCheckTests
{
    const string Repo = "D:/code/Site";
    static readonly IReadOnlyDictionary<string, string> NoChanges = new Dictionary<string, string>();

    static RepoStatus Clean(string branch = "main", string? upstream = "origin/main", int ahead = 0, IReadOnlyDictionary<string, string>? changed = null) =>
        new(branch, ahead, 0, changed ?? NoChanges, upstream);

    static LeavingRepo RepoWith(RepoStatus? status = null, CommitRule? rule = CommitRule.Push, string[]? remotes = null,
        int? headUnpushed = 0, params LeavingBranch[] cards) =>
        new(Repo, status ?? Clean(), remotes ?? ["origin"], rule, headUnpushed, cards);

    static List<LeavingFinding> Check(LeavingRepo? repo = null, LeavingAgent[]? agents = null, LeavingDarg? darg = null, string? other = "the Mac") =>
        LeavingCheck.Check(new LeavingState("site", repo is null ? [] : [repo], agents, darg, other));

    static LeavingFinding Only(List<LeavingFinding> findings, LeavingKind kind)
    {
        var f = Assert.Single(findings);
        Assert.Equal(kind, f.Kind);
        Assert.Equal("site", f.Project);
        return f;
    }

    [Fact]
    public void A_clean_project_has_nothing_to_say()
    {
        var findings = LeavingCheck.Check(new LeavingState("site",
            [RepoWith(), RepoWith(Clean("dev", "origin/dev"), CommitRule.Commit, cards: [new LeavingBranch("lea-0001", 0)])],
            [], new LeavingDarg("D:/code/Site/.darg", Synced: true, HasRemote: true), "the Mac"));
        Assert.Empty(findings);
    }

    [Fact]
    public void Uncommitted_files_are_named_and_never_fixable_by_push()
    {
        var changed = new Dictionary<string, string> { ["a.cs"] = " M", ["b.cs"] = "??", ["c.cs"] = "A ", ["d.cs"] = " D" };
        var f = Only(Check(RepoWith(Clean(changed: changed))), LeavingKind.Uncommitted);
        Assert.Equal("Site has 4 uncommitted files (a.cs, b.cs, c.cs and 1 more), which won't reach the Mac until committed and pushed.", f.Sentence);
        Assert.Equal(Repo, f.Repo);
        Assert.False(f.FixableByPush);
    }

    [Fact]
    public void Unpushed_commits_with_a_push_rule_can_be_pushed()
    {
        var f = Only(Check(RepoWith(Clean(ahead: 2))), LeavingKind.Unpushed);
        Assert.Equal("Site: 2 commits on main aren't pushed to origin/main.", f.Sentence);
        Assert.True(f.FixableByPush);
    }

    [Theory]
    [InlineData(CommitRule.Commit, "the commit rule here is commit, so Darg won't push it")]
    [InlineData(CommitRule.Ask, "the commit rule here is ask, so Darg won't push it")]
    [InlineData(CommitRule.Never, "the commit rule here is never, so Darg won't push it")]
    [InlineData(null, "no commit rule lets Darg push here, so pushing is yours")]
    public void A_repo_whose_rule_is_not_push_is_reported_not_pushed(CommitRule? rule, string why)
    {
        var f = Only(Check(RepoWith(Clean(ahead: 1), rule)), LeavingKind.Unpushed);
        Assert.Equal($"Site: 1 commit on main isn't pushed to origin/main; {why}.", f.Sentence);
        Assert.False(f.FixableByPush);

        var card = Only(Check(RepoWith(rule: rule, cards: new LeavingBranch("lea-0001", 3))), LeavingKind.CardBranch);
        Assert.False(card.FixableByPush);
    }

    [Fact]
    public void A_branch_with_no_upstream_and_commits_on_no_remote_is_reported()
    {
        var f = Only(Check(RepoWith(Clean("spike", upstream: null), headUnpushed: 3)), LeavingKind.NoUpstream);
        Assert.Equal("Site: branch spike tracks no remote branch, and 3 commits on it are on no remote, so the Mac won't have it.", f.Sentence);
        Assert.False(f.FixableByPush); // pushing would make it an upstream, which the push step never does

        var unknown = Only(Check(RepoWith(Clean("spike", upstream: null), headUnpushed: null)), LeavingKind.NoUpstream);
        Assert.Equal("Site: branch spike tracks no remote branch, so the Mac won't have it.", unknown.Sentence);
    }

    [Fact]
    public void A_branch_with_no_upstream_but_every_commit_on_a_remote_is_left_out()
    {
        Assert.Empty(Check(RepoWith(Clean("spike", upstream: null), headUnpushed: 0)));
        Assert.Empty(Check(RepoWith(Clean("HEAD (no branch)", upstream: null), headUnpushed: null)));
    }

    [Fact]
    public void A_repo_with_a_rule_and_no_remote_is_reported_once()
    {
        var changed = new Dictionary<string, string> { ["a.cs"] = " M" };
        var f = Only(Check(RepoWith(Clean("main", null, changed: changed), CommitRule.Push, remotes: [], headUnpushed: 4)), LeavingKind.NoRemote);
        Assert.Equal("Site has no remote, so nothing in it can reach the Mac.", f.Sentence);
        Assert.False(f.FixableByPush);
    }

    [Fact]
    public void A_local_repo_with_no_remote_and_no_rule_is_left_out()
    {
        var changed = new Dictionary<string, string> { ["a.cs"] = " M" };
        Assert.Empty(Check(RepoWith(Clean("main", null, changed: changed), rule: null, remotes: [], headUnpushed: 4)));
    }

    [Fact]
    public void Unpushed_card_branches_are_reported_and_pushed_ones_are_not()
    {
        var findings = Check(RepoWith(cards: [new LeavingBranch("lea-0001", 2), new LeavingBranch("lea-0002", 0), new LeavingBranch("main", 5)]));
        var f = Only(findings, LeavingKind.CardBranch);
        Assert.Equal("Site: card branch lea-0001 has 2 commits on no remote.", f.Sentence);
        Assert.True(f.FixableByPush);
    }

    [Theory]
    [InlineData(LeavingAgentState.Working, "Engineer on LEA-0001 in Site is mid-turn; leaving anyway ends that turn unfinished.")]
    [InlineData(LeavingAgentState.NeedsYou, "Engineer on LEA-0001 in Site is waiting on your answer, which only this machine can take while its session runs.")]
    [InlineData(LeavingAgentState.CarryOn, "Engineer on LEA-0001 in Site is set to carry on after the usage limit resets, which happens only while Darg runs here.")]
    [InlineData(LeavingAgentState.Waiting, "Engineer on LEA-0001 in Site is waiting to start, and will start only on this machine.")]
    [InlineData(LeavingAgentState.Background, "Engineer on LEA-0001 in Site is waiting on a background task of its own; leaving anyway ends the task and the turn it would start.")]
    public void Live_agents_are_named_with_what_leaving_does(LeavingAgentState state, string sentence)
    {
        var f = Only(Check(agents: [new LeavingAgent("a1", "Engineer", state, "LEA-0001", Repo)]), LeavingKind.LiveAgent);
        Assert.Equal(sentence, f.Sentence);
        Assert.Equal(Repo, f.Repo);
        Assert.False(f.FixableByPush);
    }

    [Fact]
    public void A_chat_agent_has_no_card_or_repo()
    {
        var f = Only(Check(agents: [new LeavingAgent("a2", "Fettle chat", LeavingAgentState.Working)]), LeavingKind.LiveAgent);
        Assert.Equal("Fettle chat is mid-turn; leaving anyway ends that turn unfinished.", f.Sentence);
        Assert.Equal("", f.Repo);
    }

    [Fact]
    public void An_agent_with_a_repo_and_no_card_names_the_repo()
    {
        var f = Only(Check(agents: [new LeavingAgent("a3", "Chat", LeavingAgentState.Working, null, Repo)]), LeavingKind.LiveAgent);
        Assert.Equal("Chat in Site is mid-turn; leaving anyway ends that turn unfinished.", f.Sentence);
    }

    [Fact]
    public void Darg_changes_not_pushed_are_reported_and_pushable_with_a_remote()
    {
        var darg = new LeavingDarg("D:/code/Site/.darg", Synced: true, Changed: 1, Unpushed: 2, HasRemote: true);
        var findings = Check(darg: darg);
        Assert.Equal([LeavingKind.DargUncommitted, LeavingKind.DargUnpushed], findings.Select(f => f.Kind));
        Assert.Equal(".darg has 1 change not yet committed, so the Mac won't have it.", findings[0].Sentence);
        Assert.Equal(".darg has 2 commits not pushed, so the Mac won't have them.", findings[1].Sentence);
        Assert.All(findings, f => Assert.True(f.FixableByPush));
        Assert.All(findings, f => Assert.Equal(darg.Path, f.Repo));
    }

    [Fact]
    public void Darg_with_no_remote_is_reported_but_not_pushable()
    {
        var f = Only(Check(darg: new LeavingDarg("x/.darg", Synced: true, Unpushed: 1)), LeavingKind.DargUnpushed);
        Assert.Equal(".darg has 1 commit not pushed, and the project has no remote to push it to, so the Mac won't have it.", f.Sentence);
        Assert.False(f.FixableByPush);
    }

    [Fact]
    public void A_plain_darg_folder_is_not_synced_yet()
    {
        var f = Only(Check(darg: new LeavingDarg("x/.darg", Synced: false, Changed: 9, HasRemote: true)), LeavingKind.DargNotSynced);
        Assert.Equal(".darg isn't synced yet, so its boards, notes and agents won't reach the Mac.", f.Sentence);
        Assert.False(f.FixableByPush);
    }

    [Fact]
    public void Without_a_machine_name_it_says_the_other_machine()
    {
        var f = Only(Check(darg: new LeavingDarg("x/.darg", Synced: false), other: null), LeavingKind.DargNotSynced);
        Assert.Contains("won't reach the other machine.", f.Sentence);
    }

    [Fact]
    public void Findings_come_repo_by_repo_then_agents_then_darg()
    {
        var changed = new Dictionary<string, string> { ["a.cs"] = " M" };
        var other = new LeavingRepo("D:/code/Workspace", Clean(ahead: 1), ["origin"], CommitRule.Push, 0);
        var findings = LeavingCheck.Check(new LeavingState("site",
            [RepoWith(Clean(ahead: 1, changed: changed), cards: new LeavingBranch("lea-0001", 1)), other],
            [new LeavingAgent("a1", "Engineer", LeavingAgentState.Working)],
            new LeavingDarg("x/.darg", Synced: false)));
        Assert.Equal(
            [LeavingKind.Uncommitted, LeavingKind.Unpushed, LeavingKind.CardBranch, LeavingKind.Unpushed, LeavingKind.LiveAgent, LeavingKind.DargNotSynced],
            findings.Select(f => f.Kind));
        Assert.StartsWith("Workspace:", findings[3].Sentence);
    }

    [Fact]
    public void The_rule_comes_from_the_projects_commit_rules()
    {
        var p = new ProjectConfig { Commits = new() { ["D:/code"] = "commit", ["D:/code/Site"] = "push" } };
        Assert.Equal(CommitRule.Push, LeavingCheck.RuleFor(p, "D:/code/Site"));
        Assert.Equal(CommitRule.Commit, LeavingCheck.RuleFor(p, "D:/code/Workspace"));
        Assert.Null(LeavingCheck.RuleFor(new ProjectConfig(), "D:/code/Site"));
    }

    [Theory]
    [InlineData("## main...origin/main [ahead 2]", "origin/main")]
    [InlineData("## main...origin/main", "origin/main")]
    [InlineData("## feature/x...darg/feature/x [behind 1]", "darg/feature/x")]
    [InlineData("## main", null)]
    [InlineData("## No commits yet on main", null)]
    public void Status_reads_the_upstream(string head, string? upstream) => Assert.Equal(upstream, Darg.Core.Repo.ParseStatus(head + "\0").Upstream);

    [Fact]
    public void Read_takes_a_real_repo_with_a_remote_and_a_card_branch()
    {
        var dir = Directory.CreateTempSubdirectory("darg-leaving-").FullName;
        try
        {
            var remote = Path.Combine(dir, "remote.git");
            var pc = Path.Combine(dir, "Site");
            Git(dir, "init", "-q", "--bare", "-b", "main", remote);
            Git(dir, "clone", "-q", remote, pc);
            Git(pc, "config", "user.email", "t@example.com"); Git(pc, "config", "user.name", "t");
            File.WriteAllText(Path.Combine(pc, "a.txt"), "one");
            Git(pc, "add", "."); Git(pc, "commit", "-q", "-m", "one"); Git(pc, "push", "-q", "origin", "main");

            Git(pc, "branch", "lea-0001");
            Git(pc, "checkout", "-q", "lea-0001");
            File.WriteAllText(Path.Combine(pc, "b.txt"), "two");
            Git(pc, "add", "."); Git(pc, "commit", "-q", "-m", "two");
            Git(pc, "checkout", "-q", "main");
            File.WriteAllText(Path.Combine(pc, "c.txt"), "three");
            Git(pc, "add", "."); Git(pc, "commit", "-q", "-m", "three");
            File.WriteAllText(Path.Combine(pc, "d.txt"), "loose");

            var repo = LeavingRepo.Read(pc, CommitRule.Commit, ["lea-0001", "main", "no-such-branch"]);
            Assert.Equal(["origin"], repo.Remotes);
            Assert.Equal(("main", "origin/main", 1), (repo.Status.Branch, repo.Status.Upstream, repo.Status.Ahead));
            Assert.Equal(1, repo.HeadUnpushed);
            Assert.Equal([new LeavingBranch("lea-0001", 1)], repo.CardBranches);

            var findings = LeavingCheck.Check(new LeavingState("site", [repo]));
            Assert.Equal([LeavingKind.Uncommitted, LeavingKind.Unpushed, LeavingKind.CardBranch], findings.Select(f => f.Kind));
            Assert.All(findings, f => Assert.False(f.FixableByPush));

            Git(pc, "push", "-q", "origin", "lea-0001");
            Assert.Equal(0, Darg.Core.Repo.Unpushed(pc, "lea-0001"));
            Assert.Null(Darg.Core.Repo.Unpushed(pc, "no-such-branch"));
            Assert.Empty(Darg.Core.Repo.Remotes(dir));
        }
        finally { try { Directory.Delete(dir, true); } catch (IOException) { } catch (UnauthorizedAccessException) { } }
    }

    static void Git(string cwd, params string[] args)
    {
        var psi = new ProcessStartInfo("git") { WorkingDirectory = cwd, RedirectStandardOutput = true, RedirectStandardError = true, UseShellExecute = false };
        foreach (var a in args) psi.ArgumentList.Add(a);
        using var p = Process.Start(psi)!;
        p.StandardOutput.ReadToEnd();
        var err = p.StandardError.ReadToEnd();
        p.WaitForExit();
        Assert.True(p.ExitCode == 0, $"git {string.Join(' ', args)}: {err}");
    }
}
