using System.Collections.ObjectModel;
using Avalonia.Threading;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using Darg.Core;

namespace Darg.Mobile.ViewModels;

public interface IPolled
{
    void StartPolling();
    void StopPolling();
}

public sealed partial class AgentsListViewModel : ObservableObject, IPolled
{
    public static TimeSpan PollEvery { get; set; } = TimeSpan.FromSeconds(3);

    readonly ShellViewModel _shell;
    readonly string _project;
    DispatcherTimer? _timer;

    public ObservableCollection<RemoteAgent> Agents { get; } = [];

    [ObservableProperty] string _status = "Loading…";
    [ObservableProperty] bool _bad;
    bool _busy;

    public AgentsListViewModel(ShellViewModel shell, string projectId)
    {
        _shell = shell;
        _project = projectId;
    }

    [RelayCommand]
    public async Task Refresh()
    {
        if (_shell.Client is not { } client || _busy) return;
        _busy = true;
        try
        {
            var list = RemoteAgent.List(await client.Call("agents", new { project = _project }));
            if (!list.SequenceEqual(Agents))
            {
                Agents.Clear();
                foreach (var a in list) Agents.Add(a);
            }
            Bad = false;
            Status = list.Count == 0 ? "No agents in this project. Start one on the PC, or from a card." : "";
        }
        catch (Exception e) when (e is DargClientException or ApiError) { Bad = true; Status = e.Message; }
        finally { _busy = false; }
    }

    [RelayCommand]
    void Open(RemoteAgent agent)
    {
        var page = new AgentPageViewModel(_shell, agent.Id, agent.Name);
        _shell.Show(page);
        _ = page.Refresh();
    }

    public void StartPolling()
    {
        _ = Refresh();
        _timer ??= new DispatcherTimer(PollEvery, DispatcherPriority.Background, (_, _) => _ = Refresh());
        _timer.Start();
    }

    public void StopPolling() => _timer?.Stop();
}

public sealed partial class AgentPageViewModel : PageViewModel, IPolled
{
    public static TimeSpan PollEvery { get; set; } = TimeSpan.FromSeconds(2);

    readonly AgentFeed _feed;
    DispatcherTimer? _timer;
    Task? _reading;

    public string Id { get; }
    public string Name { get; }
    public override string Title => Name;

    public ObservableCollection<EntryRow> Entries { get; } = [];

    [ObservableProperty] string _stateLine = "";
    [ObservableProperty] bool _working;
    [ObservableProperty] bool _needsYou;
    [ObservableProperty] string _status = "";
    [ObservableProperty] bool _bad;
    [ObservableProperty] bool _loading = true;
    [ObservableProperty] [NotifyCanExecuteChangedFor(nameof(SendCommand))] string _compose = "";
    [ObservableProperty] [NotifyCanExecuteChangedFor(nameof(SendCommand))] bool _sending;

    public string SendHint => Working ? "Nudge it (it reads this mid-turn)…" : "Message the agent…";

    public AgentPageViewModel(ShellViewModel shell, string id, string name)
    {
        Id = id;
        Name = name;
        _feed = new AgentFeed((command, args) => shell.Client is { } c ? c.Call(command, args) : throw new DargClientException("Not connected."), id);
    }

    partial void OnWorkingChanged(bool value) => OnPropertyChanged(nameof(SendHint));

    [RelayCommand]
    public Task Refresh() => _reading ?? Read();

    async Task Read()
    {
        var reading = Fetch();
        _reading = reading;
        try { await reading; }
        finally { _reading = null; }
    }

    async Task Fetch()
    {
        try
        {
            var from = await _feed.Refresh();
            while (Entries.Count > from) Entries.RemoveAt(Entries.Count - 1);
            for (var i = from; i < _feed.Entries.Count; i++) Entries.Add(new EntryRow(_feed.Entries[i]));
            Working = _feed.Working;
            NeedsYou = _feed.NeedsYou;
            StateLine = _feed.Activity.Length > 0 && Working ? $"{_feed.StateText} · {_feed.Activity}" : _feed.StateText;
            Bad = false;
            Status = NeedsYou ? "It's waiting on a question or a permission: answer it on the PC." : "";
        }
        catch (Exception e) when (e is DargClientException or ApiError) { Bad = true; Status = e.Message; }
        catch (Exception e) { Bad = true; Status = $"Couldn't read it: {e.GetType().Name}: {e.Message}"; }
        finally { Loading = false; }
    }

    bool CanSend() => !Sending && Compose.Trim().Length > 0;

    [RelayCommand(CanExecute = nameof(CanSend))]
    public async Task Send()
    {
        var text = Compose.Trim();
        Sending = true;
        try
        {
            await _feed.Send(text);
            Compose = "";
            Bad = false;
            Status = "";
            if (_reading is { } running) await running;
            await Read();
        }
        catch (Exception e) when (e is DargClientException or ApiError) { Bad = true; Status = e.Message; }
        finally { Sending = false; }
    }

    public void StartPolling()
    {
        _ = Refresh();
        _timer ??= new DispatcherTimer(PollEvery, DispatcherPriority.Background, (_, _) => _ = Refresh());
        _timer.Start();
    }

    public void StopPolling() => _timer?.Stop();
}

public sealed partial class EntryRow : ObservableObject
{
    public TranscriptEntry Entry { get; }
    readonly string _detail;

    public EntryRow(TranscriptEntry entry)
    {
        Entry = entry;
        _detail = entry.Kind == "tool"
            ? string.Join("\n", new[]
            {
                entry.Removed is null ? null : "− " + entry.Removed.Replace("\n", "\n− "),
                entry.Added is null ? null : "+ " + entry.Added.Replace("\n", "\n+ "),
                entry.Preview, entry.Result,
            }.Where(s => !string.IsNullOrEmpty(s)))
            : entry.Text;
        Hidden = TranscriptEntry.FoldText(_detail).Hidden;
    }

    public bool IsUser => Entry.Kind == "user";
    public bool IsAgent => Entry.Kind == "agent";
    public bool IsNote => Entry.Kind == "note";
    public bool IsStep => Entry.Kind == "tool";
    public bool IsAsk => Entry.Kind is "permission" or "question";
    public bool IsBad => Entry.Error;

    public string Line => IsStep ? Entry.StepLine
        : Entry.Kind == "permission" ? $"{(Entry.Pending ? "Asks to use" : "Asked to use")} {Entry.Tool}{(Entry.Result is { } r ? $" · {r}" : "")}"
        : Entry.Pending ? "Asks you" : "Asked you";

    public int Hidden { get; }

    [ObservableProperty] [NotifyPropertyChangedFor(nameof(Text), nameof(MoreLabel), nameof(ShowText))] bool _expanded;

    public string Text => Expanded || Hidden == 0 ? _detail : TranscriptEntry.FoldText(_detail).Shown;
    public bool ShowText => _detail.Length > 0 && !IsUser && (!IsStep || Expanded);
    public bool ShowMore => CanExpand && !IsStep;
    public bool CanExpand => IsStep ? _detail.Length > 0 : Hidden > 0;
    public string MoreLabel => IsStep ? (Expanded ? "Hide" : "Show") : Expanded ? "Show less" : $"Show {Hidden} more line{(Hidden == 1 ? "" : "s")}";

    [RelayCommand]
    void Toggle() { if (CanExpand) Expanded = !Expanded; }
}
