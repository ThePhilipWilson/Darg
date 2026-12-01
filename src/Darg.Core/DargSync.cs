namespace Darg.Core;

/// <summary>What a project's sync round did (DAR-0004): the round's result, and the words about where the branch went
/// (<see cref="DargRemote.Target.Note"/>) when it went nowhere.</summary>
public sealed record DargSyncResult(SyncResult Round, string Note)
{
    public SyncState State => Round.State;
    public bool Pushed => Round.Pushed;
    public IReadOnlyList<string> Pulled => Round.Pulled;
    public IReadOnlyList<SyncConflict> Conflicts => Round.Conflicts;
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
    public static DargSyncResult Round(string repo, string? account = null, bool markedPrivate = false,
        MachineMark? machine = null, Func<SyncRequest, SyncRequest>? with = null)
    {
        var folder = Path.Combine(repo, ProjectData.FolderName);
        // DargRemote reads remotes from the main checkout's config, which the worktree shares; it changes nothing there
        // but a missing -darg remote for a public repo
        var target = DargRemote.For(repo, account, markedPrivate);
        var request = new SyncRequest(folder, DargRemote.Branch, target.Remote, machine, account);
        var result = SyncRound.Run(with is null ? request : with(request));
        return new DargSyncResult(result, target.Note);
    }
}
