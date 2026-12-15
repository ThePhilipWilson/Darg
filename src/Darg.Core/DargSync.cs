using System.Collections.Concurrent;

namespace Darg.Core.Sync;

/// <summary>What a project's sync round did (DAR-0004): the round's result, and the words about where the branch went
/// (<see cref="DargRemote.Target.Note"/>) when it went nowhere.</summary>
public sealed record DargSyncResult(SyncResult Round, string Note)
{
    public SyncState State => Round.State;
    public bool Pushed => Round.Pushed;
    public IReadOnlyList<string> Pulled => Round.Pulled;
    public IReadOnlyList<SyncConflict> Conflicts => Round.Conflicts;
    public IReadOnlyList<CardRenumbered> Renumbered => Round.Renumbered;
}

/// <summary>The one sync round Sync now and Auto-sync call for a project (DAR-0004): <see cref="SyncRound"/> on the repo's
/// <c>.darg</c> worktree with the remote <see cref="DargRemote"/> picks (none when it picks none, so the round only
/// commits). Every git call runs in <c>.darg</c>, never the main checkout, so its HEAD, index and status are untouched.
/// Blocking (git and gh): call off the UI thread. Rounds on one folder take turns through <see cref="SyncLock"/>.</summary>
public static class DargSync
{
    /// <param name="repo">The project's repo (its main checkout); its <c>.darg</c> is what syncs.</param>
    /// <param name="account">The project's gh account, for the visibility read and the push.</param>
    /// <param name="markedPrivate">The person has said the repo is private (see <see cref="DargRemote.For"/>).</param>
    /// <param name="with">Changes the request (a test's waits, <see cref="SyncRequest.On"/> off).</param>
    /// <param name="holdConversations">Leave agents' conversation copies written in the last
    /// <see cref="SyncRound.ConversationQuiet"/> out of the commit (WOR-0343): Auto-sync's own rounds do; Sync now, closing
    /// and the leaving check commit everything.</param>
    public static DargSyncResult Round(IFileStore files, string repo, string? account = null, bool markedPrivate = false,
        MachineMark? machine = null, Func<SyncRequest, SyncRequest>? with = null, bool holdConversations = false)
    {
        var folder = Path.Combine(repo, ProjectData.FolderName);
        // DargRemote reads remotes from the main checkout's config, which the worktree shares; it changes nothing there
        // but a missing -darg remote for a public repo
        var target = DargRemote.For(repo, account, markedPrivate);
        var request = new SyncRequest(folder, DargRemote.Branch, target.Remote, machine, account)
        {
            // MER-0007: between fetch and merge, cards both machines numbered are renumbered here, references and all
            Clashes = theirs => BoardSync.BeforeMerge(files, folder, theirs, RenumberScope.ForRepo(repo), machine ?? Machines.This()),
            HoldConversations = holdConversations ? SyncRound.ConversationQuiet : null,
            RemoteUrl = target.Url, // read with the remotes, so the round doesn't ask git again (WOR-0374)
        };
        var result = SyncRound.Run(with is null ? request : with(request));
        return new DargSyncResult(result, target.Note);
    }

    // ----- deletions Darg makes itself (DAR-0005) -----

    /// <summary>How long a mark stands: long enough for the next round, which Auto-sync runs within a minute of a change,
    /// or the next Sync now; short enough that a path marked and never deleted can't hide a later loss for long.</summary>
    public static readonly TimeSpan MarkKept = TimeSpan.FromDays(1);

    static readonly ConcurrentDictionary<string, DateTime> Marks = new(StringComparer.OrdinalIgnoreCase);

    /// <summary>Darg is about to delete or move these files or folders (a folder covers everything in it), so a round's
    /// mass-delete guard (<see cref="SyncRound"/>) commits their going rather than putting them back. Every delete or move
    /// Darg makes in a project's data calls it first: a forgotten agent's folder, archived reports, a card deleted or moved
    /// on a board. Kept in this process only: Darg deletes and syncs in the same process, and a mark lost to a crash only
    /// means the files come back on the next round, never that a loss goes out.</summary>
    public static void Deleting(params string[] paths) => Deleting((IEnumerable<string>)paths);

    /// <inheritdoc cref="Deleting(string[])"/>
    public static void Deleting(IEnumerable<string> paths)
    {
        var now = DateTime.UtcNow;
        foreach (var p in paths)
            if (Key(p) is { } k) Marks[k] = now;
        if (Marks.Count > 2000)
            foreach (var (k, when) in Marks)
                if (now - when > MarkKept) Marks.TryRemove(k, out _);
    }

    /// <summary>Darg marked this file, or a folder holding it, as going within <see cref="MarkKept"/>.</summary>
    public static bool MadeByDarg(string path)
    {
        var now = DateTime.UtcNow;
        for (var k = Key(path); k is not null; k = Parent(k))
            if (Marks.TryGetValue(k, out var when) && now - when <= MarkKept) return true;
        return false;
    }

    /// <summary>Forgets the marks on these paths once a round has committed their going (a folder's mark stays until it
    /// runs out, as more of the folder may still go).</summary>
    public static void Committed(IEnumerable<string> paths)
    {
        foreach (var p in paths)
            if (Key(p) is { } k) Marks.TryRemove(k, out _);
    }

    static string? Key(string path)
    {
        if (string.IsNullOrWhiteSpace(path)) return null;
        try { return Path.GetFullPath(path).Replace('\\', '/').TrimEnd('/'); }
        catch (Exception e) when (e is ArgumentException or NotSupportedException or PathTooLongException) { return null; }
    }

    static string? Parent(string key)
    {
        var i = key.LastIndexOf('/');
        return i <= 0 ? null : key[..i];
    }
}
