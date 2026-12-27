using Avalonia.Threading;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using Darg.Core;

namespace Darg.Desktop.ViewModels;

public partial class BoardViewModel
{
    public static TimeSpan WaitEvery { get; set; } = TimeSpan.FromMinutes(10);

    IUiTimer? _waitTimer;
    bool _sweeping, _sweepAgain;
    readonly Dictionary<string, (DateTime Asked, DateTime? Since)> _installed = new(StringComparer.OrdinalIgnoreCase);

    public int Sweeps { get; private set; }
    public IReadOnlyList<string> LastSweep { get; private set; } = [];

    string? BoardFolder(string board) =>
        _project.Boards is { } f && Services.Files.DirectoryExists(Path.Combine(f, board)) ? Path.Combine(f, board) : null;

    public string? BlockById(string id, string reason, string? until = null)
    {
        if (CardWait.OneLine(reason).Length == 0) return "Say why it's blocked.";
        if (CardIndex.Find(FileStore, _project.Boards, id.Trim()) is not { } c || BoardFolder(c.Board) is not { } folder) return $"No card {id} on this project's boards.";
        try { BoardStore.SetBlocked(FileStore, folder, c.Card.Id, reason, until); }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException or ArgumentException or System.Text.Json.JsonException) { return $"Couldn't block {c.Card.Id}: {e.Message}"; }
        Root._notice = $"{c.Card.Id} blocked and back in the backlog: {CardWait.OneLine(reason)}";
        ReloadAll();
        return null;
    }

    public string? UnblockById(string id)
    {
        if (CardIndex.Find(FileStore, _project.Boards, id.Trim()) is not { } c || BoardFolder(c.Board) is not { } folder) return $"No card {id} on this project's boards.";
        if (c.Card.Blocked is null) return $"{c.Card.Id} isn't marked blocked.";
        try { BoardStore.ClearBlocked(FileStore, folder, c.Card.Id); }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException or ArgumentException) { return $"Couldn't unblock {c.Card.Id}: {e.Message}"; }
        Root._notice = $"{c.Card.Id} unblocked: it's in {c.Column}, ready to pick up";
        ReloadAll();
        return null;
    }

    void SweepWaits()
    {
        var root = Root;
        if (root._disposed || root._all is not { } all) return;
        if (root._sweeping) { root._sweepAgain = true; return; }
        var blocked = all.Boards.SelectMany(b => CardIndex.Cards(b.Name, b)).Where(c => c.Card.Blocked is not null).ToList();
        if (blocked.Count == 0) { root._waitTimer?.Stop(); return; }
        var live = blocked.Where(c => AgentFor?.Invoke(c.Card.Id) is not null).Select(c => c.Card.Id).ToHashSet(StringComparer.OrdinalIgnoreCase);
        var boards = _project.Boards;
        root._sweeping = true;
        root._sweepAgain = false;
        if (root._waitTimer is null)
        {
            root._waitTimer = Services.Timers.Create(WaitEvery, () => { if (!root._disposed) root.SweepWaits(); });
        }
        if (!root._waitTimer.IsEnabled) root._waitTimer.Start();
        _ = Task.Run(() =>
        {
            var steps = CardWait.Sweep(blocked, Services.Clock.GetLocalNow().DateTime, live.Contains, root.InstalledSince);
            return steps.Count == 0 ? [] : CardWait.Apply(FileStore, steps, b => boards is null ? null : Path.Combine(boards, b));
        }).ContinueWith(t => Ui.Post(() =>
        {
            root._sweeping = false;
            if (root._disposed) return;
            root.Sweeps++;
            var done = t.IsCompletedSuccessfully ? t.Result : [];
            root.LastSweep = done;
            if (done.Count > 0)
            {
                root._notice = string.Join("; ", done);
                root.ReloadLater();
            }
            if (root._sweepAgain) root.SweepWaits();
        }), TaskScheduler.Default);
    }

    DateTime? InstalledSince(string commit)
    {
        lock (_installed)
            if (_installed.TryGetValue(commit, out var had) && Services.Clock.GetLocalNow().DateTime - had.Asked < TimeSpan.FromMinutes(5)) return had.Since;
        var since = InstalledCopy.Since(commit, _project.Repos, at: Services.Installed);
        lock (_installed) _installed[commit] = (Services.Clock.GetLocalNow().DateTime, since);
        return since;
    }

    void StopWaits() { _waitTimer?.Stop(); _waitTimer = null; }
}

public partial class CardEditor
{
    public bool IsWaiting => _card?.Card.Blocked is not null;
    public string WaitText => _card?.Card.Blocked is { } r ? CardWait.Text(r, _card.Card.BlockedUntil) : "";
    public string WaitEnds => _card?.Card is not { Blocked: not null } c ? ""
        : CardWait.ParseUntil(c.BlockedUntil).Kind switch
        {
            UntilKind.Date => "Darg clears it on that date and the card stays in the backlog, ready to pick up.",
            UntilKind.Installed => "Darg clears it once the installed copy of Darg has held that commit long enough.",
            _ => "Nothing clears it by itself: Clear block when the wait is over.",
        };
    public bool CanMarkBlocked => _card is not null && !IsWaiting && !_card.InDone;
    [ObservableProperty] [NotifyPropertyChangedFor(nameof(ShowMarkBlocked))] public partial bool MarkingBlocked { get; set; }
    public bool ShowMarkBlocked => CanMarkBlocked && !MarkingBlocked;
    [ObservableProperty] [NotifyCanExecuteChangedFor(nameof(BlockCommand))] public partial string BlockReason { get; set; } = "";
    [ObservableProperty] public partial string BlockUntil { get; set; } = "";

    [RelayCommand] void StartBlock() { MarkingBlocked = true; Error = ""; }
    [RelayCommand] void CancelBlock() { MarkingBlocked = false; BlockReason = ""; BlockUntil = ""; }
    bool CanBlock => BlockReason.Trim().Length > 0;

    [RelayCommand(CanExecute = nameof(CanBlock))]
    void Block()
    {
        if (_card is null) return;
        if (_board.BlockById(_card.Id, BlockReason, BlockUntil) is { } error) { Error = error; return; }
        _board.Root.Editor = null;
    }

    [RelayCommand]
    void Unblock()
    {
        if (_card is null) return;
        if (_board.UnblockById(_card.Id) is { } error) { Error = error; return; }
        _board.Root.Editor = null;
    }
}
