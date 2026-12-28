using System.Diagnostics;
using System.Text;
using Darg.Core.Sync.Adapters;

namespace Darg.Core.Sync;

public sealed record SyncRequest(string Folder, MachineMark Machine, IHubCli Hub, string Branch = "darg", string? Remote = null, string? Account = null)
{
    public bool On { get; init; } = true;

    public TimeSpan NetworkWait { get; init; } = DefaultNetworkWait;

    public static TimeSpan DefaultNetworkWait { get; set; } = TimeSpan.FromSeconds(30);

    public TimeSpan LockWait { get; init; } = TimeSpan.FromMinutes(3);

    public TimeSpan? TakeOverAfter { get; init; }

    public Action<int>? BeforeMerge { get; init; }

    public Func<string, IReadOnlyList<CardRenumbered>>? Clashes { get; init; }

    public Func<IReadOnlyList<(char Status, string Path)>, string>? Describe { get; init; }

    public TimeSpan? HoldConversations { get; init; }

    public string? RemoteUrl { get; init; }

    public CancellationToken Cancel { get; init; }

    public IGit Git { get; init; } = GitRunner.Default.Git;

    public IFileStore Files { get; init; } = SyncLockSeams.Files;

    public TimeProvider Clock { get; init; } = TimeProvider.System;
}

public sealed record SyncPulled(string Folder, IReadOnlyList<string> Files);

public sealed record SyncResult(SyncState State, string? Committed, IReadOnlyList<string> Pulled, IReadOnlyList<SyncConflict> Conflicts, bool Pushed)
{
    public IReadOnlyList<string> Restored { get; init; } = [];

    public IReadOnlyList<CardRenumbered> Renumbered { get; init; } = [];
}

public sealed class SyncRound
{
    public static event Action<SyncPulled>? Pulled;

    public const string MachineTrailer = "Machine";

    readonly GitClient _git;
    readonly IFileStore _files;
    readonly TimeProvider _clock;

    SyncRound(GitClient git, IFileStore files, TimeProvider clock) { _git = git; _files = files; _clock = clock; }

    DateTime UtcNow => _clock.GetUtcNow().UtcDateTime;

    public static SyncResult Run(SyncRequest r)
    {
        using var _ = TimingLedger.Shared.Time("sync round");
        return new SyncRound(GitRunner.Default.With(r.Git), r.Files, r.Clock).RunRound(r);
    }

    SyncResult RunRound(SyncRequest r)
    {
        if (!r.On) return Done(SyncState.Off("sync is switched off for this project"));
        if (!DiskProjectData.IsSynced(r.Folder)) return Done(SyncState.Off("this folder isn't on its own branch yet"));
        var machine = r.Machine;

        SyncResult result;
        using (var held = SyncLock.Take(r.Folder, r.LockWait, r.TakeOverAfter, cancel: r.Cancel, files: r.Files, time: r.Clock))
        {
            if (held is null)
                return Done(new SyncState(SyncKind.Syncing, _clock.GetLocalNow(), Ahead(r), Conflicts(r.Folder), "another copy of Darg is syncing this folder"));
            var restored = new List<string>();
            var renumbered = new List<CardRenumbered>();
            result = Locked(r, machine, restored, renumbered);
            if (restored.Count > 0) result = result with { Restored = restored, State = result.State with { Restored = restored.Count } };
            if (renumbered.Count > 0) result = result with { Renumbered = renumbered };
        }
        if (result.Pulled.Count > 0) Pulled?.Invoke(new SyncPulled(r.Folder, result.Pulled));
        return result;
    }

    SyncResult Done(SyncState s) => new(s, null, [], [], false);

    SyncResult Locked(SyncRequest r, MachineMark machine, List<string> restored, List<CardRenumbered> renumbered)
    {
        var f = r.Folder;
        ClearGitLocks(f, olderThan: UtcNow - StaleGitLock, files: _files);
        if (RefFiles.GitDir(f, _files) is { } gitDir ? _files.Exists(Path.Combine(gitDir, "MERGE_HEAD")) : Git(f, "rev-parse", "-q", "--verify", "MERGE_HEAD").Code == 0)
            Git(f, "merge", "--abort");

        if (CheckoutTracking(f) is { } why) return Done(State(SyncKind.CantPush, r, why));

        var (committed, commitError) = Commit(f, machine, restored, r.Describe, r.HoldConversations);
        if (commitError is not null) return Done(State(SyncKind.CantPush, r, $"couldn't commit: {commitError}"));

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
            if (fetch.TimedOut && IsLocalUrl(url))
                fetch = Repo.TalkVia(r.Git, r.Hub, f, url, r.Account, r.NetworkWait, "fetch", "--quiet", "--no-tags", r.Remote,
                    $"+refs/heads/{r.Branch}:refs/remotes/{r.Remote}/{r.Branch}");
            var remoteHasIt = fetch.Code == 0;
            if (!remoteHasIt && !(fetch.Error + fetch.Output).Contains("couldn't find remote ref", StringComparison.OrdinalIgnoreCase))
                return new(Failed(r, fetch, url), committed, pulled, met, false);

            var theirs = $"refs/remotes/{r.Remote}/{r.Branch}";
            if (remoteHasIt)
            {
                if (UpToDate(f, theirs) is true) r.BeforeMerge?.Invoke(0);
                else
                {
                    var merged = Merge(r, machine, restored, renumbered);
                    pulled.AddRange(merged.Changed.Where(p => !pulled.Contains(p)));
                    met.AddRange(merged.Kept);
                    if (merged.Error is not null) return new(State(SyncKind.CantPush, r, merged.Error), committed, pulled, met, false);
                    if (merged.Committed is not null) committed = committed is null ? merged.Committed : $"{committed}; {merged.Committed}";
                }
                var same = RefFiles.Same(f, "HEAD", theirs, _files);
                if ((same ?? Ahead(r) == 0)) return new(State(SyncKind.Synced, r, ahead: 0), committed, pulled, met, false);
            }
            var push = Talk(f, url, r, "push", "--porcelain", r.Remote, $"refs/heads/{r.Branch}:refs/heads/{r.Branch}");
            var outcome = LeavingCheck.Outcome(push);
            if (outcome == LeavingCheck.PushOutcome.Pushed)
            {
                var followed = RefFiles.Same(f, "HEAD", theirs, _files) is true
                    || Git(f, "update-ref", theirs, "HEAD").Code == 0;
                return new(State(SyncKind.Synced, r, ahead: followed ? 0 : null), committed, pulled, met, true);
            }
            if (outcome == LeavingCheck.PushOutcome.Behind && attempt == 0) continue;
            return new(Failed(r, push, url), committed, pulled, met, false);
        }
    }

    GitReply Talk(string f, string url, SyncRequest r, params string[] args)
    {
        var reply = Repo.TalkVia(r.Git, r.Hub, f, url, r.Account, r.NetworkWait, args);
        if (reply.TimedOut)
        {
            Thread.Sleep(DiedRetry);
            return Repo.TalkVia(r.Git, r.Hub, f, url, r.Account, r.NetworkWait, args);
        }
        foreach (var pause in StartFailure.Pauses)
        {
            if (!StartFailure.Is(reply.Code, reply.Output, reply.Error)) break;
            Thread.Sleep(pause);
            reply = Repo.TalkVia(r.Git, r.Hub, f, url, r.Account, r.NetworkWait, args);
        }
        return reply;
    }

    SyncState Failed(SyncRequest r, GitReply reply, string url) =>
        reply.TimedOut && IsLocalUrl(url)
            ? State(SyncKind.CantPush, r, "git took too long to reach a folder on this disk")
            : LeavingCheck.Outcome(reply) == LeavingCheck.PushOutcome.Offline
            ? State(SyncKind.Offline, r, FirstLine(reply))
            : State(SyncKind.CantPush, r, FirstLine(reply));

    internal static bool IsLocalUrl(string url) =>
        url.StartsWith("file:", StringComparison.OrdinalIgnoreCase) || (!url.Contains("://") && Path.IsPathRooted(url));

    SyncState State(SyncKind kind, SyncRequest r, string reason = "", int? ahead = null)
    {
        var conflicts = Conflicts(r.Folder);
        var n = ahead ?? Ahead(r);
        if (kind == SyncKind.Synced && n > 0) kind = SyncKind.ToPush;
        if (conflicts > 0 && kind is not SyncKind.Off) kind = SyncKind.Conflict;
        return new SyncState(kind, _clock.GetLocalNow(), n, conflicts, reason);
    }

    int Conflicts(string folder) => SyncConflicts.List(folder, _files).Count;

    int Ahead(SyncRequest r)
    {
        var tracking = r.Remote is null ? null : $"refs/remotes/{r.Remote}/{r.Branch}";
        if (tracking is not null && Count(Git(r.Folder, "rev-list", "--count", $"{tracking}..HEAD")) is { } n) return n;
        return Count(Git(r.Folder, "rev-list", "--count", "HEAD", "--not", "--remotes")) ?? 0;

        static int? Count((int Code, string Out, string Err) reply) => reply.Code == 0 && int.TryParse(reply.Out.Trim(), out var c) ? c : null;
    }

    (string? Message, string? Error) Commit(string f, MachineMark machine, List<string> restored,
        Func<IReadOnlyList<(char Status, string Path)>, string>? describe, TimeSpan? hold = null)
    {
        var add = Step(f, "add", "-A");
        if (add.Code != 0) return (null, Why("git add", add));
        var (guardError, guardListed) = Guard(f, restored);
        if (guardError is not null) return (null, guardError);
        var staged = guardListed;
        if (staged is null)
        {
            var listed = Step(f, "diff", "--cached", "--name-status", "--no-renames", "-z");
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
        var commit = Step(f, "commit", "-q", "-m", message, "-m", Trailer(machine));
        if (commit.Code != 0) return (null, Why("git commit", commit));
        DargSync.Committed(staged.Where(c => c.Status == 'D').Select(c => Path.Combine(f, c.Path)));
        return (message, null);
    }


    public static readonly TimeSpan ConversationQuiet = TimeSpan.FromMinutes(10);

    public static bool IsConversation(string path)
    {
        var seg = path.Replace('\\', '/').Split('/');
        return seg.Length == 4 && seg[0] is "agents" or "chats" && seg[1].Length > 0
            && seg[2] == SessionCarry.FolderName && seg[3].EndsWith(".jsonl", StringComparison.OrdinalIgnoreCase);
    }

    (string? Error, HashSet<string> Held) Hold(string f, IReadOnlyList<(char Status, string Path)> staged, TimeSpan quiet)
    {
        var since = UtcNow - quiet;
        var held = staged
            .Where(c => c.Status != 'D' && IsConversation(c.Path) && WrittenSince(_files, Path.Combine(f, c.Path), since))
            .Select(c => c.Path).ToHashSet(StringComparer.Ordinal);
        if (held.Count == 0) return (null, held);
        var hasHead = HasHead(f) ?? Step(f, "rev-parse", "-q", "--verify", "HEAD").Code == 0;
        string[] unstage = hasHead ? ["--literal-pathspecs", "reset", "-q", "--"] : ["--literal-pathspecs", "rm", "--cached", "-q", "--"];
        var back = Step(f, [.. unstage, .. held]);
        return back.Code == 0 ? (null, held) : ($"couldn't hold back {held.Count} conversation copies: {Why("git reset", back)}", []);

        static bool WrittenSince(IFileStore files, string file, DateTime since)
        {
            try { return files.LastWriteUtc(file) > since; }
            catch (Exception e) when (e is IOException or UnauthorizedAccessException) { return true; }
        }
    }


    public const int MassDelete = 10;

    (string? Error, List<(char Status, string Path)>? Staged) Guard(string f, List<string> restored)
    {
        if (HasHead(f) is not { } hasHead)
        {
            var head = Step(f, "rev-parse", "-q", "--verify", "HEAD");
            if (Died(head)) return (Why("git rev-parse", head), null);
            hasHead = head.Code == 0;
        }
        if (!hasHead) return (null, null);
        var diff = Step(f, "diff", "--cached", "--name-status", "--find-renames", "-z", "HEAD");
        if (diff.Code != 0) return ($"couldn't read what the stage deletes: {Why("git diff", diff)}", null);
        var staged = Split(diff.Out);
        var deleted = Changes(diff.Out, renames: true)
            .Where(c => c.Status == 'D' && !DargSync.MadeByDarg(Path.Combine(f, c.Path)))
            .Select(c => c.Path).ToList();
        if (deleted.Count == 0) return (null, staged);
        var lost = deleted.Count > MassDelete || AWholeBoard(f, deleted) ? deleted : TakenByCheckout(f, deleted);
        if (lost.Count == 0) return (null, staged);

        var list = Path.Combine(Path.GetTempPath(), $"darg-restore-{Guid.NewGuid():N}.txt");
        try
        {
            _files.WriteAllBytes(list, new UTF8Encoding(false).GetBytes(string.Concat(lost.Select(p => p + "\0"))));
            var back = Git(f, "--literal-pathspecs", "restore", "--source=HEAD", "--staged", "--worktree",
                $"--pathspec-from-file={list}", "--pathspec-file-nul");
            if (back.Code != 0) return ($"couldn't put back {Count(lost.Count, "deleted file")}: {FirstLine(back.Err + back.Out)}", null);
        }
        finally { try { _files.Delete(list); } catch (IOException) { } }
        restored.AddRange(lost.Where(p => !restored.Contains(p)));
        return (null, null);
    }

    bool? HasHead(string f) => RefFiles.Resolve(f, "HEAD", _files) is { Sure: true } head ? head.Sha is not null : null;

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

    bool AWholeBoard(string f, IReadOnlyCollection<string> lost)
    {
        var gone = lost.Where(p => p.StartsWith("tasks/", StringComparison.Ordinal)).ToHashSet(StringComparer.Ordinal);
        foreach (var board in gone.Select(p => p.Split('/')).Where(s => s.Length > 2).Select(s => s[1]).Distinct())
        {
            var had = Paths(Git(f, "--literal-pathspecs", "ls-tree", "-r", "--name-only", "-z", "HEAD", "--", $"tasks/{board}/").Out);
            if (had.Count > 0 && had.All(gone.Contains)) return true;
        }
        return false;
    }


    string? InCodeCheckout(string f)
    {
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

    string? CheckoutTracking(string f)
    {
        if (InCodeCheckout(f) is not { } rel) return null;
        var at = RefFiles.Resolve(f, "main-worktree/HEAD", _files) is { Sha: { } sha } ? $"{Path.GetFullPath(f)}|{sha}" : null;
        if (at is not null && Tracking.TryGetValue(at, out var kept)) return kept;
        var tracked = Git(f, "ls-tree", "-r", "--name-only", "-z", "main-worktree/HEAD", "--", rel + "/");
        if (tracked.Code != 0) return null;
        var n = Paths(tracked.Out).Count;
        var why = n == 0 ? null
            : $"the code checkout is on a commit that tracks {Count(n, "file")} in {rel} (a checkout, or a pull or rebase stopped part way), " +
              "so nothing is synced until it moves off it";
        if (at is not null && RefFiles.Resolve(f, "main-worktree/HEAD", _files) is { Sha: { } still } && at.EndsWith("|" + still, StringComparison.Ordinal))
        {
            if (Tracking.Count > 200) Tracking.Clear();
            Tracking[at] = why;
        }
        return why;
    }

    static readonly System.Collections.Concurrent.ConcurrentDictionary<string, string?> Tracking = new(StringComparer.OrdinalIgnoreCase);

    List<string> TakenByCheckout(string f, IReadOnlyList<string> deleted)
    {
        if (InCodeCheckout(f) is not { } rel) return [];
        var log = Git(f, "log", "-g", "--format=%H %gd", "--date=unix", "-n", "1000", "main-worktree/HEAD");
        if (log.Code != 0) return [];
        var since = _clock.GetUtcNow() - DargSync.MarkKept;
        var commits = log.Out.Split('\n', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries)
            .Select(l => l.Split(' ', 2)).Where(p => p.Length == 2 && Moved(p[1]) is { } at && at >= since)
            .Select(p => p[0]).Distinct().ToList();
        if (commits.Count == 0) return [];

        var check = GitRunner.Default.RunWithInput(f, GitRunner.DefaultTimeout, string.Concat(commits.Select(c => $"{c}:{rel}\n")), "cat-file", "--batch-check");
        if (!check.Ok) return [];
        var trees = check.Output.Split('\n', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries)
            .Select(l => l.Split(' ')).Where(p => p.Length == 3 && p[1] == "tree").Select(p => p[0]).Distinct();
        var had = new HashSet<string>(StringComparer.Ordinal);
        foreach (var tree in trees) had.UnionWith(Paths(Git(f, "ls-tree", "-r", "--name-only", "-z", tree).Out));
        return deleted.Where(had.Contains).ToList();

        static DateTimeOffset? Moved(string selector)
        {
            var open = selector.LastIndexOf("@{", StringComparison.Ordinal);
            return open >= 0 && long.TryParse(selector[(open + 2)..].TrimEnd('}'), out var unix) ? DateTimeOffset.FromUnixTimeSeconds(unix) : null;
        }
    }

    bool? UpToDate(string f, string theirs)
    {
        if (RefFiles.Same(f, "HEAD", theirs, _files) is true) return true;
        return Git(f, "merge-base", "--is-ancestor", theirs, "HEAD").Code switch { 0 => true, 1 => false, _ => null };
    }

    sealed record MergeOutcome(IReadOnlyList<string> Changed, IReadOnlyList<SyncConflict> Kept, string? Committed, string? Error);

    MergeOutcome Merge(SyncRequest r, MachineMark machine, List<string> restored, List<CardRenumbered> renumbered)
    {
        var f = r.Folder;
        var theirs = $"refs/remotes/{r.Remote}/{r.Branch}";
        if (r.Clashes is { } clashes)
        {
            try { renumbered.AddRange(clashes(theirs)); }
            catch (Exception e) when (e is IOException or UnauthorizedAccessException or ArgumentException or InvalidOperationException)
            {
                return new([], [], null, $"couldn't renumber the cards both machines numbered: {e.Message}");
            }
        }
        var before = RefFiles.Resolve(f, "HEAD", _files) is { Sha: { } sha } ? sha : Git(f, "rev-parse", "HEAD").Out.Trim();
        string? committed = null;
        (int Code, string Out, string Err) merge = default;
        for (var attempt = 0; attempt < 2; attempt++)
        {
            r.BeforeMerge?.Invoke(attempt);
            merge = Git(f, "merge", "--no-edit", "--allow-unrelated-histories", "-m", "Darg: merged the other machine's changes",
                "-m", Trailer(machine), theirs);
            if (merge.Code == 0 || !WroteMeanwhile(merge.Err + merge.Out)) break;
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
            kept.AddRange(SyncConflicts.KeepAll(f, sides, null, _files, _clock));
            var add = Git(f, "add", "-A");
            var done = add.Code == 0 ? Git(f, "commit", "-q", "--no-edit", "-m", $"Darg: merged the other machine's changes, {Count(sides.Count, "conflict")} kept both sides", "-m", Trailer(machine)) : add;
            if (done.Code != 0)
            {
                Git(f, "merge", "--abort");
                return new([], [], committed, $"couldn't finish the merge: {FirstLine(done.Err + done.Out)}");
            }
        }
        var changed = RefFiles.Resolve(f, "HEAD", _files) is { Sha: { } after } && after == before ? []
            : Paths(Git(f, "diff", "--name-only", "--no-renames", "-z", before, "HEAD").Out);
        return new(changed, kept, committed, null);
    }

    static bool WroteMeanwhile(string said) =>
        said.Contains("local changes to the following files would be overwritten", StringComparison.OrdinalIgnoreCase)
        || said.Contains("untracked working tree files would be overwritten", StringComparison.OrdinalIgnoreCase)
        || said.Contains("untracked working tree files would be removed", StringComparison.OrdinalIgnoreCase);

    public static string Trailer(MachineMark m) => $"{MachineTrailer}: {m.Name} ({m.Id}, {m.Os})";

    public static MachineMark? ParseTrailer(string? value)
    {
        var v = value?.Trim() ?? "";
        var open = v.LastIndexOf('(');
        if (open < 0 || !v.EndsWith(')')) return null;
        var parts = v[(open + 1)..^1].Split(',', 2, StringSplitOptions.TrimEntries);
        return parts.Length == 2 && parts[0].Length > 0 ? new MachineMark(parts[0], v[..open].Trim(), parts[1]) : null;
    }

    MachineMark? MachineOf(string f, string rev, string path)
    {
        var (code, output, _) = Git(f, "log", "-1", $"--format=%(trailers:key={MachineTrailer},valueonly)", rev, "--", path);
        return code == 0 ? ParseTrailer(output.Split('\n').FirstOrDefault(l => l.Trim().Length > 0)) : null;
    }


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

    public static string? Refuses(string message)
    {
        var unknown = message.Split([' ', ',', ':', ';', '\n', '\r', '\t'], StringSplitOptions.RemoveEmptyEntries)
            .Count(w => !w.All(char.IsAsciiDigit) && !Words.Contains(w));
        return unknown == 0 ? null
            : $"refused the commit: its message held {(unknown == 1 ? "a word" : $"{unknown} words")} Darg's messages are never made of " +
              "(a name may be one), so nothing was committed";
    }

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


    static bool Died((int Code, string Out, string Err) r) => StartFailure.Is(r.Code, r.Out, r.Err);

    public static readonly TimeSpan DiedRetry = TimeSpan.FromSeconds(1);

    (int Code, string Out, string Err) Step(string f, params string[] args)
    {
        var r = Git(f, args);
        foreach (var pause in StartFailure.Pauses)
        {
            if (!Died(r)) return r;
            Thread.Sleep(pause);
            r = Git(f, args);
        }
        return r;
    }

    static string Why(string step, (int Code, string Out, string Err) r)
    {
        var said = (r.Err + "\n" + r.Out).Trim();
        if (said.Length > 0)
        {
            var at = said.LastIndexOf("(lock cause: ", StringComparison.Ordinal);
            var line = FirstLine(said);
            return at >= 0 && !line.Contains("(lock cause: ", StringComparison.Ordinal)
                ? $"{step}: {line} {said[at..].Trim()}"
                : $"{step}: {line}";
        }
        return $"{step} exited {ExitText(r.Code)} and said nothing";
    }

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


    public static readonly TimeSpan StaleGitLock = TimeSpan.FromMinutes(2);

    public static readonly TimeSpan GitWait = TimeSpan.FromSeconds(60);

    public static List<string> ClearGitLocks(string folder, DateTime olderThan, DateTime? since = null, List<string>? failed = null, IFileStore? files = null)
    {
        files ??= SyncLockSeams.Files;
        var cleared = new List<string>();
        if (SyncLock.FileFor(folder, files) is not { } mark || Path.GetDirectoryName(mark) is not { } gitDir || !files.DirectoryExists(gitDir)) return cleared;
        foreach (var file in files.Files(gitDir, "*.lock"))
        {
            var name = Path.GetFileName(file);
            if (string.Equals(name, SyncLock.FileName, StringComparison.OrdinalIgnoreCase)) continue;
            try
            {
                if (files.LastWriteUtc(file) >= olderThan) continue;
                if (since is { } from && files.LastWriteUtc(file) < from) continue;
                files.Delete(file);
                cleared.Add(name);
            }
            catch (Exception e) when (e is IOException or UnauthorizedAccessException) { failed?.Add(GitLockCause.DeleteFailed(name, e.Message)); }
        }
        return cleared;
    }


    (int Code, string Out, string Err) Git(string folder, params string[] args)
    {
        var (code, output, error) = RunGit(folder, args);
        return (code, output is null ? "" : Encoding.UTF8.GetString(output), error);
    }

    byte[]? Blob(string folder, string spec)
    {
        var (code, output, _) = RunGit(folder, "cat-file", "blob", spec);
        return code == 0 ? output : null;
    }

    (int Code, byte[]? Out, string Err) RunGit(string folder, params string[] args)
    {
        var started = UtcNow.AddSeconds(-1);
        var o = _git.Bytes(folder, GitWait, null, null, args);
        if (o.TimedOut)
        {
            var failed = new List<string>();
            ClearGitLocks(folder, olderThan: DateTime.MaxValue, since: started, failed, _files);
            var cause = GitLockCause.FromGitSaid(o.Stderr) ?? failed.FirstOrDefault();
            return (-1, null, cause is null ? "git took too long" : $"git took too long ({cause})");
        }
        var stderr = o.Stderr;
        if (o.Code != 0 && GitLockCause.FromGitSaid(stderr) is { } named) stderr = $"{stderr.TrimEnd()}\n(lock cause: {named})";
        return (o.Code, o.Code == -1 && o.Stdout.Length == 0 ? null : o.Stdout, stderr);
    }
}
static class RefFiles
{
    public readonly record struct Answer(bool Sure, string? Sha);

    public static string? GitDir(string folder, IFileStore? files = null)
    {
        try { return SyncLock.FileFor(folder, files) is { } mark ? Path.GetDirectoryName(mark) : null; }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException) { return null; }
    }

    public static Answer Resolve(string folder, string name, IFileStore? files = null)
    {
        files ??= SyncLockSeams.Files;
        try
        {
            if (GitDir(folder, files) is not { } gitDir || !files.DirectoryExists(gitDir)) return default;
            var common = gitDir;
            var commondir = Path.Combine(gitDir, "commondir");
            if (files.Exists(commondir))
            {
                var c = files.ReadAllText(commondir).Trim();
                common = Path.GetFullPath(Path.IsPathRooted(c) ? c : Path.Combine(gitDir, c));
            }
            if (files.DirectoryExists(Path.Combine(common, "reftable"))) return default;
            var dir = gitDir;
            if (name.StartsWith("main-worktree/", StringComparison.Ordinal)) { dir = common; name = name["main-worktree/".Length..]; }
            for (var depth = 0; depth < 5; depth++)
            {
                var shared = name.StartsWith("refs/", StringComparison.Ordinal)
                    && !name.StartsWith("refs/bisect/", StringComparison.Ordinal)
                    && !name.StartsWith("refs/worktree/", StringComparison.Ordinal)
                    && !name.StartsWith("refs/rewritten/", StringComparison.Ordinal);
                var file = Path.Combine(shared ? common : dir, name.Replace('/', Path.DirectorySeparatorChar));
                string? text = files.Exists(file) ? files.ReadAllText(file).Trim() : null;
                if (text is null)
                {
                    if (!shared) return default;
                    return Packed(files, common, name) is { } packed ? new(true, packed) : new(true, null);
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

    public static bool? Same(string folder, string a, string b, IFileStore? files = null) =>
        Resolve(folder, a, files) is { Sure: true, Sha: { } x } && Resolve(folder, b, files) is { Sure: true, Sha: { } y } ? x == y : null;

    static string? Packed(IFileStore files, string common, string name)
    {
        var file = Path.Combine(common, "packed-refs");
        if (!files.Exists(file)) return null;
        foreach (var line in files.ReadAllLines(file))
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
