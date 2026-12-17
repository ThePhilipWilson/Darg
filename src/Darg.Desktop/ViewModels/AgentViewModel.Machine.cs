using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using Darg.Core;

namespace Darg.Desktop.ViewModels;

/// <summary>AGE-0006: which machine runs the agent. Its record names the machine that last ran it and, while a turn runs,
/// when that turn started; both are saved at once as a turn starts and ends. Another machine lists it as "Running on the PC
/// since 14:02" and sends it nothing until that clears, or until it is taken over (the plan's first Question: an inline
/// confirm). A message once it's clear carries it on here. The machine that loses a live agent ends its session: the list
/// following the disk (AGE-0007, <see cref="StoreFollow"/>) reads it again from the other machine's record.</summary>
public partial class AgentViewModel
{
    MachineMark _here => Services.Machine;
    MachineMark? _machine;
    DateTimeOffset? _turnStarted;
    /// <summary>Another machine's agent waiting to start under its cap: its first message, kept so saving here doesn't lose it.</summary>
    string? _foreignPending;

    /// <summary>This machine, as records name it.</summary>
    public MachineMark Here => _here;
    /// <summary>The machine that last ran it; null for a record from before machines were marked (this machine's).</summary>
    public MachineMark? Machine => _machine;
    /// <summary>When the turn running on <see cref="Machine"/> started; null between turns.</summary>
    public DateTimeOffset? TurnStarted => _turnStarted;
    /// <summary>Its record names another machine (running there or not).</summary>
    public bool OnOtherMachine => !Machines.IsThis(_machine, _here);
    /// <summary>The other machine, as said on screen ("the PC"); null when it is this one's.</summary>
    public string? OtherMachine => _machine is { } m && OnOtherMachine ? Machines.Label(m, _here) : null;
    /// <summary>"Running on the PC since 14:02" while a turn of it runs on another machine; null otherwise.</summary>
    public string? RunningOn => Machines.RunningOn(_machine, _turnStarted, _here);
    public bool RunningElsewhere => RunningOn is not null;
    /// <summary>The same, as the API carries it (<c>runningOn</c>).</summary>
    public RunningOnMark? RunningMark => RunningOnMark.Of(_machine, _turnStarted, _here);
    /// <summary>Whether its message box takes a message: not while it runs on another machine.</summary>
    public bool CanCompose => !RunningElsewhere;
    public string ComposeHint => RunningOn is { } on
        ? $"{on}. Nothing can be sent to it here until that turn ends, or Take over."
        : "Message this agent… (Enter sends, Shift+Enter for a new line)";
    /// <summary>Take over was pressed: asking once before the agent becomes this machine's.</summary>
    [ObservableProperty] public partial bool ConfirmingTakeOver { get; set; }

    void MarkChanged()
    {
        OnPropertyChanged(nameof(Machine));
        OnPropertyChanged(nameof(OnOtherMachine));
        OnPropertyChanged(nameof(OtherMachine));
        OnPropertyChanged(nameof(RunningOn));
        OnPropertyChanged(nameof(RunningElsewhere));
        OnPropertyChanged(nameof(CanCompose));
        OnPropertyChanged(nameof(ComposeHint));
        OnPropertyChanged(nameof(StateText));
        if (!RunningElsewhere) ConfirmingTakeOver = false;
    }

    /// <summary>The mark as a record loads it: a turn this machine marked is not running now (Darg has just started), so that
    /// mark is cleared and saved, else the other machine would list it running here for good. Returns whether it was.</summary>
    bool LoadMark(AgentRecord r)
    {
        _machine = r.Machine;
        _turnStarted = r.TurnStarted;
        if (!Machines.IsThis(r.Machine, _here) || r.TurnStarted is null) return false;
        _turnStarted = null;
        return true;
    }

    /// <summary>A turn starts here: the record is this machine's from now, and says since when.</summary>
    void MarkTurnStarted()
    {
        _machine = _here;
        _foreignPending = null;
        _turnStarted = Services.Clock.GetLocalNow();
        MarkChanged();
    }

    /// <summary>The turn running here ended (or its session did).</summary>
    void MarkTurnEnded()
    {
        if (_turnStarted is null || !Machines.IsThis(_machine, _here)) return;
        _turnStarted = null;
        MarkChanged();
    }

    /// <summary>Before anything is sent: refused (with why) while it runs on another machine; else, when its record is
    /// another machine's, it becomes this one's and its transcript says so.</summary>
    string? ClaimToSend()
    {
        if (RunningOn is { } on) return on;
        if (OtherMachine is { } from)
        {
            Items.Add(new NoteItem($"Carried on from {from}.", false));
            _machine = _here;
            _foreignPending = null;
            MarkChanged();
        }
        return null;
    }

    /// <summary>Take over: asks once first (<see cref="ConfirmingTakeOver"/>).</summary>
    [RelayCommand]
    void AskTakeOver() { if (RunningElsewhere) ConfirmingTakeOver = true; }

    [RelayCommand]
    void CancelTakeOver() => ConfirmingTakeOver = false;

    /// <summary>The agent becomes this machine's though the other still marks a turn running (a PC asleep mid-turn): saved
    /// at once, so the other machine, seeing it, ends its own session. A message then carries it on here.</summary>
    [RelayCommand]
    public void TakeOver()
    {
        ConfirmingTakeOver = false;
        if (RunningOn is not { } was || OtherMachine is not { } from) return;
        Items.Add(new NoteItem($"Taken over from {from} ({char.ToLowerInvariant(was[0])}{was[1..]}). That machine ends its session when it sees this; send a message to carry on here.", false));
        _machine = _here;
        _turnStarted = null;
        _foreignPending = null;
        Activity = $"Taken over from {from}: send a message to carry on.";
        MarkChanged();
        Save();
    }

    /// <summary>It was live here when another machine took it over (AGE-0006: its record, changed on disk, names that machine):
    /// this is the copy read from that record, the session here having ended. Its transcript says so (not saved: the record
    /// is the other machine's until it is carried on here).</summary>
    public void NoteTakenOver()
    {
        var note = $"Taken over on {OtherMachine ?? "another machine"}: its session here has ended. Send a message to carry it on here once it is free there.";
        Items.Add(new NoteItem(note, false));
        Activity = note;
    }
}
