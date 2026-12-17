namespace Darg.Core.Sync;

public enum SyncKind
{
    Synced,
    Syncing,
    ToPush,
    Offline,
    CantPush,
    Conflict,
    NoRemote,
    Off,
}

public sealed record SyncState(SyncKind Kind, DateTimeOffset When, int Ahead = 0, int Conflicts = 0, string Reason = "")
{
    public static SyncState Off(string reason = "", TimeProvider? clock = null) =>
        new(SyncKind.Off, (clock ?? TimeProvider.System).GetLocalNow(), Reason: reason);

    public int Restored { get; init; }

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
