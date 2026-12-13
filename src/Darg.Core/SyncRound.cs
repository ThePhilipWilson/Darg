using System.Diagnostics;
using System.Text;

namespace Darg.Core.Sync;

/// <summary>What a round is asked to sync: a folder that is a git worktree (or repo) of its own, the branch it is on, the
/// remote it goes to (null: none, so the round only commits; the <c>.darg</c> feature's <c>DargRemote</c> picks it, never
/// this), the machine committing, and the GitHub account an HTTPS remote signs in as. <see cref="On"/> false (the project's
/// switch in Setup) makes the round do nothing but say so.</summary>
public sealed record SyncRequest(string Folder, string Branch = "darg", string? Remote = null, MachineMark? Machine = null, string? Account = null)
{
    public bool On { get; init; } = true;

    /// <summary>How long a fetch or push may take before it counts as offline (<see cref="DefaultNetworkWait"/> unless set).</summary>
    public TimeSpan NetworkWait { get; init; } = DefaultNetworkWait;

    /// <summary>The <see cref="NetworkWait"/> a request starts with: 30 s. The integration tests' Sandbox raises it, since
    /// their remote is a local bare repo whose fetch ran past 30 s on a machine loaded with other suites and read as offline
    /// (WOR-0338); a remote that is gone still fails at once.</summary>
    public static TimeSpan DefaultNetworkWait { get; set; } = TimeSpan.FromSeconds(30);

    /// <summary>How long to wait for another copy of Darg holding the lock before giving up as syncing.</summary>
    public TimeSpan LockWait { get; init; } = TimeSpan.FromMinutes(3);

    /// <summary>Stands in for <see cref="SyncLock.TakeOverAfter"/> (tests).</summary>
    public TimeSpan? TakeOverAfter { get; init; }

    /// <summary>Runs between the commit and each merge try (0, then 1 on the retry): tests write a file there, as Darg
    /// writing meanwhile would.</summary>
    public Action<int>? BeforeMerge { get; init; }

    /// <summary>Runs once a fetch has brought the remote branch in, before it is merged, given the fetched ref (MER-0007):
    /// a <c>.darg</c>'s round renumbers the cards both machines numbered and commits that (<see cref="BoardSync.BeforeMerge"/>),
    /// answering what it renumbered. An exception stops the round before the merge, saying why.</summary>
    public Func<string, IReadOnlyList<CardRenumbered>>? Clashes { get; init; }

    /// <summary>The commit message for the staged changes (git's status letter and path relative to the folder); null: the
    /// <c>.darg</c> one, <see cref="SyncRound.Message"/>. The settings repo's says which settings changed (PER-0009). Either
    /// way the message goes through <see cref="SyncRound.Refuses"/> before anything is committed.</summary>
    public Func<IReadOnlyList<(char Status, string Path)>, string>? Describe { get; init; }

    /// <summary>WOR-0343: an agent's conversation copy (<see cref="SyncRound.IsConversation"/>) written less than this long
    /// ago stays out of the round's commit, so a turn's few KB of new conversation don't send a fresh 1 to 4 MB blob every
    /// round; the first round after it has been still this long commits it. Null (the default, and every round asked for:
    /// Sync now, closing, the leaving check) commits everything.</summary>
    public TimeSpan? HoldConversations { get; init; }

    /// <summary>The <see cref="Remote"/>'s URL as git uses it (insteadOf applied), when the caller has read it already
    /// (<see cref="DargRemote.Target.Url"/>); null: the round asks git (WOR-0374: one process fewer a round).</summary>
    public string? RemoteUrl { get; init; }

    public CancellationToken Cancel { get; init; }
}

/// <summary>A pull changed files in a synced folder: which, relative to it with forward slashes (AUT-0003). (Merge-safe
/// boards' id check runs before the merge instead, through <see cref="SyncRequest.Clashes"/>.)</summary>
public sealed record SyncPulled(string Folder, IReadOnlyList<string> Files);

/// <summary>How a round went: the state it ended in, the commit message it made (null when nothing was changed here), the
/// files the merge changed, the conflicts it met (both sides kept), and whether the push went. <see cref="Restored"/>: the
/// files a mass deletion took that the round put back from the last commit (DAR-0005), relative with forward slashes.</summary>
public sealed record SyncResult(SyncState State, string? Committed, IReadOnlyList<string> Pulled, IReadOnlyList<SyncConflict> Conflicts, bool Pushed)
{
    public IReadOnlyList<string> Restored { get; init; } = [];

    /// <summary>Cards renumbered before the merge because the other machine had numbered them too (MER-0007).</summary>
    public IReadOnlyList<CardRenumbered> Renumbered { get; init; } = [];
}

/// <summary>One sync round on a folder of its own branch (AUT-0003), safe to run with nobody watching: takes the sync lock
/// (<see cref="SyncLock"/>), commits every change with a message of counts only and a <c>Machine:</c> trailer
/// (<see cref="Message"/>), fetches and merges the remote branch (a merge, not a rebase, unrelated histories allowed),
/// trying once more when Darg wrote a file meanwhile, keeps both sides of every conflicted file (<see cref="SyncConflicts"/>),
/// pushes (never forced; once more after a fetch when the remote moved meanwhile), raises <see cref="Pulled"/> with what
/// the merge changed, and answers a <see cref="SyncState"/>. Every git call runs in the folder, never in a code checkout
/// around it. Blocking: run it off the UI thread.</summary>
public static class SyncRound
{
    /// <summary>A round's merge changed files. Raised after the lock is let go, on the round's thread.</summary>
    public static event Action<SyncPulled>? Pulled;

    /// <summary>The trailer naming the machine that made a commit (the Sync panel says whose version is whose from it).</summary>
    public const string MachineTrailer = "Machine";

    public static SyncResult Run(SyncRequest r)
    {
        if (!r.On) return Done(SyncState.Off("sync is switched off for this project"));
        if (!ProjectData.IsSynced(r.Folder)) return Done(SyncState.Off("this folder isn't on its own branch yet"));
        var machine = r.Machine ?? Machines.This();

        SyncResult result;
        using (var held = SyncLock.Take(r.Folder, r.LockWait, r.TakeOverAfter, cancel: r.Cancel))
        {
            if (held is null)
                return Done(new SyncState(SyncKind.Syncing, DateTimeOffset.Now, Ahead(r), Conflicts(r.Folder), "another copy of Darg is syncing this folder"));
            var restored = new List<string>();
            var renumbered = new List<CardRenumbered>();
            result = Locked(r, machine, restored, renumbered);
            if (restored.Count > 0) result = result with { Restored = restored, State = result.State with { Restored = restored.Count } };
            if (renumbered.Count > 0) result = result with { Renumbered = renumbered };
        }
        if (result.Pulled.Count > 0) Pulled?.Invoke(new SyncPulled(r.Folder, result.Pulled));
        return result;
    }

    static SyncResult Done(SyncState s) => new(s, null, [], [], false);

    static SyncResult Locked(SyncRequest r, MachineMark machine, List<string> restored, List<CardRenumbered> renumbered)
    {
        var f = r.Folder;
        // a git ended mid-write (Darg killed or the PC stopping while a round ran) leaves its lock files, and every round
        // after refuses on them: holding the sync lock, any old enough are a dead git's (WOR-0334)
        ClearGitLocks(f, olderThan: DateTime.UtcNow - StaleGitLock);
        // a merge a crash left half done: start it again from this machine's last commit (MERGE_HEAD's file, read with no
        // git process, WOR-0374; git asked only when the folder's git folder can't be found)
        if (RefFiles.GitDir(f) is { } gitDir ? File.Exists(Path.Combine(gitDir, "MERGE_HEAD")) : Git(f, "rev-parse", "-q", "--verify", "MERGE_HEAD").Code == 0)
            Git(f, "merge", "--abort");

        // DAR-0008: the code checkout around the folder is on a commit that tracks the folder's files, so git has written
        // that commit's copies over them: a commit now would send the old text out, so nothing happens until it moves off
        if (CheckoutTracking(f) is { } why) return Done(State(SyncKind.CantPush, r, why));

        var (committed, commitError) = Commit(f, machine, restored, r.Describe, r.HoldConversations);
        if (commitError is not null) return Done(State(SyncKind.CantPush, r, $"couldn't commit: {commitError}"));

        // the remote's URL, read once for the fetch and the push (a remote git can't name a URL for isn't there: no remote)
        var url = r.Remote is null ? null
            : r.RemoteUrl is { Length: > 0 } given ? given
            : Git(f, "remote", "get-url", r.Remote) is { Code: 0 } got ? got.Out.Trim() : null;
        if (r.Remote is null || string.IsNullOrEmpty(url))
            return new(State(SyncKind.NoRemote, r), committed, [], [], false);

        var pulled = new List<string>();
        var met = new List<SyncConflict>();
        for (var attempt = 0; ; attempt++)
        {
            var fetch = Talk(f, url, r, "fetch", "--quiet", "--no-tags", r.Remote,
                $"+refs/heads/{r.Branch}:refs/remotes/{r.Remote}/{r.Branch}");
            // a fetch from a folder on this disk that ran out of time is a machine too loaded to answer, not a network
            // that is down (WOR-0444): once more, and if it still can't, it says so rather than reading as offline
            if (fetch.TimedOut && IsLocalUrl(url))
                fetch = Repo.TalkVia(f, url, r.Account, r.NetworkWait, "fetch", "--quiet", "--no-tags", r.Remote,
                    $"+refs/heads/{r.Branch}:refs/remotes/{r.Remote}/{r.Branch}");
            var remoteHasIt = fetch.Code == 0;
            if (!remoteHasIt && !(fetch.Error + fetch.Output).Contains("couldn't find remote ref", StringComparison.OrdinalIgnoreCase))
                return new(Failed(r, fetch, url), committed, pulled, met, false);

            var theirs = $"refs/remotes/{r.Remote}/{r.Branch}";
            if (remoteHasIt)
            {
                // WOR-0374: the remote's branch already in HEAD (nothing new there, the usual round) has nothing to merge and
                // no card to clash, so neither the clash finder's tree listings nor the merge and its diff run
                if (UpToDate(f, theirs) is true) r.BeforeMerge?.Invoke(0);
                else
                {
                    var merged = Merge(r, machine, restored, renumbered);
                    pulled.AddRange(merged.Changed.Where(p => !pulled.Contains(p)));
                    met.AddRange(merged.Kept);
                    if (merged.Error is not null) return new(State(SyncKind.CantPush, r, merged.Error), committed, pulled, met, false);
                    if (merged.Committed is not null) committed = committed is null ? merged.Committed : $"{committed}; {merged.Committed}";
                }
                // HEAD now holds the remote's branch, so it is ahead exactly when it isn't the same commit: read from the ref
                // files, no rev-list (WOR-0374); counted when they can't be read (WOR-0360's one count)
                var same = RefFiles.Same(f, "HEAD", theirs);
                if ((same ?? Ahead(r) == 0)) return new(State(SyncKind.Synced, r, ahead: 0), committed, pulled, met, false);
            }
            // as Repo.Push pushes, never forced, to the URL read above
            var push = Talk(f, url, r, "push", "--porcelain", r.Remote, $"refs/heads/{r.Branch}:refs/heads/{r.Branch}");
            var outcome = LeavingCheck.Outcome(push);
            if (outcome == LeavingCheck.PushOutcome.Pushed)
            {
                // the remote-tracking ref follows the push, so the next round's ahead count starts from here (git's push moves
                // it already when the remote's fetch refspec maps the branch, WOR-0374: then no update-ref)
                var followed = RefFiles.Same(f, "HEAD", theirs) is true
                    || Git(f, "update-ref", theirs, "HEAD").Code == 0;
                return new(State(SyncKind.Synced, r, ahead: followed ? 0 : null), committed, pulled, met, true);
            }
            if (outcome == LeavingCheck.PushOutcome.Behind && attempt == 0) continue; // the other machine pushed meanwhile
            return new(Failed(r, push, url), committed, pulled, met, false);
        }
    }

    /// <summary>A fetch or push, run again when git never answered (WOR-0449): a start Windows refused for want of memory is
    /// tried after each of <see cref="StartFailure.Pauses"/>, a git held past <see cref="SyncRequest.NetworkWait"/> (the
    /// hard-error box of WOR-0383, which made a loaded suite's round read Offline) once more after <see cref="DiedRetry"/>.
    /// Both are safe to repeat: a fetch only reads, a push is never forced and a second one of what the first sent sends nothing.</summary>
    static GitReply Talk(string f, string url, SyncRequest r, params string[] args)
    {
        var reply = Repo.TalkVia(f, url, r.Account, r.NetworkWait, args);
        if (reply.TimedOut)
        {
            Thread.Sleep(DiedRetry);
            return Repo.TalkVia(f, url, r.Account, r.NetworkWait, args);
        }
        foreach (var pause in StartFailure.Pauses)
        {
            if (!StartFailure.Is(reply.Code, reply.Output, reply.Error)) break;
            Thread.Sleep(pause);
            reply = Repo.TalkVia(f, url, r.Account, r.NetworkWait, args);
        }
        return reply;
    }

    /// <summary>The state after a fetch or push that failed: offline for a network failure, else can't push with git's reason.</summary>
    static SyncState Failed(SyncRequest r, GitReply reply, string url) =>
        reply.TimedOut && IsLocalUrl(url)
            ? State(SyncKind.CantPush, r, "git took too long to reach a folder on this disk")
            : LeavingCheck.Outcome(reply) == LeavingCheck.PushOutcome.Offline
            ? State(SyncKind.Offline, r, FirstLine(reply))
            : State(SyncKind.CantPush, r, FirstLine(reply));

    /// <summary>A remote that is a folder or file URL on this machine: running out of time reaching it says nothing about a network.</summary>
    internal static bool IsLocalUrl(string url) =>
        url.StartsWith("file:", StringComparison.OrdinalIgnoreCase) || (!url.Contains("://") && Path.IsPathRooted(url));

    /// <summary>The round's end state: unsettled conflicts win over everything but off (the footer's "1 conflict"), and every
    /// count is filled in whatever the kind; <paramref name="ahead"/> when the round already knows it.</summary>
    static SyncState State(SyncKind kind, SyncRequest r, string reason = "", int? ahead = null)
    {
        var conflicts = Conflicts(r.Folder);
        var n = ahead ?? Ahead(r);
        if (kind == SyncKind.Synced && n > 0) kind = SyncKind.ToPush;
        if (conflicts > 0 && kind is not SyncKind.Off) kind = SyncKind.Conflict;
        return new SyncState(kind, DateTimeOffset.Now, n, conflicts, reason);
    }

    static int Conflicts(string folder) => SyncConflicts.List(folder).Count;

    /// <summary>Commits on the branch the remote's copy (as last fetched) hasn't got; with none fetched, those on no remote.
    /// One git call when the remote's copy is there (rev-list refuses a range naming a ref that isn't, and then the second
    /// counts), where a rev-parse first cost one more every time (WOR-0360).</summary>
    static int Ahead(SyncRequest r)
    {
        var tracking = r.Remote is null ? null : $"refs/remotes/{r.Remote}/{r.Branch}";
        if (tracking is not null && Count(Git(r.Folder, "rev-list", "--count", $"{tracking}..HEAD")) is { } n) return n;
        return Count(Git(r.Folder, "rev-list", "--count", "HEAD", "--not", "--remotes")) ?? 0;

        static int? Count((int Code, string Out, string Err) reply) => reply.Code == 0 && int.TryParse(reply.Out.Trim(), out var c) ? c : null;
    }

    /// <summary>Stages everything and commits it with <see cref="Message"/> (or the request's own <paramref name="describe"/>);
    /// answers the message (null when nothing changed) or why the commit failed. A mass deletion (<see cref="Guard"/>) is put
    /// back first and never committed, and nor is a message <see cref="Refuses"/> turns down.</summary>
    static (string? Message, string? Error) Commit(string f, MachineMark machine, List<string> restored,
        Func<IReadOnlyList<(char Status, string Path)>, string>? describe, TimeSpan? hold = null)
    {
        var add = Step(f, "git add", "add", "-A");
        if (add.Code != 0) return (null, Why("git add", add));
        // WOR-0374: the guard's own listing of the stage, its moves split back into a delete and an add, is what is staged
        // unless it put files back; the hold and the message read it rather than each listing the stage again
        var (guardError, guardListed) = Guard(f, restored);
        if (guardError is not null) return (null, guardError);
        var staged = guardListed;
        if (staged is null)
        {
            var listed = Step(f, "git diff", "diff", "--cached", "--name-status", "--no-renames", "-z");
            if (listed.Code != 0) return (null, $"couldn't list what is staged: {Why("git diff", listed)}");
            staged = Changes(listed.Out);
        }
        if (hold is { } quiet)
        {
            var (holdError, held) = Hold(f, staged, quiet);
            if (holdError is not null) return (null, holdError);
            if (held.Count > 0) staged = staged.Where(c => !held.Contains(c.Path)).ToList();
        }
        if (staged.Count == 0) return (null, null);
        var message = describe is null ? Message(staged) : describe(staged);
        if (Refuses(message) is { } refused) return (null, refused);
        var commit = Step(f, "git commit", "commit", "-q", "-m", message, "-m", Trailer(machine));
        if (commit.Code != 0) return (null, Why("git commit", commit));
        DargSync.Committed(staged.Where(c => c.Status == 'D').Select(c => Path.Combine(f, c.Path)));
        return (message, null);
    }

    // ----- conversation copies (WOR-0343) -----

    /// <summary>How long an agent's conversation copy must have been still before a round that holds them
    /// (<see cref="SyncRequest.HoldConversations"/>: Auto-sync's change, timer, open and card rounds) commits it: 10 minutes,
    /// so an agent between turns has its conversation on the remote within a timer round after that, while one taking turn
    /// after turn sends it at most every 10 to 15 minutes rather than every turn.</summary>
    public static readonly TimeSpan ConversationQuiet = TimeSpan.FromMinutes(10);

    /// <summary>An agent's or chat's conversation copy in <c>.darg</c> (<see cref="SessionCarry"/>): <c>agents/&lt;id&gt;/session/*.jsonl</c>
    /// or <c>chats/&lt;id&gt;/session/*.jsonl</c>, relative, either slash.</summary>
    public static bool IsConversation(string path)
    {
        var seg = path.Replace('\\', '/').Split('/');
        return seg.Length == 4 && seg[0] is "agents" or "chats" && seg[1].Length > 0
            && seg[2] == SessionCarry.FolderName && seg[3].EndsWith(".jsonl", StringComparison.OrdinalIgnoreCase);
    }

    /// <summary>With everything staged: takes back out of the stage each conversation copy added or changed that was written
    /// less than <paramref name="quiet"/> ago, so it waits in the folder for a later round. A deleted one (its agent
    /// forgotten) goes as usual. <paramref name="staged"/> is what the stage holds (git's status letter and path, no renames).
    /// Answers why it couldn't, if so, and the paths it took out.</summary>
    static (string? Error, HashSet<string> Held) Hold(string f, IReadOnlyList<(char Status, string Path)> staged, TimeSpan quiet)
    {
        var since = DateTime.UtcNow - quiet;
        var held = staged
            .Where(c => c.Status != 'D' && IsConversation(c.Path) && WrittenSince(Path.Combine(f, c.Path), since))
            .Select(c => c.Path).ToHashSet(StringComparer.Ordinal);
        if (held.Count == 0) return (null, held);
        var hasHead = HasHead(f) ?? Step(f, "git rev-parse", "rev-parse", "-q", "--verify", "HEAD").Code == 0;
        string[] unstage = hasHead ? ["--literal-pathspecs", "reset", "-q", "--"] : ["--literal-pathspecs", "rm", "--cached", "-q", "--"];
        var back = Step(f, "git reset", [.. unstage, .. held]);
        return back.Code == 0 ? (null, held) : ($"couldn't hold back {held.Count} conversation copies: {Why("git reset", back)}", []);

        static bool WrittenSince(string file, DateTime since)
        {
            try { return File.GetLastWriteTimeUtc(file) > since; }
            catch (Exception e) when (e is IOException or UnauthorizedAccessException) { return true; }
        }
    }

    // ----- the mass-delete guard (DAR-0005) -----

    /// <summary>More deleted files than this in one round, that Darg didn't delete itself, are put back rather than
    /// committed (the plan's Question: a loss like the 210 cards a git command took would otherwise reach the other machine
    /// on the next push).</summary>
    public const int MassDelete = 10;

    /// <summary>With everything staged, the files the stage deletes from the last commit, less those that moved (git finds
    /// them again elsewhere in the folder, as an archived report or a card moved to another board) and those
    /// <see cref="DargSync.Deleting(string[])"/> marked as Darg's own. If over <see cref="MassDelete"/> are left, or they
    /// hold every file a board folder had, all of them are put back from the last commit, in the folder and the index, and
    /// added to <paramref name="restored"/>; fewer go as usual, but for those a commit the code checkout around the folder
    /// had checked out tracks (<see cref="TakenByCheckout"/>: git took them on the way back off it), which are put back
    /// however few. Answers why it couldn't put them back, if so.</summary>
    /// <remarks>Also answers what the stage holds as a no-renames listing would (each move a delete and an add), read from
    /// its own listing (WOR-0374), or null when it has none to give (nothing committed yet, or it put files back).</remarks>
    static (string? Error, List<(char Status, string Path)>? Staged) Guard(string f, List<string> restored)
    {
        // WOR-0338: a git that died is no answer. Read as "nothing committed yet" or "nothing deleted", it let the deletions
        // through unguarded; now the round commits nothing and says why. Whether there is a HEAD is read from the ref files
        // where they read (WOR-0374), so no process can die there
        if (HasHead(f) is not { } hasHead)
        {
            var head = Step(f, "git rev-parse", "rev-parse", "-q", "--verify", "HEAD");
            if (Died(head)) return (Why("git rev-parse", head), null);
            hasHead = head.Code == 0;
        }
        if (!hasHead) return (null, null); // nothing committed yet: nothing to lose
        var diff = Step(f, "git diff", "diff", "--cached", "--name-status", "--find-renames", "-z", "HEAD");
        if (diff.Code != 0) return ($"couldn't read what the stage deletes: {Why("git diff", diff)}", null);
        var staged = Split(diff.Out);
        var deleted = Changes(diff.Out, renames: true)
            .Where(c => c.Status == 'D' && !DargSync.MadeByDarg(Path.Combine(f, c.Path)))
            .Select(c => c.Path).ToList();
        if (deleted.Count == 0) return (null, staged);
        var lost = deleted.Count > MassDelete || AWholeBoard(f, deleted) ? deleted : TakenByCheckout(f, deleted);
        if (lost.Count == 0) return (null, staged);

        // a file of paths, as 200 of them on one command line would pass Windows' limit
        var list = Path.Combine(Path.GetTempPath(), $"darg-restore-{Guid.NewGuid():N}.txt");
        try
        {
            File.WriteAllText(list, string.Concat(lost.Select(p => p + "\0")), new UTF8Encoding(false));
            var back = Git(f, "--literal-pathspecs", "restore", "--source=HEAD", "--staged", "--worktree",
                $"--pathspec-from-file={list}", "--pathspec-file-nul");
            if (back.Code != 0) return ($"couldn't put back {Count(lost.Count, "deleted file")}: {FirstLine(back.Err + back.Out)}", null);
        }
        finally { try { File.Delete(list); } catch (IOException) { } }
        restored.AddRange(lost.Where(p => !restored.Contains(p)));
        return (null, null);
    }

    /// <summary>The folder's branch has a commit: true or false read from the ref files, null when they can't say.</summary>
    static bool? HasHead(string f) => RefFiles.Resolve(f, "HEAD") is { Sure: true } head ? head.Sha is not null : null;

    /// <summary>git's <c>--name-status --find-renames -z</c> read back as <c>--no-renames</c> would have listed it: a rename
    /// is its old path deleted and its new one added, a copy its new one added.</summary>
    static List<(char Status, string Path)> Split(string nameStatusZ)
    {
        var parts = nameStatusZ.Split('\0');
        var list = new List<(char, string)>();
        for (var i = 0; i + 1 < parts.Length; i += 2)
        {
            if (parts[i].Length == 0) continue;
            var status = parts[i][0];
            if (status is 'R' or 'C' && i + 2 < parts.Length)
            {
                if (status == 'R') list.Add(('D', parts[i + 1]));
                list.Add(('A', parts[i + 2]));
                i++;
            }
            else list.Add((status, parts[i + 1]));
        }
        return list;
    }

    /// <summary>The deleted files hold every file some board folder (<c>tasks/&lt;board&gt;/</c>) had in the last commit.</summary>
    static bool AWholeBoard(string f, IReadOnlyCollection<string> lost)
    {
        var gone = lost.Where(p => p.StartsWith("tasks/", StringComparison.Ordinal)).ToHashSet(StringComparer.Ordinal);
        foreach (var board in gone.Select(p => p.Split('/')).Where(s => s.Length > 2).Select(s => s[1]).Distinct())
        {
            var had = Paths(Git(f, "--literal-pathspecs", "ls-tree", "-r", "--name-only", "-z", "HEAD", "--", $"tasks/{board}/").Out);
            if (had.Count > 0 && had.All(gone.Contains)) return true;
        }
        return false;
    }

    // ----- the code checkout around the folder (DAR-0008) -----

    /// <summary>Where the folder sits in the main checkout of the repo it is a linked worktree of (<c>.darg</c>), with forward
    /// slashes; null when it isn't a worktree inside that checkout (a repo of its own, a bare repo's worktree).</summary>
    static string? InCodeCheckout(string f)
    {
        // kept per folder once git has answered, as every round asks and a folder doesn't change repo; a failed call isn't kept
        var key = Path.GetFullPath(f);
        if (Placed.TryGetValue(key, out var known)) return known;
        var common = Git(f, "rev-parse", "--path-format=absolute", "--git-common-dir");
        if (common.Code != 0) return null;
        var gitDir = Path.GetFullPath(common.Out.Trim().TrimEnd('/', '\\'));
        var rel = Path.GetRelativePath(Path.GetDirectoryName(gitDir)!, key);
        var answer = !string.Equals(Path.GetFileName(gitDir), ".git", StringComparison.OrdinalIgnoreCase)
            || rel == "." || rel.StartsWith("..", StringComparison.Ordinal) || Path.IsPathRooted(rel) ? null : rel.Replace('\\', '/');
        Placed[key] = answer;
        return answer;
    }

    static readonly System.Collections.Concurrent.ConcurrentDictionary<string, string?> Placed = new(StringComparer.OrdinalIgnoreCase);

    /// <summary>Why a round can't run now, or null: the code checkout around the folder is on a commit that tracks files in it
    /// (a checkout of such a commit, or a pull or rebase stopped part way on one). Git writes such a commit's copies over the
    /// folder's files, ignored or not, and takes them away again when the checkout moves off (DAR-0008 replayed it).</summary>
    static string? CheckoutTracking(string f)
    {
        if (InCodeCheckout(f) is not { } rel) return null;
        // WOR-0374: a commit's tree never changes, so the answer for the commit the code checkout is on is kept, and while
        // it stays there (every round but the first after a checkout) the ref files say so with no git process
        var at = RefFiles.Resolve(f, "main-worktree/HEAD") is { Sha: { } sha } ? $"{Path.GetFullPath(f)}|{sha}" : null;
        if (at is not null && Tracking.TryGetValue(at, out var kept)) return kept;
        var tracked = Git(f, "ls-tree", "-r", "--name-only", "-z", "main-worktree/HEAD", "--", rel + "/");
        if (tracked.Code != 0) return null; // nothing checked out there yet
        var n = Paths(tracked.Out).Count;
        var why = n == 0 ? null
            : $"the code checkout is on a commit that tracks {Count(n, "file")} in {rel} (a checkout, or a pull or rebase stopped part way), " +
              "so nothing is synced until it moves off it";
        // kept only when the checkout didn't move while git listed it
        if (at is not null && RefFiles.Resolve(f, "main-worktree/HEAD") is { Sha: { } still } && at.EndsWith("|" + still, StringComparison.Ordinal))
        {
            if (Tracking.Count > 200) Tracking.Clear();
            Tracking[at] = why;
        }
        return why;
    }

    static readonly System.Collections.Concurrent.ConcurrentDictionary<string, string?> Tracking = new(StringComparer.OrdinalIgnoreCase);

    /// <summary>Of <paramref name="deleted"/> (relative to the folder), those a commit the code checkout around the folder had
    /// checked out within <see cref="DargSync.MarkKept"/> tracks: git wrote them from that commit and took them away again on
    /// the way back (tonight's loss, DAR-0008). Read from the code checkout's reflog through the folder's own git, so nothing
    /// runs in the code checkout.</summary>
    static List<string> TakenByCheckout(string f, IReadOnlyList<string> deleted)
    {
        if (InCodeCheckout(f) is not { } rel) return [];
        var log = Git(f, "log", "-g", "--format=%H %gd", "--date=unix", "-n", "1000", "main-worktree/HEAD");
        if (log.Code != 0) return [];
        var since = DateTimeOffset.UtcNow - DargSync.MarkKept;
        var commits = log.Out.Split('\n', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries)
            .Select(l => l.Split(' ', 2)).Where(p => p.Length == 2 && Moved(p[1]) is { } at && at >= since)
            .Select(p => p[0]).Distinct().ToList();
        if (commits.Count == 0) return [];

        // which of them track the folder at all (most don't), as the folder's tree in each: one call, ASCII only
        var check = GitRunner.RunWithInput(f, GitRunner.DefaultTimeout, string.Concat(commits.Select(c => $"{c}:{rel}\n")), "cat-file", "--batch-check");
        if (!check.Ok) return [];
        var trees = check.Output.Split('\n', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries)
            .Select(l => l.Split(' ')).Where(p => p.Length == 3 && p[1] == "tree").Select(p => p[0]).Distinct();
        var had = new HashSet<string>(StringComparer.Ordinal);
        foreach (var tree in trees) had.UnionWith(Paths(Git(f, "ls-tree", "-r", "--name-only", "-z", tree).Out));
        return deleted.Where(had.Contains).ToList();

        // main-worktree/HEAD@{1796143635}: when the checkout moved there
        static DateTimeOffset? Moved(string selector)
        {
            var open = selector.LastIndexOf("@{", StringComparison.Ordinal);
            return open >= 0 && long.TryParse(selector[(open + 2)..].TrimEnd('}'), out var unix) ? DateTimeOffset.FromUnixTimeSeconds(unix) : null;
        }
    }

    /// <summary>The fetched branch <paramref name="theirs"/> is already in HEAD: true when it is HEAD or an ancestor of it,
    /// false when it isn't, null when git couldn't say (then the round merges as before).</summary>
    static bool? UpToDate(string f, string theirs)
    {
        if (RefFiles.Same(f, "HEAD", theirs) is true) return true;
        return Git(f, "merge-base", "--is-ancestor", theirs, "HEAD").Code switch { 0 => true, 1 => false, _ => null };
    }

    sealed record MergeOutcome(IReadOnlyList<string> Changed, IReadOnlyList<SyncConflict> Kept, string? Committed, string? Error);

    static MergeOutcome Merge(SyncRequest r, MachineMark machine, List<string> restored, List<CardRenumbered> renumbered)
    {
        var f = r.Folder;
        var theirs = $"refs/remotes/{r.Remote}/{r.Branch}";
        // MER-0007: cards both machines numbered take a new id here first, committed, so the merge brings theirs in beside
        if (r.Clashes is { } clashes)
        {
            try { renumbered.AddRange(clashes(theirs)); }
            catch (Exception e) when (e is IOException or UnauthorizedAccessException or ArgumentException or InvalidOperationException)
            {
                return new([], [], null, $"couldn't renumber the cards both machines numbered: {e.Message}");
            }
        }
        var before = RefFiles.Resolve(f, "HEAD") is { Sha: { } sha } ? sha : Git(f, "rev-parse", "HEAD").Out.Trim();
        string? committed = null;
        (int Code, string Out, string Err) merge = default;
        for (var attempt = 0; attempt < 2; attempt++)
        {
            r.BeforeMerge?.Invoke(attempt);
            merge = Git(f, "merge", "--no-edit", "--allow-unrelated-histories", "-m", "Darg: merged the other machine's changes",
                "-m", Trailer(machine), theirs);
            if (merge.Code == 0 || !WroteMeanwhile(merge.Err + merge.Out)) break;
            // Darg wrote a file the merge would change, between the commit and the merge: commit it too, and try once more
            var (again, error) = Commit(f, machine, restored, r.Describe);
            if (error is not null) return new([], [], committed, $"couldn't commit: {error}");
            committed = committed is null ? again : again is null ? committed : $"{committed}; {again}";
        }

        var kept = new List<SyncConflict>();
        if (merge.Code != 0)
        {
            var unmerged = Paths(Git(f, "diff", "--name-only", "--diff-filter=U", "-z").Out);
            if (unmerged.Count == 0)
            {
                if (Git(f, "rev-parse", "-q", "--verify", "MERGE_HEAD").Code == 0) Git(f, "merge", "--abort");
                return new([], [], committed, $"couldn't merge: {FirstLine(merge.Err + merge.Out)}");
            }
            var sides = unmerged.Select(p => new SyncSides(p,
                new SyncSide(Blob(f, $":2:{p}"), machine),
                new SyncSide(Blob(f, $":3:{p}"), MachineOf(f, "MERGE_HEAD", p)),
                Blob(f, $":1:{p}"))).ToList();
            kept.AddRange(SyncConflicts.KeepAll(f, sides));
            var add = Git(f, "add", "-A");
            var done = add.Code == 0 ? Git(f, "commit", "-q", "--no-edit", "-m", $"Darg: merged the other machine's changes, {Count(sides.Count, "conflict")} kept both sides", "-m", Trailer(machine)) : add;
            if (done.Code != 0)
            {
                Git(f, "merge", "--abort");
                return new([], [], committed, $"couldn't finish the merge: {FirstLine(done.Err + done.Out)}");
            }
        }
        // HEAD where it was (the merge brought nothing): no diff to run (WOR-0374)
        var changed = RefFiles.Resolve(f, "HEAD") is { Sha: { } after } && after == before ? []
            : Paths(Git(f, "diff", "--name-only", "--no-renames", "-z", before, "HEAD").Out);
        return new(changed, kept, committed, null);
    }

    /// <summary>Git refused a merge because a file in the folder, changed and not committed, would be overwritten: Darg wrote it
    /// between the commit and the merge. Both of git's spellings (a tracked file changed, an untracked one in the way).</summary>
    static bool WroteMeanwhile(string said) =>
        said.Contains("local changes to the following files would be overwritten", StringComparison.OrdinalIgnoreCase)
        || said.Contains("untracked working tree files would be overwritten", StringComparison.OrdinalIgnoreCase)
        || said.Contains("untracked working tree files would be removed", StringComparison.OrdinalIgnoreCase);

    /// <summary>The trailer line for <paramref name="m"/>: <c>Machine: PC (id, windows)</c>.</summary>
    public static string Trailer(MachineMark m) => $"{MachineTrailer}: {m.Name} ({m.Id}, {m.Os})";

    /// <summary>A <c>Machine:</c> trailer's value read back; null when it doesn't read.</summary>
    public static MachineMark? ParseTrailer(string? value)
    {
        var v = value?.Trim() ?? "";
        var open = v.LastIndexOf('(');
        if (open < 0 || !v.EndsWith(')')) return null;
        var parts = v[(open + 1)..^1].Split(',', 2, StringSplitOptions.TrimEntries);
        return parts.Length == 2 && parts[0].Length > 0 ? new MachineMark(parts[0], v[..open].Trim(), parts[1]) : null;
    }

    /// <summary>The machine whose commit last touched <paramref name="path"/> on <paramref name="rev"/>, from its trailer.</summary>
    static MachineMark? MachineOf(string f, string rev, string path)
    {
        var (code, output, _) = Git(f, "log", "-1", $"--format=%(trailers:key={MachineTrailer},valueonly)", rev, "--", path);
        return code == 0 ? ParseTrailer(output.Split('\n').FirstOrDefault(l => l.Trim().Length > 0)) : null;
    }

    // ----- the message: counts only -----

    /// <summary>A commit message for these changes (git's status letter and path relative to the folder) from counts only,
    /// never a file name or a title, so no name from the never-commit list can reach a commit message: "Darg: 1 new card,
    /// 3 cards changed, 1 new report, 2 notes changed". Agents' and chats' folders count once each, whatever files in them
    /// changed.</summary>
    public static string Message(IEnumerable<(char Status, string Path)> changes)
    {
        var units = new Dictionary<(string Kind, string Unit), char>();
        foreach (var (status, path) in changes)
        {
            var (kind, unit) = KindOf(path.Replace('\\', '/'));
            var s = status is 'A' or 'D' ? status : 'M';
            units[(kind, unit)] = units.TryGetValue((kind, unit), out var had) && had != s ? 'M' : s;
        }
        if (units.Count == 0) return "Darg: nothing changed";
        var parts = new List<string>();
        foreach (var kind in KindOrder)
        {
            var mine = units.Where(u => u.Key.Kind == kind).Select(u => u.Value).ToList();
            if (mine.Count == 0) continue;
            var added = mine.Count(s => s == 'A');
            var changedN = mine.Count(s => s == 'M');
            var deleted = mine.Count(s => s == 'D');
            if (added > 0) parts.Add($"{added} new {Plural(kind, added)}");
            if (changedN > 0) parts.Add($"{Count(changedN, kind)} changed");
            if (deleted > 0) parts.Add($"{Count(deleted, kind)} deleted");
        }
        return "Darg: " + string.Join(", ", parts);
    }

    static readonly string[] KindOrder = ["card", "board", "note", "report", "mistake log", "artifact", "agent", "chat", "flow", "conflict record", "conflict copy", "file"];

    /// <summary>The never-commit check (PER-0009): null when every word of <paramref name="message"/> (cut at spaces, commas,
    /// colons and semicolons) is a number or one Darg's commit messages are made of (<see cref="Words"/>: kinds of thing and
    /// counts, never a title, file or flow name), else why it is refused. The names that must never be committed stay out of
    /// Darg itself (the <c>.darg</c> plan's answer: they live in the person's own notes), so the check can't look for them; it
    /// refuses every word it doesn't know instead, which such a name always is. The refusal never repeats the word.</summary>
    public static string? Refuses(string message)
    {
        var unknown = message.Split([' ', ',', ':', ';', '\n', '\r', '\t'], StringSplitOptions.RemoveEmptyEntries)
            .Count(w => !w.All(char.IsAsciiDigit) && !Words.Contains(w));
        return unknown == 0 ? null
            : $"refused the commit: its message held {(unknown == 1 ? "a word" : $"{unknown} words")} Darg's messages are never made of " +
              "(a name may be one), so nothing was committed";
    }

    /// <summary>Every word a commit message Darg makes may hold, in any case (numbers pass by themselves): <see cref="Message"/>'s
    /// kinds and their plurals, the merge's, and the settings repo's (<see cref="SettingsSync.Words"/>). A new word in a message
    /// goes here first, or the check refuses the commit.</summary>
    public static IReadOnlySet<string> Words => _words ??= new HashSet<string>(
        KindOrder.SelectMany(k => k.Split(' ').Concat(Plural(k, 2).Split(' ')))
            .Concat(["darg", "new", "changed", "deleted", "nothing", "merged", "the", "other", "machine's", "changes", "kept", "both", "sides", "conflict", "conflicts"])
            .Concat(SettingsSync.Words),
        StringComparer.OrdinalIgnoreCase);

    static HashSet<string>? _words;

    static (string Kind, string Unit) KindOf(string path)
    {
        if (MineCopy.Is(path)) return ("conflict copy", path);
        var seg = path.Split('/');
        var top = seg[0].ToLowerInvariant();
        switch (top)
        {
            case "tasks":
                return seg.Length >= 4 && seg[2] == "items" && path.EndsWith(".md", StringComparison.OrdinalIgnoreCase) ? ("card", path) : ("board", seg.Length > 1 ? seg[1] : path);
            case "notes": return ("note", path);
            case "reports": return ("report", path);
            case "mistakes": return ("mistake log", path);
            case "artifacts": return ("artifact", path);
            case "agents": return ("agent", seg.Length > 1 ? seg[1] : path);
            case "chats": return ("chat", seg.Length > 1 ? seg[1] : path);
            case "flows": return ("flow", path);
            case "sync": return ("conflict record", path);
            default: return ("file", path);
        }
    }

    static string Plural(string kind, int n) => n == 1 ? kind : kind.EndsWith('y') ? kind[..^1] + "ies" : kind + "s";

    static string Count(int n, string kind) => $"{n} {Plural(kind, n)}";

    /// <summary>git's <c>--name-status -z</c> read back; with <paramref name="renames"/>, a rename or copy (two paths
    /// after its status) is one entry under its new path.</summary>
    static List<(char Status, string Path)> Changes(string nameStatusZ, bool renames = false)
    {
        var parts = nameStatusZ.Split('\0');
        var list = new List<(char, string)>();
        for (var i = 0; i + 1 < parts.Length; i += 2)
        {
            if (parts[i].Length == 0) continue;
            var status = parts[i][0];
            if (renames && status is 'R' or 'C' && i + 2 < parts.Length) { list.Add((status, parts[i + 2])); i++; }
            else list.Add((status, parts[i + 1]));
        }
        return list;
    }

    static List<string> Paths(string z) => z.Split('\0', StringSplitOptions.RemoveEmptyEntries).Select(p => p.Trim('\n')).Where(p => p.Length > 0).ToList();

    static string FirstLine(GitReply reply) => reply.TimedOut ? "git took too long" : FirstLine(reply.Error + "\n" + reply.Output);

    static string FirstLine(string said) =>
        said.Split('\n', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries)
            .Select(l => l.StartsWith("fatal: ", StringComparison.Ordinal) ? l["fatal: ".Length..] : l.StartsWith("error: ", StringComparison.Ordinal) ? l["error: ".Length..] : l)
            .FirstOrDefault(l => !l.StartsWith("hint:", StringComparison.Ordinal) && !l.StartsWith("To ", StringComparison.Ordinal)) ?? "git gave no reason";

    // ----- git that dies (WOR-0338) -----

    /// <summary>A git that ended with an exit code outside git's own (0 to 255) having said nothing: Windows couldn't start
    /// or keep it (0xC0000142, its DLLs failing to load; 0xC0000017 or 0xC000012D, out of memory), as happens on a machine
    /// short of memory. Git never ran, so nothing it would have answered can be read from it.</summary>
    /// Git for Windows' launcher failing to start the real git for the same reason counts too (WOR-0395).
    static bool Died((int Code, string Out, string Err) r) => StartFailure.Is(r.Code, r.Out, r.Err);

    /// <summary>How long after a git that <see cref="Died"/> it is run once more.</summary>
    public static readonly TimeSpan DiedRetry = TimeSpan.FromSeconds(1);

    /// <summary>A step of the round's commit: run once more, <see cref="DiedRetry"/> later, when the first <see cref="Died"/>.
    /// Every step it runs reads or changes the index only, so a second run after one that never started is safe.</summary>
    static (int Code, string Out, string Err) Step(string f, string step, params string[] args)
    {
        var r = Git(f, args);
        // WOR-0446: once was not enough under a commit spike (a loaded suite's hand-deletion round committed nothing); after
        // each of the pauses a start failure gets elsewhere (WOR-0395), the first being DiedRetry
        foreach (var pause in StartFailure.Pauses)
        {
            if (!Died(r)) return r;
            Thread.Sleep(pause);
            r = Git(f, args);
        }
        return r;
    }

    /// <summary>Why <paramref name="step"/> failed: git's own first line, or, when it said nothing, its exit code and what
    /// that code means, so a blank reason never reaches the footer.</summary>
    static string Why(string step, (int Code, string Out, string Err) r)
    {
        var said = (r.Err + "\n" + r.Out).Trim();
        if (said.Length > 0) return $"{step}: {FirstLine(said)}";
        return $"{step} exited {ExitText(r.Code)} and said nothing";
    }

    /// <summary>An exit code as people look it up: small ones as they are, Windows' NTSTATUS ones in hex with what the
    /// common ones mean.</summary>
    public static string ExitText(int code)
    {
        if (code >= 0 && code <= 255) return code.ToString(System.Globalization.CultureInfo.InvariantCulture);
        var hex = $"0x{unchecked((uint)code):X8}";
        return unchecked((uint)code) switch
        {
            0xC0000142 => $"{hex} (Windows couldn't start it: its DLLs failed to load, as when the machine is short of memory)",
            0xC0000017 or 0xC000012D => $"{hex} (out of memory)",
            0xC0000005 => $"{hex} (it crashed)",
            0xFFFFFFFF => $"{hex} (it was ended)",
            _ => hex,
        };
    }

    // ----- git's lock files (WOR-0334) -----

    /// <summary>How old a git lock file in a synced folder's own git folder must be, with the sync lock held, to be taken
    /// for a dead git's and deleted. Every git in that folder is a round's (or the leaving check's, under the same lock), so
    /// one older than this ended without letting go: killed for taking too long, or Darg or the PC stopping mid-write.
    /// A person's git started there meanwhile has had two minutes.</summary>
    public static readonly TimeSpan StaleGitLock = TimeSpan.FromMinutes(2);

    /// <summary>How long one git of a round may run before it is ended (a fetch or push has <see cref="SyncRequest.NetworkWait"/>).</summary>
    public static readonly TimeSpan GitWait = TimeSpan.FromSeconds(60);

    /// <summary>Deletes git's lock files (<c>index.lock</c>, <c>HEAD.lock</c>, any <c>*.lock</c>) at the top of
    /// <paramref name="folder"/>'s own git folder last written before <paramref name="olderThan"/>, never Darg's
    /// <see cref="SyncLock.FileName"/>. A worktree's own git folder only: the main repo's, which its other checkouts share,
    /// is left alone. With <paramref name="since"/>, only those made from then on (a git just ended's). Returns the names deleted.</summary>
    public static List<string> ClearGitLocks(string folder, DateTime olderThan, DateTime? since = null)
    {
        var cleared = new List<string>();
        if (SyncLock.FileFor(folder) is not { } mark || Path.GetDirectoryName(mark) is not { } gitDir || !Directory.Exists(gitDir)) return cleared;
        foreach (var file in Directory.EnumerateFiles(gitDir, "*.lock"))
        {
            var name = Path.GetFileName(file);
            if (string.Equals(name, SyncLock.FileName, StringComparison.OrdinalIgnoreCase)) continue;
            try
            {
                if (File.GetLastWriteTimeUtc(file) >= olderThan) continue;
                // its write time, not its creation time: a lock made under a name deleted moments before (git add's
                // index.lock, then git commit's) takes the old file's creation time on Windows (file name tunnelling)
                if (since is { } from && File.GetLastWriteTimeUtc(file) < from) continue;
                File.Delete(file);
                cleared.Add(name);
            }
            catch (Exception e) when (e is IOException or UnauthorizedAccessException) { } // still held: a live git's after all
        }
        return cleared;
    }

    sealed record GitStandIn(string? Path, TimeSpan? Wait);
    static readonly AsyncLocal<GitStandIn?> StandIn = new();

    /// <summary>For the tests: every git a round runs in this async flow is <paramref name="path"/> instead (a fake that
    /// dies on cue), and is ended after <paramref name="wait"/> rather than <see cref="GitWait"/>, until disposed. The tests
    /// beside it don't see it.</summary>
    public static IDisposable UseGit(string? path, TimeSpan? wait = null)
    {
        var before = StandIn.Value;
        StandIn.Value = new GitStandIn(path, wait);
        return new PutBack(() => StandIn.Value = before);
    }

    sealed class PutBack(Action undo) : IDisposable
    {
        public void Dispose() => undo();
    }

    // ----- git -----

    static (int Code, string Out, string Err) Git(string folder, params string[] args)
    {
        var (code, output, error) = RunGit(folder, args);
        return (code, output is null ? "" : Encoding.UTF8.GetString(output), error);
    }

    /// <summary>A blob's bytes (<c>:2:path</c> for ours, <c>:3:</c> theirs, <c>:1:</c> the ancestor); null when that stage
    /// has none (that side deleted it).</summary>
    static byte[]? Blob(string folder, string spec)
    {
        var (code, output, _) = RunGit(folder, "cat-file", "blob", spec);
        return code == 0 ? output : null;
    }

    static (int Code, byte[]? Out, string Err) RunGit(string folder, params string[] args)
    {
        GitRunner.Note(args); // a test counts what a round starts (WOR-0374)
        var psi = new ProcessStartInfo(StandIn.Value?.Path ?? "git")
        {
            WorkingDirectory = folder, RedirectStandardOutput = true, RedirectStandardError = true, UseShellExecute = false, CreateNoWindow = true,
            StandardErrorEncoding = Encoding.UTF8,
        };
        psi.ArgumentList.Add("-c"); psi.ArgumentList.Add("core.quotepath=off");
        foreach (var a in args) psi.ArgumentList.Add(a);
        psi.Environment["GIT_TERMINAL_PROMPT"] = "0";
        try
        {
            var started = DateTime.UtcNow.AddSeconds(-1); // file times are coarser than the clock
            using var p = Process.Start(psi)!;
            using var buffer = new MemoryStream();
            var copy = Pipes.CopyTo(p.StandardOutput.BaseStream, buffer, "git out"); // WOR-0331: on threads of their own, not the pool's
            var error = Pipes.ReadToEnd(p.StandardError, "git err");
            if (!p.WaitForExit(StandIn.Value?.Wait ?? GitWait))
            {
                try { p.Kill(entireProcessTree: true); } catch (InvalidOperationException) { }
                p.WaitForExit(TimeSpan.FromSeconds(10));
                // it held the index (or HEAD) while it ran: its lock would refuse every round after (WOR-0334), so the
                // locks made since it started, which only it can have made with the sync lock held, go with it
                ClearGitLocks(folder, olderThan: DateTime.MaxValue, since: started);
                return (-1, null, "git took too long");
            }
            p.WaitForExit();
            copy.Wait();
            return (p.ExitCode, buffer.ToArray(), error.Result);
        }
        catch (System.ComponentModel.Win32Exception) { return (-1, null, "git isn't installed or isn't on PATH"); }
    }
}

/// <summary>Refs read from git's own files with no git process (WOR-0374: a sync round's every git process costs ~0.1 s
/// idle and far more on a loaded machine). Answers only what the files plainly say: loose refs, <c>packed-refs</c>, a
/// worktree's own <c>HEAD</c> and the main checkout's (<c>main-worktree/HEAD</c>); anything else (reftable, a file it
/// can't read, a ref that loops) is <c>Sure: false</c>, and the caller asks git as before.</summary>
static class RefFiles
{
    /// <summary>What a ref names: <see cref="Sure"/> false when the files can't say; else <see cref="Sha"/>, null for a
    /// ref that isn't there (a branch with no commit yet).</summary>
    public readonly record struct Answer(bool Sure, string? Sha);

    /// <summary>The folder's own git folder (a worktree's <c>.git/worktrees/&lt;name&gt;</c>, a repo's <c>.git</c>), or null.</summary>
    public static string? GitDir(string folder)
    {
        try { return SyncLock.FileFor(folder) is { } mark ? Path.GetDirectoryName(mark) : null; }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException) { return null; }
    }

    /// <summary>What <paramref name="name"/> (<c>HEAD</c>, <c>refs/…</c> or <c>main-worktree/HEAD</c>) points at in
    /// <paramref name="folder"/>'s repo.</summary>
    public static Answer Resolve(string folder, string name)
    {
        try
        {
            if (GitDir(folder) is not { } gitDir || !Directory.Exists(gitDir)) return default;
            var common = gitDir;
            var commondir = Path.Combine(gitDir, "commondir");
            if (File.Exists(commondir))
            {
                var c = File.ReadAllText(commondir).Trim();
                common = Path.GetFullPath(Path.IsPathRooted(c) ? c : Path.Combine(gitDir, c));
            }
            if (Directory.Exists(Path.Combine(common, "reftable"))) return default;
            var dir = gitDir;
            if (name.StartsWith("main-worktree/", StringComparison.Ordinal)) { dir = common; name = name["main-worktree/".Length..]; }
            for (var depth = 0; depth < 5; depth++)
            {
                var shared = name.StartsWith("refs/", StringComparison.Ordinal)
                    && !name.StartsWith("refs/bisect/", StringComparison.Ordinal)
                    && !name.StartsWith("refs/worktree/", StringComparison.Ordinal)
                    && !name.StartsWith("refs/rewritten/", StringComparison.Ordinal);
                var file = Path.Combine(shared ? common : dir, name.Replace('/', Path.DirectorySeparatorChar));
                string? text = File.Exists(file) ? File.ReadAllText(file).Trim() : null;
                if (text is null)
                {
                    if (!shared) return default; // HEAD itself missing: not a layout this reads
                    return Packed(common, name) is { } packed ? new(true, packed) : new(true, null);
                }
                if (text.StartsWith("ref: ", StringComparison.Ordinal)) { name = text[5..].Trim(); continue; }
                return IsSha(text) ? new(true, text.ToLowerInvariant()) : default;
            }
            return default;
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException or ArgumentException or NotSupportedException)
        {
            return default;
        }
    }

    /// <summary>Both refs name the same commit: null when the files can't say for either, or either isn't there.</summary>
    public static bool? Same(string folder, string a, string b) =>
        Resolve(folder, a) is { Sure: true, Sha: { } x } && Resolve(folder, b) is { Sure: true, Sha: { } y } ? x == y : null;

    static string? Packed(string common, string name)
    {
        var file = Path.Combine(common, "packed-refs");
        if (!File.Exists(file)) return null;
        foreach (var line in File.ReadLines(file))
        {
            if (line.Length == 0 || line[0] is '#' or '^') continue;
            var space = line.IndexOf(' ');
            if (space > 0 && string.Equals(line[(space + 1)..].TrimEnd(), name, StringComparison.Ordinal) && IsSha(line[..space]))
                return line[..space].ToLowerInvariant();
        }
        return null;
    }

    static bool IsSha(string s) => s.Length is 40 or 64 && s.All(char.IsAsciiHexDigit);
}
