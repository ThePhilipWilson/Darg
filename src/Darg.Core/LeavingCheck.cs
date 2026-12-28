namespace Darg.Core.Git;

public enum LeavingKind
{
    Uncommitted,
    Unpushed,
    NoUpstream,
    NoRemote,
    CardBranch,
    LiveAgent,
    DargNotSynced,
    DargUncommitted,
    DargUnpushed,
    Behind,
    PushRejected,
    SignIn,
    Offline,
}

public sealed record LeavingFinding(string Project, string Repo, LeavingKind Kind, string Sentence, bool FixableByPush, string? Branch = null,
    string? Agent = null);

public sealed record LeavingPushed(string Repo, string Branch, string To, int Commits);

public sealed record LeavingPushResult(List<LeavingFinding> Findings, List<LeavingPushed> Pushed);

public sealed record LeavingBranch(string Name, int Unpushed);

public sealed record LeavingRepo(string Path, RepoStatus Status, IReadOnlyList<string> Remotes, CommitRule? Rule,
    int? HeadUnpushed = null, IReadOnlyList<LeavingBranch>? CardBranches = null)
{
    public static LeavingRepo Read(string path, CommitRule? rule, IGit git, IEnumerable<string>? cardBranches = null)
    {
        var status = Repo.Status(path, git);
        var head = status.Detached || status.Branch.Length == 0 ? null : Repo.Unpushed(path, status.Branch, git);
        var branches = (cardBranches ?? [])
            .Where(b => !string.IsNullOrWhiteSpace(b) && b != status.Branch)
            .Distinct(StringComparer.Ordinal)
            .Select(b => Repo.Unpushed(path, b, git) is { } n ? new LeavingBranch(b, n) : null)
            .OfType<LeavingBranch>().ToList();
        return new LeavingRepo(path, status, Repo.Remotes(path), rule, head, branches);
    }
}

public enum LeavingAgentState { Working, NeedsYou, CarryOn, Waiting, Background }

public sealed record LeavingAgent(string Id, string Name, LeavingAgentState State, string? Card = null, string? Repo = null);

public sealed record LeavingDarg(string Path, bool Synced, int Changed = 0, int Unpushed = 0, bool HasRemote = false)
{
    public static LeavingDarg Read(string folder) => LeavingDargStep.Read(folder);
}

public sealed record LeavingState(string Project, IReadOnlyList<LeavingRepo> Repos, IReadOnlyList<LeavingAgent>? Agents = null,
    LeavingDarg? Darg = null, string? OtherMachine = null);

public static class LeavingCheck
{
    public static CommitRule? RuleFor(ProjectConfig project, string repo) => Commits.For(project, repo);

    public static List<LeavingFinding> Check(LeavingState state)
    {
        var there = string.IsNullOrWhiteSpace(state.OtherMachine) ? "the other machine" : state.OtherMachine.Trim();
        var list = new List<LeavingFinding>();
        foreach (var repo in state.Repos) list.AddRange(ForRepo(state.Project, repo, there));
        foreach (var agent in state.Agents ?? []) list.Add(ForAgent(state.Project, agent));
        if (state.Darg is { } darg) list.AddRange(ForDarg(state.Project, darg, there));
        return list;
    }

    static IEnumerable<LeavingFinding> ForRepo(string project, LeavingRepo repo, string there)
    {
        var name = NameOf(repo.Path);
        LeavingFinding Make(LeavingKind kind, string sentence, bool fixable, string? branch = null) => new(project, repo.Path, kind, sentence, fixable, branch);

        if (repo.Remotes.Count == 0)
        {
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
                    canPush, s.Branch);
            else if (s.Upstream is null && repo.HeadUnpushed is not 0)
                yield return Make(LeavingKind.NoUpstream,
                    $"{name}: branch {s.Branch} tracks no remote branch{(repo.HeadUnpushed is { } n ? $", and {Count(n, "commit")} on it {(n == 1 ? "is" : "are")} on no remote" : "")}, so {there} won't have it.",
                    false, s.Branch);
        }

        foreach (var b in repo.CardBranches ?? [])
            if (b.Unpushed > 0 && b.Name != s.Branch)
                yield return Make(LeavingKind.CardBranch,
                    $"{name}: card branch {b.Name} has {Count(b.Unpushed, "commit")} on no remote{WhyNot(repo.Rule)}.",
                    canPush, b.Name);
    }

    public static readonly TimeSpan PushWait = TimeSpan.FromSeconds(15);

    public static Task<LeavingPushResult> PushAsync(LeavingState state, string? account, IHubCli hub, TimeSpan? wait = null, RepoVisibility? visibility = null,
        Func<string, (bool Done, string Note)>? dargPushNow = null) =>
        Task.Run(() => Push(state, account, hub, wait, visibility, dargPushNow));

    public static LeavingPushResult Push(LeavingState state, string? account, IHubCli hub, TimeSpan? wait = null, RepoVisibility? visibility = null,
        Func<string, (bool Done, string Note)>? dargPushNow = null) =>
        Push(state, account, hub, wait, visibility, dargPushNow, GitRunner.Default.Git);

    public static LeavingPushResult Push(LeavingState state, string? account, IHubCli hub, TimeSpan? wait, RepoVisibility? visibility,
        Func<string, (bool Done, string Note)>? dargPushNow, IGit git)
    {
        var limit = wait ?? PushWait;
        var there = string.IsNullOrWhiteSpace(state.OtherMachine) ? "the other machine" : state.OtherMachine.Trim();
        var pushed = new List<LeavingPushed>();
        var failed = new List<LeavingFinding>();
        var repos = new List<LeavingRepo>();
        foreach (var repo in state.Repos)
        {
            if (repo.Rule != CommitRule.Push || repo.Remotes.Count == 0) { repos.Add(repo); continue; }
            var name = NameOf(repo.Path);
            var offline = new HashSet<string>(StringComparer.Ordinal);
            var any = false;

            void Send(string branch, int commits, string remote, string remoteRef)
            {
                var to = $"{remote}/{(remoteRef.StartsWith("refs/heads/", StringComparison.Ordinal) ? remoteRef["refs/heads/".Length..] : remoteRef)}";
                var reply = offline.Contains(remote) ? null : Repo.Push(repo.Path, remote, branch, remoteRef, account, limit, hub, git);
                var outcome = reply is null ? PushOutcome.Offline : Outcome(reply);
                if (outcome == PushOutcome.Pushed) { pushed.Add(new LeavingPushed(repo.Path, branch, to, commits)); any = true; return; }
                if (outcome == PushOutcome.Offline) offline.Add(remote);
                failed.Add(Failed(state.Project, repo.Path, name, branch, commits, to, there, outcome, reply, limit, account));
            }

            var s = repo.Status;
            if (!s.Detached && s.Branch.Length > 0 && s.Upstream is not null && s.Ahead > 0 && Repo.UpstreamOf(repo.Path, s.Branch) is { } up)
                Send(s.Branch, s.Ahead, up.Remote, up.Ref);

            foreach (var b in repo.CardBranches ?? [])
            {
                if (b.Unpushed <= 0 || b.Name == s.Branch) continue;
                if (Repo.UpstreamOf(repo.Path, b.Name) is { } own) { Send(b.Name, b.Unpushed, own.Remote, own.Ref); continue; }
                var (remote, why) = CardTravel.RemoteFor(repo.Path, visibility ?? CardTravel.VisibilityOf(repo.Path, account, hub, git), repo.Rule, git);
                if (remote is not null) Send(b.Name, b.Unpushed, remote, $"refs/heads/{b.Name}");
                else failed.Add(new LeavingFinding(state.Project, repo.Path, LeavingKind.PushRejected,
                    $"{name}: card branch {b.Name} has {Count(b.Unpushed, "commit")} on no remote, and Darg didn't push it: {why}.", false, b.Name));
            }

            repos.Add(any ? LeavingRepo.Read(repo.Path, repo.Rule, git, (repo.CardBranches ?? []).Select(b => b.Name)) : repo);
        }

        var darg = state.Darg;
        LeavingFinding? dargFailed = null;
        if (darg is { Synced: true } && (dargPushNow is not null || darg is { HasRemote: true } && (darg.Changed > 0 || darg.Unpushed > 0)))
        {
            var step = LeavingDargStep.Push(darg.Path, hub, account, limit, dargPushNow);
            darg = step.After;
            if (step is { Done: true, To: { } to, Commits: > 0 }) pushed.Add(new LeavingPushed(darg.Path, step.Branch, to, step.Commits));
            else if (step is { Outcome: { } o, To: { } at } && o != PushOutcome.Pushed)
                dargFailed = Failed(state.Project, darg.Path, ".darg", step.Branch, step.Commits, at, there, o, step.Reply, limit, account);
        }

        var findings = new List<LeavingFinding>();
        foreach (var repo in repos)
        {
            var mine = failed.Where(f => f.Repo == repo.Path).ToList();
            findings.AddRange(Check(new LeavingState(state.Project, [repo], OtherMachine: state.OtherMachine))
                .Where(f => !(f.Kind is LeavingKind.Unpushed or LeavingKind.CardBranch && mine.Any(x => x.Branch == f.Branch))));
            findings.AddRange(mine);
        }
        findings.AddRange(Check(state with { Repos = [], Darg = darg }).Where(f => !(dargFailed is not null && f.Kind == LeavingKind.DargUnpushed)));
        if (dargFailed is not null) findings.Add(dargFailed);
        return new LeavingPushResult(findings, pushed);
    }

    public enum PushOutcome { Pushed, Behind, Rejected, SignIn, Offline }

    public static PushOutcome Outcome(GitReply reply)
    {
        if (reply.TimedOut) return PushOutcome.Offline;
        var said = reply.Error + "\n" + reply.Output;
        var refused = said.Split('\n').FirstOrDefault(l => l.StartsWith("!\t", StringComparison.Ordinal));
        if (refused is not null)
            return refused.Contains("(fetch first)") || refused.Contains("(non-fast-forward)") || refused.Contains("(stale info)")
                ? PushOutcome.Behind : PushOutcome.Rejected;
        if (reply.Code == 0) return PushOutcome.Pushed;
        if (Has(said, SignInSigns)) return PushOutcome.SignIn;
        if (Has(said, OfflineSigns)) return PushOutcome.Offline;
        if (Has(said, BehindSigns)) return PushOutcome.Behind;
        return PushOutcome.Rejected;
    }

    static readonly string[] SignInSigns =
    [
        "Authentication failed", "could not read Username", "could not read Password", "terminal prompts disabled",
        "Permission denied", "Invalid username or password", "invalid credentials", "returned error: 401", "returned error: 403",
        "Host key verification failed", "Write access to repository not granted",
    ];

    static readonly string[] OfflineSigns =
    [
        "Could not resolve host", "Could not resolve hostname", "Failed to connect", "Connection refused", "Connection timed out",
        "Connection reset", "Network is unreachable", "No route to host", "Operation timed out", "unable to access",
        "Could not read from remote repository", "early EOF", "the remote end hung up unexpectedly", "SSL connect error",
    ];

    static readonly string[] BehindSigns = ["fetch first", "non-fast-forward", "Updates were rejected because"];

    static bool Has(string said, string[] signs) => signs.Any(s => said.Contains(s, StringComparison.OrdinalIgnoreCase));

    static LeavingFinding Failed(string project, string repo, string name, string branch, int commits, string to, string there,
        PushOutcome outcome, GitReply? reply, TimeSpan wait, string? account)
    {
        var them = Count(commits, "commit");
        var (kind, sentence, fixable) = outcome switch
        {
            PushOutcome.Behind => (LeavingKind.Behind,
                $"{name}: {to} has moved on since this machine last fetched, so {branch}'s {them} couldn't be pushed; pull and merge, then push, or {there} won't have {(commits == 1 ? "it" : "them")}.",
                false),
            PushOutcome.SignIn => (LeavingKind.SignIn,
                $"{name}: couldn't sign in to push {branch} to {to}{(account is { Length: > 0 } ? $" as {account}" : "")} ({Why(reply)}), so its {them} won't reach {there}.",
                false),
            PushOutcome.Offline => (LeavingKind.Offline,
                reply is null
                    ? $"{name}: offline: {to} had already failed to answer, so {branch}'s {them} {(commits == 1 ? "is" : "are")} still only here."
                    : reply.TimedOut
                        ? $"{name}: offline: {to} didn't answer in {wait.TotalSeconds:0} seconds, so {branch}'s {them} {(commits == 1 ? "is" : "are")} still only here."
                        : $"{name}: offline: couldn't reach {to} ({Why(reply)}), so {branch}'s {them} {(commits == 1 ? "is" : "are")} still only here.",
                true),
            _ => (LeavingKind.PushRejected, $"{name}: pushing {branch} to {to} was refused ({Why(reply)}), so its {them} won't reach {there}.", false),
        };
        return new LeavingFinding(project, repo, kind, sentence, fixable, branch);
    }

    static string Why(GitReply? reply)
    {
        if (reply is null) return "no answer";
        var lines = (reply.Error + "\n" + reply.Output).Split('\n', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries);
        if (lines.FirstOrDefault(l => l.StartsWith('!')) is { } refused && refused.Split('\t') is { Length: >= 3 } parts)
            return parts[2].Trim();
        return lines.FirstOrDefault(l => !l.StartsWith("hint:", StringComparison.Ordinal) && !l.StartsWith("To ", StringComparison.Ordinal)
                                         && l != "Done" && !l.StartsWith("error: failed to push", StringComparison.Ordinal))
               ?? lines.FirstOrDefault() ?? "git gave no reason";
    }

    static LeavingFinding ForAgent(string project, LeavingAgent a)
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
        return new LeavingFinding(project, a.Repo ?? "", LeavingKind.LiveAgent, sentence, false, Agent: a.Id);
    }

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
        var noRemote = d.HasRemote ? "" : ", and its branch has no remote to push to";
        if (d.Changed > 0)
            yield return Make(LeavingKind.DargUncommitted, $".darg has {Count(d.Changed, "change")} not yet committed{noRemote}, so {there} won't have {(d.Changed == 1 ? "it" : "them")}.");
        if (d.Unpushed > 0)
            yield return Make(LeavingKind.DargUnpushed, $".darg has {Count(d.Unpushed, "commit")} not pushed{noRemote}, so {there} won't have {(d.Unpushed == 1 ? "it" : "them")}.");
    }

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

    static string Some(IEnumerable<string> files)
    {
        var all = files.ToList();
        var shown = string.Join(", ", all.Take(3));
        return all.Count > 3 ? $"{shown} and {all.Count - 3} more" : shown;
    }
}
