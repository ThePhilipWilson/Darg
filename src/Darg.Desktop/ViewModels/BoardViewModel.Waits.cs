using Avalonia.Threading;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using Darg.Core;

namespace Darg.Desktop.ViewModels;

/// <summary>Cards blocked by something that isn't a card (WOR-0248, <see cref="CardWait"/>): set and cleared from the panel
/// and the API by id, and kept by Darg itself. After every pass that reads the boards, and every <see cref="WaitEvery"/> for
/// waits that end with time, <see cref="SweepWaits"/> moves a blocked card found outside the backlog (with no agent on it)
/// back there, and clears one whose Blocked until has come. Its git calls (an <c>installed</c> wait) run off the UI thread.</summary>
public partial class BoardViewModel
{
    /// <summary>How often the sweep runs with no board change, for a date or installed wait to end on its own.</summary>
    public static TimeSpan WaitEvery { get; set; } = TimeSpan.FromMinutes(10);

    DispatcherTimer? _waitTimer;
    bool _sweeping, _sweepAgain;
    /// <summary>When the installed copy first held each commit asked about, and when that was asked (git is asked again after a few minutes).</summary>
    readonly Dictionary<string, (DateTime Asked, DateTime? Since)> _installed = new(StringComparer.OrdinalIgnoreCase);

    /// <summary>For the tests: how many sweeps have finished, and what the last one did.</summary>
    public int Sweeps { get; private set; }
    public IReadOnlyList<string> LastSweep { get; private set; } = [];

    /// <summary>The folder of a board of this project, by name; null when there's none.</summary>
    string? BoardFolder(string board) =>
        _project.Boards is { } f && Directory.Exists(Path.Combine(f, board)) ? Path.Combine(f, board) : null;

    /// <summary>Mark a card blocked with a reason (and optionally when that ends), moving it to the backlog. Returns null when
    /// done, else why not.</summary>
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

    /// <summary>Clear a card's Blocked lines; it stays where it is (the backlog), ready to pick up. Null when done, else why not.</summary>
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

    /// <summary>Keep the project's blocked cards (the root's): see the class summary. Cheap when no card is blocked: it looks
    /// only at the boards the last pass read.</summary>
    void SweepWaits()
    {
        var root = Root;
        if (root._disposed || root._all is not { } all) return;
        if (root._sweeping) { root._sweepAgain = true; return; }
        var blocked = all.Boards.SelectMany(b => CardIndex.Cards(b.Name, b)).Where(c => c.Card.Blocked is not null).ToList();
        if (blocked.Count == 0) { root._waitTimer?.Stop(); return; }
        // what is live is the UI thread's to say; the sweep itself (git for an installed wait, the file writes) runs off it
        var live = blocked.Where(c => AgentFor?.Invoke(c.Card.Id) is not null).Select(c => c.Card.Id).ToHashSet(StringComparer.OrdinalIgnoreCase);
        var repos = _project.Repos.ToList();
        var boards = _project.Boards;
        root._sweeping = true;
        root._sweepAgain = false;
        if (root._waitTimer is null)
        {
            root._waitTimer = new DispatcherTimer(WaitEvery, DispatcherPriority.Background, (_, _) => { if (!root._disposed) root.SweepWaits(); });
        }
        if (!root._waitTimer.IsEnabled) root._waitTimer.Start();
        _ = Task.Run(() =>
        {
            var steps = CardWait.Sweep(blocked, DateTime.Now, live.Contains, root.InstalledSince);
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

    /// <summary>When the installed copy first held the commit (<see cref="InstalledCopy.Since"/>), kept 5 minutes. Off the UI thread.</summary>
    DateTime? InstalledSince(string commit)
    {
        lock (_installed)
            if (_installed.TryGetValue(commit, out var had) && DateTime.Now - had.Asked < TimeSpan.FromMinutes(5)) return had.Since;
        var since = InstalledCopy.Since(commit, _project.Repos);
        lock (_installed) _installed[commit] = (DateTime.Now, since);
        return since;
    }

    void StopWaits() { _waitTimer?.Stop(); _waitTimer = null; }
}

/// <summary>The panel's Blocked part (WOR-0248): the reason shown with Clear block when the card is blocked, else
/// ⛔ Mark blocked, which opens a reason box and a Blocked until box.</summary>
public partial class CardEditor
{
    /// <summary>The card is marked blocked (its Blocked line).</summary>
    public bool IsWaiting => _card?.Card.Blocked is not null;
    /// <summary>"Blocked: reason (until …)", for the banner.</summary>
    public string WaitText => _card?.Card.Blocked is { } r ? CardWait.Text(r, _card.Card.BlockedUntil) : "";
    /// <summary>What ends the wait, said plainly: when Darg clears it by itself, or that it won't.</summary>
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

    /// <summary>Mark it blocked and send it to the backlog. The panel closes first, as Send back's does: the card has moved.</summary>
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
