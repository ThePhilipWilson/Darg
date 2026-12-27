using System.Globalization;
using System.Collections.ObjectModel;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using Darg.Core;

namespace Darg.Desktop.ViewModels;

public partial class QueuesViewModel : ObservableObject
{
    public IAgentLauncher? Launcher { get; set; }
    internal IUiThread Ui => _agents.Services.Ui;

    readonly ProjectConfig _config;
    readonly AgentsViewModel _agents;
    readonly IFileStore _fileStore;
    readonly string _file;
    readonly List<CardQueue> _queues;
    readonly IUiTimer _timer;
    readonly HashSet<string> _checking = new(StringComparer.OrdinalIgnoreCase);
    Dictionary<string, BoardCard> _index = new(StringComparer.OrdinalIgnoreCase);
    bool _reading, _again;

    public Func<string, string?>? Start { get; set; }
    public Func<string, string?, string?, string?>? StartWith { get; set; }
    public Action? Changed { get; set; }
    public Func<string, CardViewModel?>? TileFor { get; set; }
    public Action<string>? OpenCard { get; set; }
    Func<string, Task<string?>>? _ask;
    public Func<string, Task<string?>> Ask { get => _ask ?? (prompt => Haiku.Ask(prompt, QueueCheck.Timeout, Launcher)); set => _ask = value; }

    public ObservableCollection<QueueViewModel> Queues { get; } = [];

    public string? QueueOf(string cardId) => _queues.FirstOrDefault(q => q.IsStarted(cardId))?.Name;
    public bool HasQueues => Queues.Count > 0;
    public bool ShowsStrip => Queues.Any(q => q.IsShown) || IsMaking;

    public Func<IReadOnlyCollection<string>?>? Showing { get; set; }

    internal bool ShowsQueue(CardQueue q) => Showing?.Invoke() is not { } boards || BelongsTo(q, boards);

    internal bool BelongsTo(CardQueue q, IReadOnlyCollection<string> boards)
    {
        if (q.Cards.Count == 0) return true;
        var homes = q.Cards.Select(id => Card(id)?.Board).ToList();
        return homes.Any(b => b is null) || homes.Any(b => boards.Contains(b!, StringComparer.OrdinalIgnoreCase));
    }

    public void ShowingChanged()
    {
        foreach (var r in Queues) r.RefreshShown();
        OnPropertyChanged(nameof(ShowsStrip));
    }

    [ObservableProperty] [NotifyPropertyChangedFor(nameof(ShowsStrip))] public partial bool IsMaking { get; set; }
    [ObservableProperty] public partial string NewName { get; set; } = "";
    [ObservableProperty] public partial string? MakeFrom { get; set; }
    [ObservableProperty] public partial string Error { get; set; } = "";
    public ObservableCollection<string> WithChoices { get; } = [QueueWith.Default];
    public string NewWith
    {
        get => _newWith;
        set
        {
            if (string.IsNullOrWhiteSpace(value)) { _agents.Services.Ui.Post(() => OnPropertyChanged(nameof(NewWith))); return; }
            SetProperty(ref _newWith, value);
        }
    }
    string _newWith = QueueWith.Default;
    public IReadOnlyList<string> ProfileNames() => ModelProfiles.Load(_agents.Services.InstanceFolder, _agents.Services.Files).Profiles.Select(p => p.Name).ToList();
    public IReadOnlyList<string> FlowNames() { _agents.ReloadFlows(); return _agents.Flows.Select(f => f.Name).ToList(); }
    public void RefreshChoices() => SyncChoices(QueueWith.Choices(ProfileNames(), FlowNames()));

    void SyncChoices(List<string> now)
    {
        foreach (var q in _queues) if (QueueWith.Label(q) is var l && !now.Contains(l, StringComparer.OrdinalIgnoreCase)) now.Add(l);
        for (var i = 0; i < now.Count; i++) if (WithChoices.FirstOrDefault(c => c == now[i]) is { } listed) now[i] = listed;
        ListSync.Sync(WithChoices, now);
    }
    public string MakeHint => MakeFrom is null ? "An empty queue: add cards from their menus." : $"Filled with {MakeFrom}'s open cards, each after what it waits on.";
    partial void OnMakeFromChanged(string? value) => OnPropertyChanged(nameof(MakeHint));

    public QueuesViewModel(ProjectConfig config, AgentsViewModel agents, IFileStore fileStore, string? file = null, bool opening = false)
    {
        _opening = opening;
        _fileStore = fileStore;
        _config = config;
        _agents = agents;
        _file = file ?? QueueStore.PathFor(config.Id, agents.Services.InstanceFolder);
        _queues = QueueStore.Load(_fileStore, _file);
        SyncChoices([QueueWith.Default]);
        _timer = agents.Services.Timers.Create(TimeSpan.FromSeconds(3), Look);
        Show();
        Look();
    }

    bool _closed, _opening;

    public void Close()
    {
        _closed = true;
        _timer.Stop();
    }

    public IReadOnlyList<CardQueue> All => _queues;
    public bool Has(string id) => _queues.Any(q => q.Has(id));
    public CardQueue? Find(string name) => _queues.FirstOrDefault(q => q.Name.Equals(name.Trim(), StringComparison.OrdinalIgnoreCase));

    public void BeginNew(string? board)
    {
        MakeFrom = board;
        NewName = QueueStore.NameFor(board, _queues);
        Error = "";
        RefreshChoices();
        NewWith = QueueWith.Label(null, DefaultFlow());
        IsMaking = true;
    }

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

    public string? SetWith(CardQueue q, string? profile, string? flow)
    {
        if (QueueWith.Resolve(profile, flow, ProfileNames(), FlowNames(), out var useProfile, out var useFlow) is { } bad) return bad;
        if (q.Profile == useProfile && q.Flow == useFlow) return null;
        q.Profile = useProfile;
        q.Flow = useFlow;
        Saved();
        return null;
    }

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

    public string? Rename(CardQueue q, string? name)
    {
        if (QueueStore.Rename(q, name, _queues) is { } why) return why;
        Saved();
        return null;
    }

    public void Move(int from, int to) { if (QueueStore.Move(_queues, from, to)) Saved(); }

    public void TilesChanged() { foreach (var row in Queues) row.Refresh(); OnPropertyChanged(nameof(ShowsStrip)); }

    public void Toggle(CardQueue q)
    {
        if (q.Paused) QueueRun.Resume(q, AgentOf); else QueueRun.Pause(q, "Paused by you.");
        Saved();
    }

    public int SetBatch(CardQueue q, int batch)
    {
        q.Batch = Math.Clamp(batch, 1, CardQueue.MaxBatch);
        Saved();
        return q.Batch;
    }

    void Saved()
    {
        try { QueueStore.Save(_fileStore, _file, _queues); } catch (Exception e) when (e is IOException or UnauthorizedAccessException) { Error = "Couldn't save the queues: " + e.Message; }
        Show();
        Changed?.Invoke();
        Look();
    }

    public void AgentChanged(string? cardId)
    {
        if (_closed || cardId is null || !Has(cardId)) return;
        _changed[cardId] = _agents.Services.Clock.GetUtcNow().UtcDateTime;
        foreach (var r in Queues) if (r.Queue.Has(cardId)) r.Refresh();
        if (_lookPosted || !_queues.Any(q => !q.Paused)) return;
        _lookPosted = true;
        _agents.Services.Ui.Post(() => { _lookPosted = false; Look(); }, UiPriority.Background);
    }
    bool _lookPosted;

    readonly Dictionary<string, DateTime> _changed = new(StringComparer.OrdinalIgnoreCase);
    DateTime _readFrom;

    public void Look()
    {
        if (_closed || _queues.Count == 0) { _timer.Stop(); return; }
        if (_reading) { _again = true; return; }
        _reading = true;
        var boards = _config.Boards;
        var from = _agents.Services.Clock.GetUtcNow().UtcDateTime;
        Task.Run(() => { try { return CardIndex.Read(_fileStore, boards); } catch (Exception) { return []; } })
            .ContinueWith(t => _agents.Services.Ui.Post(() =>
            {
                _reading = false;
                if (_closed) return;
                _readFrom = from;
                Step(t.Result);
                if (_again) { _again = false; Look(); }
            }), TaskScheduler.Default);
    }

    public Func<string, Task?>? Categorise { get; set; }
    readonly HashSet<string> _placed = new(StringComparer.OrdinalIgnoreCase);

    bool Placing(string id)
    {
        if (Categorise is null || _placed.Contains(id) || Categorise(id) is not { } placing) return false;
        _placed.Add(id);
        _ = Relook(placing);
        return true;
    }

    async Task Relook(Task placing)
    {
        try { await placing; } catch (Exception swallowed) { System.Diagnostics.Trace.WriteLine($"QueuesViewModel: {swallowed.Message}"); }
        if (!_closed) Look();
    }

    string? Begin(CardQueue q, string id) =>
        q.Profile is not null || q.Flow is not null ? (StartWith ?? ((c, _, _) => Start?.Invoke(c))).Invoke(id, q.Profile, q.Flow) : Start?.Invoke(id);

    void Step(List<BoardCard> cards)
    {
        _index = Blockers.Index(cards);
        var dirty = false;
        if (_opening)
        {
            _opening = false;
            foreach (var q in _queues)
                if (QueueRun.Reopened(q, Card, AgentOf, _index, Detail)) { dirty = true; Row(q)?.Said(new QueueStep.Held(QueueRun.HeldText(q))); }
        }
        foreach (var q in _queues.Where(q => QueueRun.AllDone(q, Card)).ToList())
        {
            _queues.Remove(q);
            dirty = true;
            Show();
        }
        foreach (var q in _queues.ToList())
        {
            var before =(q.Started.Count, q.Released.Count, q.Paused);
            var step = QueueRun.Next(q, Card, AgentOf, _index, Detail);
            var began = new List<string>();
            while (step is QueueStep.Start first && q.Batch > 1 && began.Count < q.Batch)
            {
                if (Placing(first.Id)) { step = new QueueStep.Wait($"Putting {first.Id} on its story board before starting it."); break; }
                if (Begin(q, first.Id) is { } failed) { QueueRun.Pause(q, $"Couldn't start {first.Id}: {failed}.", first.Id); step = new QueueStep.Pause(first.Id, q.Why!); break; }
                QueueRun.Started(q, first.Id);
                began.Add(first.Id);
                step = QueueRun.Next(q, Card, AgentOf, _index, Detail);
            }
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
        if (_queues.Any(q => !q.Paused)) { if (!_timer.IsEnabled) _timer.Start(); }
        else _timer.Stop();
    }

    public BoardCard? Card(string id) => _index.GetValueOrDefault(id);

    List<AgentViewModel> OnCard(string id) =>
        _agents.Agents.Where(a => a.CardId is { } c && c.Equals(id, StringComparison.OrdinalIgnoreCase) && a.Purpose != AgentPurposes.Improve).ToList();

    public AgentViewModel? LiveAgent(string id) => _agents.ForCard(id);

    public QueueAgent AgentOf(string id) =>
        QueueAgents.Of(OnCard(id).Select(a => new QueueAgentFacts(a.IsLiveOnCard, a.State == AgentState.NeedsYou,
            a.Flow is { Running: true } or { Finishing: true } || a.CutOff, a.Created, a.EndedInError,
            Limited: a.IsLiveOnCard && (a.LimitHit || a.ContinueAt is not null) && a.State is AgentState.Idle or AgentState.Saved,
            CutShort: a.CutShort)).ToList());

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

    void Check(CardQueue q, string id, string next)
    {
        if (Card(id) is not { } card || Card(next) is not { } nextCard || !_checking.Add(id)) return;
        string Text(BoardCard c) { try { return _fileStore.ReadAllText(c.File); } catch (Exception) { return c.Card.Title + "\n\n" + c.Card.Description; } }
        var prompt = QueueCheck.Prompt(card.Card, Text(card), nextCard.Card, Text(nextCard));
        Ask(prompt).ContinueWith(t => _agents.Services.Ui.Post(() =>
        {
            _checking.Remove(id);
            var answer = QueueCheck.Parse(t.IsCompletedSuccessfully ? t.Result : null);
            q.Gates[id] = answer is { } a ? new QaGate(a.Blocking, next, a.Why)
                : new QaGate(true, next, "the check gave no clear answer, so it waits for done");
            Saved();
        }), TaskScheduler.Default);
    }

    public IReadOnlyList<string> ChipsFor(string id) =>
        _queues.Where(q => q.Has(id)).Select(q => $"⏵ {q.Name} {q.Cards.FindIndex(c => c.Equals(id, StringComparison.OrdinalIgnoreCase)) + 1}").ToList();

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

    public void DropOn(CardQueue q, IReadOnlyList<string> ids)
    {
        var added = Add(q, ids);
        if (Row(q) is { } row)
            row.Doing = added.Count == 0 ? "Added nothing: those are in the queue already, or no board has them." : $"Added {string.Join(", ", added)}.";
    }

    public void TakeOut(IReadOnlyList<string> ids)
    {
        var gone = new List<string>();
        foreach (var q in _queues.ToList())
            foreach (var id in ids)
                if (Remove(q, id) && !gone.Contains(id)) gone.Add(id);
    }

    public void DropOnKey(string key, IReadOnlyList<string> ids, string? before = null)
    {
        if (Queues.FirstOrDefault(r => r.Key == key) is not { } row) return;
        var added = ids.Where(i => !row.Queue.Has(i)).ToList();
        var moved = QueueOrder.MoveBefore(row.Queue, ids, before);
        if (added.Count > 0) { DropOn(row.Queue, added); if (QueueOrder.MoveBefore(row.Queue, ids, before)) Saved(); }
        else if (moved) { Saved(); row.Doing = "Moved."; }
        else row.Doing = "Added nothing: those are in the queue already, or no board has them.";
    }

    QueueViewModel? Row(CardQueue q) => Queues.FirstOrDefault(r => r.Queue == q);

    void Show()
    {
        ListSync.Sync(Queues, _queues.Select(q => Row(q) ?? new QueueViewModel(this, q)).ToList());
        foreach (var r in Queues) r.Refresh();
        OnPropertyChanged(nameof(HasQueues));
        OnPropertyChanged(nameof(ShowsStrip));
    }
}

public partial class QueueViewModel(QueuesViewModel owner, CardQueue queue) : ObservableObject
{
    public CardQueue Queue { get; } = queue;
    public string Name => Queue.Name;
    [ObservableProperty] public partial string Summary { get; set; } = "";
    [ObservableProperty] public partial string Doing { get; set; } = "";
    [ObservableProperty] [NotifyPropertyChangedFor(nameof(Arrow), nameof(IsFolded))] public partial bool IsOpen { get; set; } = true;
    public bool IsFolded => !IsOpen;
    public string Arrow => IsOpen ? "▾" : "▸";
    public string Key => "queue:" + Name;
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

    [ObservableProperty] [NotifyPropertyChangedFor(nameof(ShowsName))] public partial bool IsRenaming { get; set; }
    public bool ShowsName => !IsRenaming;
    [ObservableProperty] public partial string RenameText { get; set; } = "";
    [ObservableProperty] public partial string RenameError { get; set; } = "";

    public enum Deleting { No, Queue, WithCards }
    [ObservableProperty] [NotifyPropertyChangedFor(nameof(ConfirmingDelete), nameof(DeleteQuestion), nameof(DeleteText))]
    public partial Deleting AskingDelete { get; set; }
    public bool ConfirmingDelete => AskingDelete != Deleting.No;
    List<string> Unfinished => Queue.Cards.Where(id => owner.Card(id) is { Done: false }).ToList();
    public string DeleteQuestion => AskingDelete == Deleting.WithCards
        ? Unfinished is { Count: > 0 } u
            ? $"Delete {Name} and its {Plural(u.Count, "unfinished card")} ({string.Join(", ", u)})? They go to their boards' .deleted folders; done cards stay."
            : $"Delete {Name}? It has no unfinished cards, so no card is deleted."
        : $"Delete {Name}? Its cards stay on their boards.";
    public string DeleteText => AskingDelete == Deleting.WithCards ? "Delete queue and cards" : "Delete queue";
    static string Plural(int n, string what) => n == 1 ? $"1 {what}" : $"{n} {what}s";

    public string With
    {
        get => QueueWith.Label(Queue);
        set
        {
            if (string.IsNullOrWhiteSpace(value)) { owner.Ui.Post(() => OnPropertyChanged(nameof(With))); return; }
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
    public void RefreshWith() => owner.RefreshChoices();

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

public partial class QueueCardViewModel(QueueViewModel queue, int place, string id, BoardCard? card, string state, CardViewModel? tile = null, int count = 0,
    AgentViewModel? agent = null)
{
    public int Place { get; } = place;
    public string Id { get; } = id;
    public string Title => card?.Card.Title ?? "";
    public string State { get; } = state;
    public string Where => card is null ? "not on a board" : $"{card.Board} · {card.Column}";
    public string Column => card?.Column ?? "not on a board";
    public string BoardName => card?.Board ?? "";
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
    public AgentViewModel? Agent { get; } = agent;
    public bool HasAgent => Agent is not null;
    public bool IsFirst => Place == 1;
    public bool IsLast => Place >= count;
    public bool IsDone => State == "done";
    public bool IsWorking => State == "working";
    public bool IsFailed => State is "failed" or QueueRun.StoppedHere;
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
