using System.Collections.Concurrent;

namespace Darg.Core.Sync;

public sealed record DargSyncResult(SyncResult Round, string Note)
{
    public SyncState State => Round.State;
    public bool Pushed => Round.Pushed;
    public IReadOnlyList<string> Pulled => Round.Pulled;
    public IReadOnlyList<SyncConflict> Conflicts => Round.Conflicts;
    public IReadOnlyList<CardRenumbered> Renumbered => Round.Renumbered;
}

public static class DargSync
{
    public static DargSyncResult Round(IFileStore files, IHubCli hub, string repo, MachineMark machine, string? account = null, bool markedPrivate = false,
        Func<SyncRequest, SyncRequest>? with = null, bool holdConversations = false)
    {
        var folder = Path.Combine(repo, ProjectData.FolderName);
        var target = DargRemote.For(repo, account, hub, markedPrivate);
        var request = new SyncRequest(folder, machine, hub, DargRemote.Branch, target.Remote, account)
        {
            Clashes = theirs => BoardSync.BeforeMerge(files, folder, theirs, RenumberScope.ForRepo(repo), machine),
            HoldConversations = holdConversations ? SyncRound.ConversationQuiet : null,
            RemoteUrl = target.Url,
        };
        var result = SyncRound.Run(with is null ? request : with(request));
        return new DargSyncResult(result, target.Note);
    }


    public static readonly TimeSpan MarkKept = TimeSpan.FromDays(1);

    static readonly ConcurrentDictionary<string, DateTime> Marks = new(StringComparer.OrdinalIgnoreCase);

    public static void Deleting(params string[] paths) => Deleting((IEnumerable<string>)paths);

    public static void Deleting(IEnumerable<string> paths, TimeProvider? time = null)
    {
        var now = (time ?? TimeProvider.System).GetUtcNow().UtcDateTime;
        foreach (var p in paths)
            if (Key(p) is { } k) Marks[k] = now;
        if (Marks.Count > 2000)
            foreach (var (k, when) in Marks)
                if (now - when > MarkKept) Marks.TryRemove(k, out _);
    }

    public static bool MadeByDarg(string path, TimeProvider? time = null)
    {
        var now = (time ?? TimeProvider.System).GetUtcNow().UtcDateTime;
        for (var k = Key(path); k is not null; k = Parent(k))
            if (Marks.TryGetValue(k, out var when) && now - when <= MarkKept) return true;
        return false;
    }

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
