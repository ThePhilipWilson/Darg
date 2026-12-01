namespace Darg.Core;

/// <summary>What kind of thing won't reach the other machine (the leaving check, docs/design/leaving-check.md).</summary>
public enum LeavingKind
{
    /// <summary>Changed or untracked files in a repo: Darg never commits them, so they stay here.</summary>
    Uncommitted,
    /// <summary>Commits on the checked-out branch that its upstream doesn't have.</summary>
    Unpushed,
    /// <summary>The checked-out branch tracks no remote branch and holds commits no remote has.</summary>
    NoUpstream,
    /// <summary>A repo the project has a commit rule for, with no remote at all.</summary>
    NoRemote,
    /// <summary>A card's branch (an agent's worktree) with commits no remote has.</summary>
    CardBranch,
    /// <summary>An agent mid-turn, waiting on the person, set to carry on after a usage reset, or waiting to start.</summary>
    LiveAgent,
    /// <summary>The project's <c>.darg</c> is a plain folder, not the synced worktree.</summary>
    DargNotSynced,
    /// <summary>Changes in the <c>.darg</c> worktree not committed to its branch.</summary>
    DargUncommitted,
    /// <summary>Commits on the <c>.darg</c> branch not pushed.</summary>
    DargUnpushed,
}

/// <summary>One thing that won't be on the other machine: the project, the repo (its path; an agent's repo or "" for an
/// agent, the <c>.darg</c> folder for its lines), the kind, a sentence saying it, and whether a push would fix it (only
/// where the repo's commit rule is <c>push</c> and it has a remote; <c>.darg</c> when the project has a remote for it).</summary>
public sealed record LeavingFinding(string Project, string Repo, LeavingKind Kind, string Sentence, bool FixableByPush);

/// <summary>A card's branch in a repo, with how many of its commits no remote has.</summary>
public sealed record LeavingBranch(string Name, int Unpushed);

/// <summary>One repo as the check needs it: git's status, its remotes, the project's commit rule for it (null: none),
/// how many commits on the checked-out branch no remote has (for a branch with no upstream; null: not known) and
/// the card branches to look at.</summary>
public sealed record LeavingRepo(string Path, RepoStatus Status, IReadOnlyList<string> Remotes, CommitRule? Rule,
    int? HeadUnpushed = null, IReadOnlyList<LeavingBranch>? CardBranches = null)
{
    /// <summary>Reads a repo with git: its status, remotes, the checked-out branch's commits on no remote, and each of
    /// <paramref name="cardBranches"/> that exists here and isn't the checked-out one.</summary>
    public static LeavingRepo Read(string path, CommitRule? rule, IEnumerable<string>? cardBranches = null)
    {
        var status = Repo.Status(path);
        var head = status.Detached || status.Branch.Length == 0 ? null : Repo.Unpushed(path, status.Branch);
        var branches = (cardBranches ?? [])
            .Where(b => !string.IsNullOrWhiteSpace(b) && b != status.Branch)
            .Distinct(StringComparer.Ordinal)
            .Select(b => Repo.Unpushed(path, b) is { } n ? new LeavingBranch(b, n) : null)
            .OfType<LeavingBranch>().ToList();
        return new LeavingRepo(path, status, Repo.Remotes(path), rule, head, branches);
    }
}

/// <summary>What a live agent is doing that leaving would cut short: mid-turn (or starting one), waiting on the person,
/// set to carry on after a usage reset, waiting to start under the project's cap, or between turns waiting on a
/// background task of its own that starts its next turn (WOR-0255).</summary>
public enum LeavingAgentState { Working, NeedsYou, CarryOn, Waiting, Background }

/// <summary>An agent as the check sees it: id, the name the list shows, its state, and the card and repo it is on.</summary>
public sealed record LeavingAgent(string Id, string Name, LeavingAgentState State, string? Card = null, string? Repo = null);

/// <summary>The project's <c>.darg</c>: its path, whether it is the synced worktree, changes not committed, commits not
/// pushed, and whether the project has a remote for it.</summary>
public sealed record LeavingDarg(string Path, bool Synced, int Changed = 0, int Unpushed = 0, bool HasRemote = false);

/// <summary>Everything the check reads for one project. <see cref="OtherMachine"/> is how the sentences name where the
/// work is going ("the Mac", <see cref="Machines.Label"/>); null says "the other machine".</summary>
public sealed record LeavingState(string Project, IReadOnlyList<LeavingRepo> Repos, IReadOnlyList<LeavingAgent>? Agents = null,
    LeavingDarg? Darg = null, string? OtherMachine = null);

/// <summary>The leaving check's report (LEA-0001): what in a project won't reach the other machine, from data read
/// beforehand, so it is pure. It pushes nothing and commits nothing; <see cref="LeavingFinding.FixableByPush"/> says
/// what the push step may fix, which is only what the repo's commit rule lets Darg push.</summary>
public static class LeavingCheck
{
    /// <summary>The commit rule the check uses for a repo: the project's rule for that folder, or null for none.</summary>
    public static CommitRule? RuleFor(ProjectConfig project, string repo) => Commits.For(project, repo);

    /// <summary>The findings for one project: each repo's in the order given, then live agents, then <c>.darg</c>.
    /// A clean project gives none.</summary>
    public static List<LeavingFinding> Check(LeavingState state)
    {
        var there = string.IsNullOrWhiteSpace(state.OtherMachine) ? "the other machine" : state.OtherMachine.Trim();
        var list = new List<LeavingFinding>();
        foreach (var repo in state.Repos) list.AddRange(ForRepo(state.Project, repo, there));
        foreach (var agent in state.Agents ?? []) list.Add(ForAgent(state.Project, agent, there));
        if (state.Darg is { } darg) list.AddRange(ForDarg(state.Project, darg, there));
        return list;
    }

    static IEnumerable<LeavingFinding> ForRepo(string project, LeavingRepo repo, string there)
    {
        var name = NameOf(repo.Path);
        LeavingFinding Make(LeavingKind kind, string sentence, bool fixable) => new(project, repo.Path, kind, sentence, fixable);

        if (repo.Remotes.Count == 0)
        {
            // A local-only repo with no rule is one the person never meant to move: saying so every time is crying wolf.
            if (repo.Rule is not null)
                yield return Make(LeavingKind.NoRemote, $"{name} has no remote, so nothing in it can reach {there}.", false);
            yield break;
        }

        var canPush = repo.Rule == CommitRule.Push;
        var s = repo.Status;
        if (s.Changed.Count > 0)
            yield return Make(LeavingKind.Uncommitted,
                $"{name} has {Count(s.Changed.Count, "uncommitted file")} ({Some(s.Changed.Keys)}), which won't reach {there} until committed and pushed.",
                false);

        if (!s.Detached && s.Branch.Length > 0)
        {
            if (s.Upstream is not null && s.Ahead > 0)
                yield return Make(LeavingKind.Unpushed,
                    $"{name}: {Count(s.Ahead, "commit")} on {s.Branch} {(s.Ahead == 1 ? "isn't" : "aren't")} pushed to {s.Upstream}{WhyNot(repo.Rule)}.",
                    canPush);
            else if (s.Upstream is null && repo.HeadUnpushed is not 0)
                yield return Make(LeavingKind.NoUpstream,
                    $"{name}: branch {s.Branch} tracks no remote branch{(repo.HeadUnpushed is { } n ? $", and {Count(n, "commit")} on it {(n == 1 ? "is" : "are")} on no remote" : "")}, so {there} won't have it.",
                    false);
        }

        foreach (var b in repo.CardBranches ?? [])
            if (b.Unpushed > 0 && b.Name != s.Branch)
                yield return Make(LeavingKind.CardBranch,
                    $"{name}: card branch {b.Name} has {Count(b.Unpushed, "commit")} on no remote{WhyNot(repo.Rule)}.",
                    canPush);
    }

    static LeavingFinding ForAgent(string project, LeavingAgent a, string there)
    {
        var on = AgentWhere(a);
        var sentence = a.State switch
        {
            LeavingAgentState.Working => $"{a.Name}{on} is mid-turn; leaving anyway ends that turn unfinished.",
            LeavingAgentState.NeedsYou => $"{a.Name}{on} is waiting on your answer, which only this machine can take while its session runs.",
            LeavingAgentState.CarryOn => $"{a.Name}{on} is set to carry on after the usage limit resets, which happens only while Darg runs here.",
            LeavingAgentState.Background => $"{a.Name}{on} is waiting on a background task of its own; leaving anyway ends the task and the turn it would start.",
            _ => $"{a.Name}{on} is waiting to start, and will start only on this machine.",
        };
        return new LeavingFinding(project, a.Repo ?? "", LeavingKind.LiveAgent, sentence, false);
    }

    /// <summary>Where an agent is, after its name: " on LEA-0004 in Site", " on LEA-0004", " in Site", or nothing.</summary>
    internal static string AgentWhere(LeavingAgent a) =>
        (string.IsNullOrWhiteSpace(a.Card) ? "" : $" on {a.Card}") + (string.IsNullOrWhiteSpace(a.Repo) ? "" : $" in {NameOf(a.Repo)}");

    static IEnumerable<LeavingFinding> ForDarg(string project, LeavingDarg d, string there)
    {
        LeavingFinding Make(LeavingKind kind, string sentence) => new(project, d.Path, kind, sentence, d.Synced && d.HasRemote);
        if (!d.Synced)
        {
            yield return Make(LeavingKind.DargNotSynced, $".darg isn't synced yet, so its boards, notes and agents won't reach {there}.");
            yield break;
        }
        var noRemote = d.HasRemote ? "" : ", and the project has no remote to push it to";
        if (d.Changed > 0)
            yield return Make(LeavingKind.DargUncommitted, $".darg has {Count(d.Changed, "change")} not yet committed{noRemote}, so {there} won't have {(d.Changed == 1 ? "it" : "them")}.");
        if (d.Unpushed > 0)
            yield return Make(LeavingKind.DargUnpushed, $".darg has {Count(d.Unpushed, "commit")} not pushed{noRemote}, so {there} won't have {(d.Unpushed == 1 ? "it" : "them")}.");
    }

    /// <summary>Why a push won't fix it, after the sentence: nothing when the rule lets Darg push.</summary>
    static string WhyNot(CommitRule? rule) => rule switch
    {
        CommitRule.Push => "",
        null => "; no commit rule lets Darg push here, so pushing is yours",
        { } r => $"; the commit rule here is {Commits.Name(r)}, so Darg won't push it",
    };

    static string NameOf(string path)
    {
        var trimmed = path.TrimEnd('/', '\\');
        var name = System.IO.Path.GetFileName(trimmed);
        return name.Length > 0 ? name : trimmed;
    }

    static string Count(int n, string noun) => $"{n} {noun}{(n == 1 ? "" : "s")}";

    /// <summary>The first three files, then how many more.</summary>
    static string Some(IEnumerable<string> files)
    {
        var all = files.ToList();
        var shown = string.Join(", ", all.Take(3));
        return all.Count > 3 ? $"{shown} and {all.Count - 3} more" : shown;
    }
}
