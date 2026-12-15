using System.Globalization;
using System.Collections.ObjectModel;
using Avalonia.Threading;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using Darg.Core;

namespace Darg.Desktop.ViewModels;

/// <summary>A project's card queues (WOR-0212): named lists of cards Darg works one at a time, starting an agent on the
/// next as the one before finishes (<see cref="QueueRun"/> has the rules). Shown as a strip above the board; run from here
/// whatever is on screen. It looks again whenever a board is read, and every few seconds while a queue is running, reading
/// the boards off the UI thread.</summary>
public partial class QueuesViewModel : ObservableObject
{
    /// <summary>What starts the claude of the QA check (WOR-0492); null: the real one.</summary>
    public IAgentLauncher? Launcher { get; set; }

    readonly ProjectConfig _config;
    readonly AgentsViewModel _agents;
    readonly IFileStore _fileStore;
    readonly string _file;
    readonly List<CardQueue> _queues;
    readonly DispatcherTimer _timer;
    readonly HashSet<string> _checking = new(StringComparer.OrdinalIgnoreCase);
    Dictionary<string, BoardCard> _index = new(StringComparer.OrdinalIgnoreCase);
    bool _reading, _again;

    /// <summary>Start an agent on a card as Work on does (the board's <see cref="BoardViewModel.StartQueued"/>): null
    /// when started, else why not.</summary>
    public Func<string, string?>? Start { get; set; }
    /// <summary>Start a card for a queue that names a profile or a flow (WOR-0246): the card, the profile, the flow; null when
    /// started, else why not. Without it (or for a queue that names neither) <see cref="Start"/> is used.</summary>
    public Func<string, string?, string?, string?>? StartWith { get; set; }
    /// <summary>The board redraws its tiles (their queue chips and menus, and which cards sit in the lanes).</summary>
    public Action? Changed { get; set; }
    /// <summary>A queued card's full tile from the board on screen (WOR-0220), or null when its board isn't showing.</summary>
    public Func<string, CardViewModel?>? TileFor { get; set; }
    /// <summary>Open a card's panel by id (a plain lane tile, for a card whose board isn't showing).</summary>
    public Action<string>? OpenCard { get; set; }
    /// <summary>Ask the QA check (Haiku by default; tests may swap it).</summary>
    Func<string, Task<string?>>? _ask;
    public Func<string, Task<string?>> Ask { get => _ask ?? (prompt => Haiku.Ask(prompt, QueueCheck.Timeout, Launcher)); set => _ask = value; }

    public ObservableCollection<QueueViewModel> Queues { get; } = [];

    /// <summary>The name of the queue that started a card (WOR-0249: the token ledger files its agents' turns there), or
    /// null when none did.</summary>
    public string? QueueOf(string cardId) => _queues.FirstOrDefault(q => q.IsStarted(cardId))?.Name;
    public bool HasQueues => Queues.Count > 0;
    public bool ShowsStrip => Queues.Any(q => q.IsShown) || IsMaking;

    /// <summary>The boards on screen (WOR-0239): null while the All board shows (every queue shows), else the names of the
    /// boards drawn. A queue shows only when one of its cards is on a board showing (an empty one, or one whose cards no
    /// board has, shows everywhere: nothing ties it to a board).</summary>
    public Func<IReadOnlyCollection<string>?>? Showing { get; set; }

    internal bool ShowsQueue(CardQueue q) => Showing?.Invoke() is not { } boards || BelongsTo(q, boards);

    /// <summary>The queue is one of these boards' (MER-0010: a card's menu lists only its board's queues): one of its cards
    /// is on one of them, or it ties to no board (empty, or a card no board has), as the lane's showing goes.</summary>
    internal bool BelongsTo(CardQueue q, IReadOnlyCollection<string> boards)
    {
        if (q.Cards.Count == 0) return true;
        var homes = q.Cards.Select(id => Card(id)?.Board).ToList();
        return homes.Any(b => b is null) || homes.Any(b => boards.Contains(b!, StringComparer.OrdinalIgnoreCase));
    }

    /// <summary>The boards showing changed: each lane shows or hides.</summary>
    public void ShowingChanged()
    {
        foreach (var r in Queues) r.RefreshShown();
        OnPropertyChanged(nameof(ShowsStrip));
    }

    /// <summary>The + Queue form: a name, filled from <see cref="MakeFrom"/>'s open cards.</summary>
    [ObservableProperty] [NotifyPropertyChangedFor(nameof(ShowsStrip))] public partial bool IsMaking { get; set; }
    [ObservableProperty] public partial string NewName { get; set; } = "";
    [ObservableProperty] public partial string? MakeFrom { get; set; }
    [ObservableProperty] public partial string Error { get; set; } = "";
    /// <summary>What a queue can work its cards with (WOR-0246): the default agent, each model profile, each flow. Read again
    /// whenever the form opens or a lane's box is, since profiles.md and the flow files are edited outside.</summary>
    public ObservableCollection<string> WithChoices { get; } = [QueueWith.Default];
    /// <summary>The form's pick. A blank one is a box that lost its selection as its choices were read again, not a pick
    /// (WOR-0253): it is ignored, as the lane's <see cref="QueueViewModel.With"/> ignores one.</summary>
    public string NewWith
    {
        get => _newWith;
        set
        {
            if (string.IsNullOrWhiteSpace(value)) { Dispatcher.UIThread.Post(() => OnPropertyChanged(nameof(NewWith))); return; }
            SetProperty(ref _newWith, value);
        }
    }
    string _newWith = QueueWith.Default;
    public IReadOnlyList<string> ProfileNames() => ModelProfiles.Load(_agents.Services.InstanceFolder).Profiles.Select(p => p.Name).ToList();
    public IReadOnlyList<string> FlowNames() { _agents.ReloadFlows(); return _agents.Flows.Select(f => f.Name).ToList(); } // the files are edited outside
    public void RefreshChoices() => SyncChoices(QueueWith.Choices(ProfileNames(), FlowNames()));

    /// <summary>Put the choices in the boxes, each queue's own among them: a queue naming something that has gone still
    /// shows it, so its box isn't blank. A choice already listed keeps its string (WOR-0253): <see cref="ListSync"/> goes by
    /// reference, so a fresh "Flow Full sweep" took the listed one out from under every box showing it, each box's
    /// selection went blank, and the blank was saved as Default agent, so making a second queue reset the first.</summary>
    void SyncChoices(List<string> now)
    {
        foreach (var q in _queues) if (QueueWith.Label(q) is var l && !now.Contains(l, StringComparer.OrdinalIgnoreCase)) now.Add(l);
        for (var i = 0; i < now.Count; i++) if (WithChoices.FirstOrDefault(c => c == now[i]) is { } listed) now[i] = listed;
        ListSync.Sync(WithChoices, now);
    }
    public string MakeHint => MakeFrom is null ? "An empty queue: add cards from their menus." : $"Filled with {MakeFrom}'s open cards, each after what it waits on.";
    partial void OnMakeFromChanged(string? value) => OnPropertyChanged(nameof(MakeHint));

    /// <param name="opening">Darg is opening (not a project made again while it runs): the first look holds every queue that
    /// was running when it closed, for the person to Resume (WOR-0284, <see cref="QueueRun.Reopened"/>).</param>
    public QueuesViewModel(ProjectConfig config, AgentsViewModel agents, IFileStore fileStore, string? file = null, bool opening = false)
    {
        _opening = opening;
        _fileStore = fileStore;
        _config = config;
        _agents = agents;
        _file = file ?? QueueStore.PathFor(config.Id, agents.Services.InstanceFolder);
        _queues = QueueStore.Load(_fileStore, _file);
        SyncChoices([QueueWith.Default]); // each queue's own, so its box shows it before the files are read (as a box opens)
        _timer = new DispatcherTimer(TimeSpan.FromSeconds(3), DispatcherPriority.Background, (_, _) => Look());
        Show();
        Look();
    }

    bool _closed, _opening;

    /// <summary>The project is closing: no more steps, so a running queue starts nothing on a closed project, and the
    /// timer (held by the dispatcher) lets go of this and the project (WOR-0226).</summary>
    public void Close()
    {
        _closed = true;
        _timer.Stop();
    }

    public IReadOnlyList<CardQueue> All => _queues;
    /// <summary>Whether any queue holds the card: then it shows in that queue's lane, not in its board's list.</summary>
    public bool Has(string id) => _queues.Any(q => q.Has(id));
    public CardQueue? Find(string name) => _queues.FirstOrDefault(q => q.Name.Equals(name.Trim(), StringComparison.OrdinalIgnoreCase));

    /// <summary>+ Queue: open the form, named for and filled from the board showing.</summary>
    public void BeginNew(string? board)
    {
        MakeFrom = board;
        NewName = QueueStore.NameFor(board, _queues);
        Error = "";
        RefreshChoices();
        NewWith = QueueWith.Label(null, DefaultFlow());
        IsMaking = true;
    }

    /// <summary>What a new queue works its cards with unless told otherwise (WOR-0253, Philip's pick 2026-11-30): the Full
    /// sweep flow, which takes each card to done (work, agent QA, rework until it passes) rather than the plain card
    /// agent that parks it in QA; null (the default agent) when there is no flow of that name.</summary>
    public string? DefaultFlow() => FlowNames().FirstOrDefault(f => f.Equals(FlowStore.FullSweepName, StringComparison.OrdinalIgnoreCase));

    [RelayCommand] void CancelNew() { IsMaking = false; Error = ""; }

    [RelayCommand]
    void MakeNew()
    {
        try
        {
            var with = QueueWith.Parse(NewWith) ?? (null, null);
            Make(NewName, MakeFrom, null, with.Profile, with.Flow, plain: with is (null, null));
            IsMaking = false; Error = "";
        }
        catch (InvalidOperationException e) { Error = e.Message; }
    }

    /// <summary>Make a queue: named (unique), filled from a board's open cards in dependency order, or from the cards given
    /// (each with its open blockers ahead of it). It waits for Run. Says what it made. Naming neither a profile nor a flow,
    /// it runs <see cref="DefaultFlow"/> on its cards, unless <paramref name="plain"/> asks for the default agent.</summary>
    public CardQueue Make(string? name, string? board, IReadOnlyList<string>? cards, string? profile = null, string? flow = null, bool plain = false)
    {
        if (!plain && string.IsNullOrWhiteSpace(profile) && string.IsNullOrWhiteSpace(flow)) flow = DefaultFlow();
        if (QueueWith.Resolve(profile, flow, ProfileNames(), FlowNames(), out var useProfile, out var useFlow) is { } bad) throw new InvalidOperationException(bad);
        var all = CardIndex.Read(_fileStore, _config.Boards);
        var index = Blockers.Index(all);
        var q = new CardQueue { Name = QueueStore.NameFor(name, _queues), Profile = useProfile, Flow = useFlow, Batch = CardQueue.DefaultBatch };
        if (cards is { Count: > 0 }) QueueOrder.Add(q, cards, index);
        else if (board is not null)
        {
            if (_config.Boards is null || !BoardStore.List(_fileStore, _config.Boards).Contains(board, StringComparer.OrdinalIgnoreCase))
                throw new InvalidOperationException($"No board {board} in {_config.Name}.");
            q.Cards.AddRange(QueueOrder.ForBoard(board, all));
        }
        _queues.Add(q);
        _index = index;
        Saved();
        RefreshChoices();
        return q;
    }

    /// <summary>Set what a queue works its cards with (WOR-0246): a profile or a flow by name, neither for the default agent.
    /// Applies to cards it starts from now on; one already at work carries on as it was. Null when set, else why not.</summary>
    public string? SetWith(CardQueue q, string? profile, string? flow)
    {
        if (QueueWith.Resolve(profile, flow, ProfileNames(), FlowNames(), out var useProfile, out var useFlow) is { } bad) return bad;
        if (q.Profile == useProfile && q.Flow == useFlow) return null;
        q.Profile = useProfile;
        q.Flow = useFlow;
        Saved();
        return null;
    }

    /// <summary>Add cards to a queue, each with its open blockers ahead of it. Says which went in.</summary>
    public IReadOnlyList<string> Add(CardQueue q, IReadOnlyList<string> ids)
    {
        _index = Blockers.Index(CardIndex.Read(_fileStore, _config.Boards));
        var added = QueueOrder.Add(q, ids, _index);
        Saved();
        return added;
    }

    public bool Remove(CardQueue q, string id)
    {
        var gone = QueueOrder.Remove(q, id);
        if (gone) Saved();
        return gone;
    }

    public void Shift(CardQueue q, string id, int by) { if (QueueOrder.Shift(q, id, by)) Saved(); }

    /// <summary>Delete a queue (WOR-0220). With <paramref name="cards"/>, its unfinished cards go too, each to its board's
    /// .deleted folder as a card's own Delete does (so they can come back); done ones stay as the record. Agents at work
    /// on them carry on. Says which cards were deleted, and any that couldn't be.</summary>
    public (IReadOnlyList<string> Deleted, IReadOnlyList<string> Failed) Delete(CardQueue q, bool cards = false)
    {
        var deleted = new List<string>();
        var failed = new List<string>();
        if (cards && _config.Boards is { } boards)
        {
            var all = CardIndex.Read(_fileStore, boards);
            foreach (var id in q.Cards)
            {
                if (all.FirstOrDefault(c => c.Card.Id.Equals(id, StringComparison.OrdinalIgnoreCase)) is not { Done: false } c) continue;
                try { BoardStore.Delete(_fileStore, Path.Combine(boards, c.Board), c.Card.Id); deleted.Add(c.Card.Id); }
                catch (Exception e) when (e is IOException or UnauthorizedAccessException or ArgumentException or System.Text.Json.JsonException) { failed.Add(c.Card.Id); }
            }
        }
        _queues.Remove(q);
        Saved();
        return (deleted, failed);
    }

    /// <summary>Rename a queue: null when renamed, else why not (blank, or another queue's name).</summary>
    public string? Rename(CardQueue q, string? name)
    {
        if (QueueStore.Rename(q, name, _queues) is { } why) return why;
        Saved();
        return null;
    }

    /// <summary>Move a queue to another place among the lanes (dragged by its grip, or the API's queue-move).</summary>
    public void Move(int from, int to) { if (QueueStore.Move(_queues, from, to)) Saved(); }

    /// <summary>The board has built its tiles again: each lane takes the new ones.</summary>
    public void TilesChanged() { foreach (var row in Queues) row.Refresh(); OnPropertyChanged(nameof(ShowsStrip)); }

    /// <summary>Run, Resume or Pause.</summary>
    public void Toggle(CardQueue q)
    {
        // Resume starts again the cards whose work was cut short (Darg closing, a usage limit), WOR-0284
        if (q.Paused) QueueRun.Resume(q, AgentOf); else QueueRun.Pause(q, "Paused by you.");
        Saved();
    }

    /// <summary>Set how many cards a queue keeps at work at once (1 to <see cref="CardQueue.MaxBatch"/>).</summary>
    public int SetBatch(CardQueue q, int batch)
    {
        q.Batch = Math.Clamp(batch, 1, CardQueue.MaxBatch);
        Saved();
        return q.Batch;
    }

    /// <summary>A change to a queue: kept on disk, shown, and looked at again at once.</summary>
    void Saved()
    {
        try { QueueStore.Save(_fileStore, _file, _queues); } catch (Exception e) when (e is IOException or UnauthorizedAccessException) { Error = "Couldn't save the queues: " + e.Message; }
        Show();
        Changed?.Invoke();
        Look();
    }

    /// <summary>A queued card's agent changed (started, asked, stopped, was forgotten, WOR-0253): its lane shows it now
    /// rather than at the next read of the boards, and a running queue looks again. The look waits until what the change
    /// set off has run (a flow handing on to its next stage, or moving its card to done as it ends), so it reads the
    /// boards as they are after it.</summary>
    public void AgentChanged(string? cardId)
    {
        if (_closed || cardId is null || !Has(cardId)) return;
        _changed[cardId] = DateTime.UtcNow;
        foreach (var r in Queues) if (r.Queue.Has(cardId)) r.Refresh();
        // one look for a burst of changes (WOR-0322), not one posted per change
        if (_lookPosted || !_queues.Any(q => !q.Paused)) return;
        _lookPosted = true;
        Dispatcher.UIThread.Post(() => { _lookPosted = false; Look(); }, DispatcherPriority.Background);
    }
    bool _lookPosted;

    /// <summary>When each queued card's agent last changed, so a pause isn't taken from boards read before that change
    /// (a flow ending moves its card to done just as its agent stops).</summary>
    readonly Dictionary<string, DateTime> _changed = new(StringComparer.OrdinalIgnoreCase);
    DateTime _readFrom;

    /// <summary>Look at the queues again: read the boards in the background, then take each running queue's next step.</summary>
    public void Look()
    {
        if (_closed || _queues.Count == 0) { _timer.Stop(); return; }
        if (_reading) { _again = true; return; }
        _reading = true;
        var boards = _config.Boards;
        var from = DateTime.UtcNow;
        Task.Run(() => { try { return CardIndex.Read(_fileStore, boards); } catch (Exception) { return []; } })
            .ContinueWith(t => Dispatcher.UIThread.Post(() =>
            {
                _reading = false;
                if (_closed) return;
                _readFrom = from;
                Step(t.Result);
                if (_again) { _again = false; Look(); }
            }), TaskScheduler.Default);
    }

    /// <summary>Puts a card waiting on the default board onto the board of its story before the queue starts it (WOR-0477, as
    /// Work on does, WOR-0460): null when there is nothing to do (checked at once), else the placing, after which the queues
    /// are looked at again and start it. Once a card: one that stays on the default board starts there the next look.</summary>
    public Func<string, Task?>? Categorise { get; set; }
    readonly HashSet<string> _placed = new(StringComparer.OrdinalIgnoreCase);

    bool Placing(string id)
    {
        // marked only once there is something to place, so a card seen elsewhere is still offered later
        if (Categorise is null || _placed.Contains(id) || Categorise(id) is not { } placing) return false;
        _placed.Add(id);
        _ = Relook(placing);
        return true;
    }

    /// <summary>Looks at the queues again once a card is placed (called on the UI thread, so the await returns to it).</summary>
    async Task Relook(Task placing)
    {
        try { await placing; } catch (Exception swallowed) { System.Diagnostics.Trace.WriteLine($"QueuesViewModel: {swallowed.Message}"); } // a failed placing leaves the card where it is
        if (!_closed) Look();
    }

    /// <summary>Start a card for the queue, with its profile or flow: null when started, else why not.</summary>
    string? Begin(CardQueue q, string id) =>
        q.Profile is not null || q.Flow is not null ? (StartWith ?? ((c, _, _) => Start?.Invoke(c))).Invoke(id, q.Profile, q.Flow) : Start?.Invoke(id);

    /// <summary>Each running queue's next step, from the boards as read.</summary>
    void Step(List<BoardCard> cards)
    {
        _index = Blockers.Index(cards);
        var dirty = false;
        // Darg has just opened (WOR-0284): a queue that was running when it closed waits for the person, saying what was
        // left, rather than starting anything by itself
        if (_opening)
        {
            _opening = false;
            foreach (var q in _queues)
                if (QueueRun.Reopened(q, Card, AgentOf, _index, Detail)) { dirty = true; Row(q)?.Said(new QueueStep.Held(QueueRun.HeldText(q))); }
        }
        foreach (var q in _queues.ToList())
        {
            var before = (q.Started.Count, q.Released.Count, q.Paused);
            var step = QueueRun.Next(q, Card, AgentOf, _index, Detail);
            var began = new List<string>();
            // a batch queue fills up in one look: go on while each start works, at most a batch's worth, each with the
            // queue's profile or flow (WOR-0253: a batch started them all as the default agent)
            while (step is QueueStep.Start first && q.Batch > 1 && began.Count < q.Batch)
            {
                if (Placing(first.Id)) { step = new QueueStep.Wait($"Putting {first.Id} on its story board before starting it."); break; }
                if (Begin(q, first.Id) is { } failed) { QueueRun.Pause(q, $"Couldn't start {first.Id}: {failed}.", first.Id); step = new QueueStep.Pause(first.Id, q.Why!); break; }
                QueueRun.Started(q, first.Id);
                began.Add(first.Id);
                step = QueueRun.Next(q, Card, AgentOf, _index, Detail);
            }
            // a card whose agent changed after these boards were read: what it left may not be in them yet (a flow
            // moving its card to done as it ends), so look again rather than pause on it
            var staleId = step switch { QueueStep.Pause p => p.Id, QueueStep.Hold { Ids.Count: 1 } h => h.Ids[0], _ => null };
            if (staleId is not null && began.Count == 0 && _changed.TryGetValue(staleId, out var at) && at >= _readFrom)
            {
                _again = true;
                step = new QueueStep.Wait($"{staleId}'s agent has just stopped: looking at its card again.");
            }
            switch (step)
            {
                case QueueStep.Start s when Placing(s.Id):
                    step = new QueueStep.Wait($"Putting {s.Id} on its story board before starting it.");
                    break;
                case QueueStep.Start s:
                    var why = Begin(q, s.Id);
                    if (why is not null) QueueRun.Pause(q, $"Couldn't start {s.Id}: {why}.", s.Id);
                    else QueueRun.Started(q, s.Id);
                    break;
                case QueueStep.CheckQa c:
                    Check(q, c.Id, c.Next);
                    break;
                case QueueStep.Pause p:
                    QueueRun.Pause(q, p.Why, p.Id);
                    break;
                case QueueStep.Hold h:
                    QueueRun.Hold(q, h.Why);
                    break;
            }
            Row(q)?.Said(step);
            if (began.Count > 0 && Row(q) is { } started) started.Doing = $"Started {string.Join(", ", began)}. " + started.Doing;
            dirty |= began.Count > 0 || before != (q.Started.Count, q.Released.Count, q.Paused);
        }
        if (dirty)
        {
            try { QueueStore.Save(_fileStore, _file, _queues); } catch (Exception e) when (e is IOException or UnauthorizedAccessException) { }
            Changed?.Invoke();
        }
        foreach (var row in Queues) row.Refresh();
        OnPropertyChanged(nameof(ShowsStrip));
        // a running queue is looked at every few seconds as well (a card can move on a board that isn't showing)
        if (_queues.Any(q => !q.Paused)) { if (!_timer.IsEnabled) _timer.Start(); }
        else _timer.Stop();
    }

    public BoardCard? Card(string id) => _index.GetValueOrDefault(id);

    /// <summary>The agents on a card that do its work: an improve agent doesn't count, it fills the card out.</summary>
    List<AgentViewModel> OnCard(string id) =>
        _agents.Agents.Where(a => a.CardId is { } c && c.Equals(id, StringComparison.OrdinalIgnoreCase) && a.Purpose != AgentPurposes.Improve).ToList();

    /// <summary>The card's live agent, as its tile shows it (a plain lane tile draws its line too).</summary>
    public AgentViewModel? LiveAgent(string id) => _agents.ForCard(id);

    /// <summary>How the card's agents stand (<see cref="QueueAgents.Of"/>). Carrying on though not live (WOR-0253): a flow
    /// on the card that hasn't ended (between stages, waiting out a usage limit, or holding for a stage's background task)
    /// or is still moving its card to done, and an agent cut off by a restart or an update, which Darg resumes once the
    /// boards are read (WOR-0221). Waiting out a usage limit is <see cref="QueueAgent.OutOfUsage"/>, and work cut short by Darg closing or a limit with
    /// nothing to carry it on is <see cref="QueueAgent.CutShort"/> (WOR-0284), so neither pauses the queue as a failure.</summary>
    public QueueAgent AgentOf(string id) =>
        QueueAgents.Of(OnCard(id).Select(a => new QueueAgentFacts(a.IsLiveOnCard, a.State == AgentState.NeedsYou,
            a.Flow is { Running: true } or { Finishing: true } || a.CutOff, a.Created, a.EndedInError,
            Limited: a.IsLiveOnCard && (a.LimitHit || a.ContinueAt is not null) && a.State is AgentState.Idle or AgentState.Saved,
            CutShort: a.CutShort)).ToList());

    /// <summary>What the card's agent is at, or how it ended, in a few words for the lane's line (WOR-0253): a flow's own
    /// line ("Full sweep: QA · stage 2 of 2"; "Full sweep: QA still says FAIL after 3 round(s) of fixes"), else the agent's
    /// state; null when there is nothing to say.</summary>
    public string? Detail(string id)
    {
        var on = OnCard(id);
        var live = on.Where(a => a.IsLiveOnCard).MaxBy(a => a.Created);
        var newest = on.MaxBy(a => a.Created);
        if (newest?.Flow is { Finishing: true } finishing) return $"{finishing.Status}, moving the card to done";
        if (newest?.Flow is { Status.Length: > 0 } run) return live is null || run.Ended ? run.Status : $"{run.Status}, agent {live.StateText}";
        if (live is not null) return $"agent {live.StateText}";
        if (newest is null) return null;
        if (newest.CutOff) return "its agent was cut off when Darg closed and carries on once the boards are read";
        if (newest.StoppedOnLimit) return newest.LimitLine;
        if (newest.Purpose == AgentPurposes.Flow) return "its flow stopped when Darg closed";
        if (newest.CutMidTurn || newest.LeftCutOff) return "its agent was cut off when Darg closed";
        return newest.EndedInError && newest.Activity is { Length: > 0 } said ? said : null;
    }

    /// <summary>The quick check on a card that reached QA: does the next card need that QA passed first? Asked once at a
    /// time per card; no clear answer counts as blocking, so the queue waits for done.</summary>
    void Check(CardQueue q, string id, string next)
    {
        if (Card(id) is not { } card || Card(next) is not { } nextCard || !_checking.Add(id)) return;
        string Text(BoardCard c) { try { return File.ReadAllText(c.File); } catch (Exception) { return c.Card.Title + "\n\n" + c.Card.Description; } }
        var prompt = QueueCheck.Prompt(card.Card, Text(card), nextCard.Card, Text(nextCard));
        Ask(prompt).ContinueWith(t => Dispatcher.UIThread.Post(() =>
        {
            _checking.Remove(id);
            var answer = QueueCheck.Parse(t.IsCompletedSuccessfully ? t.Result : null);
            q.Gates[id] = answer is { } a ? new QaGate(a.Blocking, next, a.Why)
                : new QaGate(true, next, "the check gave no clear answer, so it waits for done");
            Saved();
        }), TaskScheduler.Default);
    }

    /// <summary>The tile's chips for a card: "⏵ Travel 3" per queue it's in, with its place.</summary>
    public IReadOnlyList<string> ChipsFor(string id) =>
        _queues.Where(q => q.Has(id)).Select(q => $"⏵ {q.Name} {q.Cards.FindIndex(c => c.Equals(id, StringComparison.OrdinalIgnoreCase)) + 1}").ToList();

    /// <summary>A card's menu entries: take the cards out of each queue one of them is in, add them to each queue of
    /// <paramref name="boards"/> (<see cref="BelongsTo"/>, MER-0010) one of them isn't in, or a new queue from them.</summary>
    /// <param name="ids">The cards the menu acts on: the card, or every picked card when it is one of them (WOR-0241).</param>
    /// <param name="boards">The boards those cards are on: a queue of another board isn't offered to add to.</param>
    public IEnumerable<MoveTarget> TargetsFor(IReadOnlyList<string> ids, IReadOnlyCollection<string> boards, bool takeOutOnly = false)
    {
        foreach (var q in _queues)
        {
            if (ids.Any(q.Has)) yield return new MoveTarget($"⏵ Take out of queue {q.Name}", new RelayCommand(() => { foreach (var x in ids) Remove(q, x); }));
            if (!takeOutOnly && !ids.All(q.Has) && BelongsTo(q, boards))
                yield return new MoveTarget($"⏵ Add to queue {q.Name}", new RelayCommand(() => DropOn(q, ids)));
        }
        if (takeOutOnly) yield break;
        yield return new MoveTarget(ids.Count > 1 ? $"⏵ New queue from these {ids.Count} cards" : "⏵ New queue from this card", new RelayCommand(() => Make(null, null, ids)));
    }

    /// <summary>Cards dropped on a queue's lane (or added from a menu): added in order, each with its open blockers, and the lane says what went in.</summary>
    public void DropOn(CardQueue q, IReadOnlyList<string> ids)
    {
        var added = Add(q, ids);
        if (Row(q) is { } row)
            row.Doing = added.Count == 0 ? "Added nothing: those are in the queue already, or no board has them." : $"Added {string.Join(", ", added)}.";
    }

    /// <summary>Cards dragged out of a lane onto a board's list leave every queue they are in (WOR-0241), as ✕ and the menu's Take out do.</summary>
    public void TakeOut(IReadOnlyList<string> ids)
    {
        var gone = new List<string>();
        foreach (var q in _queues.ToList())
            foreach (var id in ids)
                if (Remove(q, id) && !gone.Contains(id)) gone.Add(id);
    }

    /// <summary>A lane's drop target key to its queue.</summary>
    public void DropOnKey(string key, IReadOnlyList<string> ids, string? before = null)
    {
        if (Queues.FirstOrDefault(r => r.Key == key) is not { } row) return;
        // cards already in the queue move to where they were dropped (WOR-0237); new ones are added, then placed too
        var added = ids.Where(i => !row.Queue.Has(i)).ToList();
        var moved = QueueOrder.MoveBefore(row.Queue, ids, before);
        if (added.Count > 0) { DropOn(row.Queue, added); if (QueueOrder.MoveBefore(row.Queue, ids, before)) Saved(); }
        else if (moved) { Saved(); row.Doing = "Moved."; }
        else row.Doing = "Added nothing: those are in the queue already, or no board has them.";
    }

    QueueViewModel? Row(CardQueue q) => Queues.FirstOrDefault(r => r.Queue == q);

    /// <summary>The lanes, one per queue in the queues' order, each kept while its queue is.</summary>
    void Show()
    {
        ListSync.Sync(Queues, _queues.Select(q => Row(q) ?? new QueueViewModel(this, q)).ToList());
        foreach (var r in Queues) r.Refresh();
        OnPropertyChanged(nameof(HasQueues));
        OnPropertyChanged(nameof(ShowsStrip));
    }
}

/// <summary>One queue's lane on the board (WOR-0220): a box holding its cards' tiles in the queue's order (they leave their
/// lists while queued), headed by its name, how far it has got, what it's doing and Run / Pause, with a grip to drag it
/// among the queues and a menu to rename or delete it, keeping its cards or deleting the unfinished ones with it. Folded,
/// it shows the cards' ids in order on one line.</summary>
public partial class QueueViewModel(QueuesViewModel owner, CardQueue queue) : ObservableObject
{
    public CardQueue Queue { get; } = queue;
    public string Name => Queue.Name;
    [ObservableProperty] public partial string Summary { get; set; } = "";
    [ObservableProperty] public partial string Doing { get; set; } = "";
    /// <summary>Open by default: the lane is where its cards are.</summary>
    [ObservableProperty] [NotifyPropertyChangedFor(nameof(Arrow), nameof(IsFolded))] public partial bool IsOpen { get; set; } = true;
    public bool IsFolded => !IsOpen;
    public string Arrow => IsOpen ? "▾" : "▸";
    /// <summary>The lane's drop-target key (DragLift lists are tagged by a string): cards dropped on it join the queue.</summary>
    public string Key => "queue:" + Name;
    /// <summary>The cards' ids in order, for the folded lane: "1 T-0002 → 2 T-0001".</summary>
    [ObservableProperty] public partial string Line { get; set; } = "";
    public ObservableCollection<QueueCardViewModel> Cards { get; } = [];
    public bool IsEmpty => Cards.Count == 0;
    public string RunText => !Queue.Paused ? "⏸ Pause" : Queue.HasRun ? "▶ Resume" : "▶ Run";
    public string RunTip => !Queue.Paused ? "Start nothing new; what's at work carries on"
        : Queue.PausedOn is { } on ? $"Carry on: move on past {on} (it stays on its board for you) and start the next card"
        : Queue.CutShort ? "Carry on: start again the cards whose work was cut short, then go on through the rest"
        : Queue.Flow is { } f ? $"Start the first card: the flow {f} works each card, and the next starts once the one before is done"
        : "Start the first card; each next one starts once the one before is done, or in QA with nothing waiting on that QA";
    public bool IsPaused => Queue.Paused;
    public bool Failed => Queue.PausedOn is not null;

    // renaming, in place of the name
    [ObservableProperty] [NotifyPropertyChangedFor(nameof(ShowsName))] public partial bool IsRenaming { get; set; }
    public bool ShowsName => !IsRenaming;
    [ObservableProperty] public partial string RenameText { get; set; } = "";
    [ObservableProperty] public partial string RenameError { get; set; } = "";

    // deleting asks first, saying what goes: the queue alone, or its unfinished cards too
    public enum Deleting { No, Queue, WithCards }
    [ObservableProperty] [NotifyPropertyChangedFor(nameof(ConfirmingDelete), nameof(DeleteQuestion), nameof(DeleteText))]
    public partial Deleting AskingDelete { get; set; }
    public bool ConfirmingDelete => AskingDelete != Deleting.No;
    /// <summary>The cards Delete with its cards would delete: those not done.</summary>
    List<string> Unfinished => Queue.Cards.Where(id => owner.Card(id) is { Done: false }).ToList();
    public string DeleteQuestion => AskingDelete == Deleting.WithCards
        ? Unfinished is { Count: > 0 } u
            ? $"Delete {Name} and its {Plural(u.Count, "unfinished card")} ({string.Join(", ", u)})? They go to their boards' .deleted folders; done cards stay."
            : $"Delete {Name}? It has no unfinished cards, so no card is deleted."
        : $"Delete {Name}? Its cards stay on their boards.";
    public string DeleteText => AskingDelete == Deleting.WithCards ? "Delete queue and cards" : "Delete queue";
    static string Plural(int n, string what) => n == 1 ? $"1 {what}" : $"{n} {what}s";

    /// <summary>What the queue works its cards with (WOR-0246), as the lane's box shows and sets it: "Default agent",
    /// "Profile Quick" or "Flow designer-engineer-qa".</summary>
    public string With
    {
        get => QueueWith.Label(Queue);
        set
        {
            // blank: the box lost its selection (its choice left the list as the choices were read again), which is no
            // pick; put the queue's own back in the box rather than saving it as Default agent (WOR-0253)
            if (string.IsNullOrWhiteSpace(value)) { Dispatcher.UIThread.Post(() => OnPropertyChanged(nameof(With))); return; }
            if (QueueWith.Parse(value) is not { } w || value == With) return;
            WithError = owner.SetWith(Queue, w.Profile, w.Flow) ?? "";
            OnPropertyChanged();
            OnPropertyChanged(nameof(WithTip));
        }
    }
    [ObservableProperty] public partial string WithError { get; set; } = "";
    public string WithTip => Queue.Flow is { } f ? $"Every card this queue starts runs the flow {f}" + (f.Equals(FlowStore.FullSweepName, StringComparison.OrdinalIgnoreCase) ? ", which takes it to done: work, agent QA, rework until QA passes" : "")
        : Queue.Profile is { } p ? $"Every card this queue starts is worked on the model profile {p}"
        : "Cards are worked by the usual agent, its profile picked by the rules; each stops in QA for you to check";
    public IEnumerable<string> WithChoices => owner.WithChoices;
    /// <summary>The box opened: read the profiles and flows again.</summary>
    public void RefreshWith() => owner.RefreshChoices();

    /// <summary>What the queue's last step said, in words.</summary>
    public void Said(QueueStep step) => Doing = step switch
    {
        QueueStep.Start s => $"Started {s.Id}.",
        QueueStep.CheckQa c => $"{c.Id} is in QA: checking whether {c.Next} needs that QA passed first…",
        QueueStep.Pause => QueueRun.HeldText(Queue),
        QueueStep.Wait w => w.Why,
        QueueStep.Held h => h.Why,
        QueueStep.Hold h => h.Why,
        QueueStep.Finished => "Finished: every card is done or moved on from.",
        _ => "",
    };

    /// <summary>Whether this lane shows: its queue has a card on a board that is showing, or the All board does (WOR-0239).</summary>
    [ObservableProperty] public partial bool IsShown { get; set; } = true;
    public void RefreshShown() => IsShown = owner.ShowsQueue(Queue);

    public void Refresh()
    {
        RefreshShown();
        var states = Queue.Cards.Select(id => (Id: id, Card: owner.Card(id), State: QueueRun.StateOf(Queue, id, owner.Card(id), owner.AgentOf(id)))).ToList();
        var done = states.Count(s => s.State == "done");
        Summary = $"{done} of {Queue.Cards.Count} done" + (Queue.Batch > 1 ? $" · {Queue.Batch} at once" : "");
        if (BatchText != Queue.Batch.ToString(CultureInfo.InvariantCulture)) BatchText = Queue.Batch.ToString(CultureInfo.InvariantCulture);
        if (Queue.Paused && Doing.Length == 0) Doing = QueueRun.HeldText(Queue);
        ListSync.Sync(Cards, states.Select((s, i) =>
        {
            var tile = owner.TileFor?.Invoke(s.Id);
            var agent = owner.LiveAgent(s.Id);
            return Cards.FirstOrDefault(c => c.Id == s.Id && c.Matches(i + 1, s.Card, s.State, tile, states.Count, agent))
                ?? new QueueCardViewModel(this, i + 1, s.Id, s.Card, s.State, tile, states.Count, agent);
        }).ToList());
        Line = string.Join("  →  ", Cards.Select(c => $"{c.Place} {c.Id}"));
        foreach (var n in new[] { nameof(Name), nameof(With), nameof(WithTip), nameof(RunText), nameof(RunTip), nameof(IsPaused), nameof(Failed), nameof(IsEmpty), nameof(DeleteQuestion) })
            OnPropertyChanged(n);
    }

    /// <summary>The batch box: how many cards at work at once; a number out of range is taken to the nearest, anything else put back.</summary>
    [ObservableProperty] public partial string BatchText { get; set; } = "1";
    partial void OnBatchTextChanged(string value)
    {
        if (int.TryParse(value, out var n) && n >= 1 && n != Queue.Batch) owner.SetBatch(Queue, n);
    }

    [RelayCommand] void Toggle() { Doing = ""; owner.Toggle(Queue); }
    [RelayCommand] void Open() => IsOpen = !IsOpen;
    [RelayCommand] void AskDelete() => AskingDelete = Deleting.Queue;
    [RelayCommand] void AskDeleteCards() => AskingDelete = Deleting.WithCards;
    [RelayCommand] void CancelDelete() => AskingDelete = Deleting.No;
    [RelayCommand]
    void Delete()
    {
        var (deleted, failed) = owner.Delete(Queue, AskingDelete == Deleting.WithCards);
        AskingDelete = Deleting.No;
        if (failed.Count > 0) owner.Error = $"Deleted {Name}, but couldn't delete {string.Join(", ", failed)}.";
        else if (deleted.Count > 0) owner.Error = "";
    }

    [RelayCommand] void StartRename() { RenameText = Name; RenameError = ""; IsRenaming = true; }
    [RelayCommand] void CancelRename() { IsRenaming = false; RenameError = ""; }
    [RelayCommand]
    void CommitRename()
    {
        if (RenameText.Trim() == Name) { CancelRename(); return; }
        if (owner.Rename(Queue, RenameText) is { } why) { RenameError = why; return; }
        IsRenaming = false;
        RenameError = "";
        OnPropertyChanged(nameof(Name));
        OnPropertyChanged(nameof(Key));
    }

    internal void Up(string id) => owner.Shift(Queue, id, -1);
    internal void Down(string id) => owner.Shift(Queue, id, +1);
    internal void Remove(string id) => owner.Remove(Queue, id);
    internal void OpenCard(string id) => owner.OpenCard?.Invoke(id);
}

/// <summary>A card in a queue's lane (WOR-0220): its place and where it is, above its tile: the board's own tile (Work on,
/// its menu, a click opens it) when its board is on screen, else a plain one that opens it. ← → move it in the queue, ✕
/// takes it out (it goes back to its list).</summary>
public partial class QueueCardViewModel(QueueViewModel queue, int place, string id, BoardCard? card, string state, CardViewModel? tile = null, int count = 0,
    AgentViewModel? agent = null)
{
    public int Place { get; } = place;
    public string Id { get; } = id;
    public string Title => card?.Card.Title ?? "";
    public string State { get; } = state;
    /// <summary>Its board and column, "Main · QA Ready"; or that no board has it.</summary>
    public string Where => card is null ? "not on a board" : $"{card.Board} · {card.Column}";
    /// <summary>WOR-0282: its column, drawn large on the lane tile ("not on a board" when none has it), and its board beside it.</summary>
    public string Column => card?.Column ?? "not on a board";
    public string BoardName => card?.Board ?? "";
    /// <summary>WOR-0282: finished (done or Completed: a tick) or needing more work (needs-more-work column, or sent back from
    /// QA: an amber ↩), told apart by colour and mark before any words are read.</summary>
    public LaneMark Mark { get; } = LaneMarks.Of(card);
    public bool IsFinished => Mark == LaneMark.Finished;
    public bool NeedsWork => Mark == LaneMark.NeedsWork;
    public bool HasMark => Mark != LaneMark.None;
    public string MarkText => Mark switch { LaneMark.Finished => "✓ done", LaneMark.NeedsWork => "↩ needs work", _ => "" };
    public string MarkTip => Mark switch
    {
        LaneMark.Finished => "Finished: in its board's done column or Completed",
        LaneMark.NeedsWork => "Needs more work: in a needs-more-work column, or sent back from QA",
        _ => "",
    };
    public string Line => $"{Place}. {Id}  {Title}";
    public CardViewModel? Tile { get; } = tile;
    public bool HasTile => Tile is not null;
    public bool NoTile => Tile is null;
    /// <summary>The card's live agent (WOR-0253): the plain tile, for a card whose board isn't showing, draws its line as
    /// the board's tile does.</summary>
    public AgentViewModel? Agent { get; } = agent;
    public bool HasAgent => Agent is not null;
    public bool IsFirst => Place == 1;
    public bool IsLast => Place >= count;
    public bool IsDone => State == "done";
    public bool IsWorking => State == "working";
    /// <summary>Failed, or the card the queue paused on: shown red.</summary>
    public bool IsFailed => State is "failed" or QueueRun.StoppedHere;
    /// <summary>Finished with (done, moved on): faded, so what's still to come stands out; a done one less, so its tick
    /// still reads (WOR-0282).</summary>
    public double Fade => State == "done" ? 0.8 : State == "moved on" ? 0.55 : 1;
    public bool Matches(int place, BoardCard? c, string state, CardViewModel? tile, int count, AgentViewModel? agent = null) =>
        ReferenceEquals(Agent, agent) && Place == place && State == state && Title == (c?.Card.Title ?? "") && Where == (c is null ? "not on a board" : $"{c.Board} · {c.Column}")
        && Mark == LaneMarks.Of(c)
        && ReferenceEquals(Tile, tile) && IsLast == (place >= count);
    [RelayCommand] void Up() => queue.Up(Id);
    [RelayCommand] void Down() => queue.Down(Id);
    [RelayCommand] void Remove() => queue.Remove(Id);
    [RelayCommand] void Open() => queue.OpenCard(Id);
}
