namespace Darg.Core.Sync;

/// <summary>Where a synced folder stands after a round (AUT-0003), as the footer and the Sync panel read it.</summary>
public enum SyncKind
{
    /// <summary>Everything committed here is on the remote, and the remote's is here.</summary>
    Synced,
    /// <summary>A round is running, here or in another copy of Darg on this machine (which holds the lock).</summary>
    Syncing,
    /// <summary>Commits here the remote hasn't got yet (<see cref="SyncState.Ahead"/>), with nothing known to be wrong.</summary>
    ToPush,
    /// <summary>The remote couldn't be reached. Changes are committed here and go on the next round.</summary>
    Offline,
    /// <summary>The remote answered but refused (sign-in, a rejected push): <see cref="SyncState.Reason"/> is git's reason.</summary>
    CantPush,
    /// <summary>Files both machines changed, both sides kept (<see cref="SyncState.Conflicts"/> of them, unsettled).</summary>
    Conflict,
    /// <summary>The folder has no remote to sync with, so a round only commits.</summary>
    NoRemote,
    /// <summary>Sync is switched off for the project, or the folder isn't on its branch yet.</summary>
    Off,
}

/// <summary>A synced folder's state: its kind, when the round that set it ended, how many commits wait to go, how many
/// conflicts are unsettled, and why (git's reason cut to one line, for can't push; what happened, otherwise). Every field is
/// kept whatever the kind, so the footer can say "offline · 3 changes to push".</summary>
public sealed record SyncState(SyncKind Kind, DateTimeOffset When, int Ahead = 0, int Conflicts = 0, string Reason = "")
{
    public static SyncState Off(string reason = "", TimeProvider? clock = null) =>
        new(SyncKind.Off, (clock ?? TimeProvider.System).GetLocalNow(), Reason: reason);

    /// <summary>Files a mass deletion took that the round put back rather than committing their going (DAR-0005).</summary>
    public int Restored { get; init; }

    /// <summary>The state in a few words, as the footer says it: "synced", "syncing…", "3 changes to push", "offline · 3
    /// changes to push", "can't push: …", "1 conflict", "no remote", "off"; after a round that put deleted files back,
    /// "synced · put back 50 deleted files".</summary>
    public string Text => Restored switch
    {
        0 => Words,
        1 => $"{Words} · put back 1 deleted file",
        var n => $"{Words} · put back {n} deleted files",
    };

    string Words => Kind switch
    {
        SyncKind.Synced => "synced",
        SyncKind.Syncing => "syncing…",
        SyncKind.ToPush => ToPushText(Ahead),
        SyncKind.Offline => Ahead > 0 ? $"offline · {ToPushText(Ahead)}" : "offline",
        SyncKind.CantPush => $"can't push: {Reason}",
        SyncKind.Conflict => Conflicts == 1 ? "1 conflict" : $"{Conflicts} conflicts",
        SyncKind.NoRemote => "no remote",
        _ => "off",
    };

    static string ToPushText(int n) => n == 1 ? "1 change to push" : $"{n} changes to push";
}
