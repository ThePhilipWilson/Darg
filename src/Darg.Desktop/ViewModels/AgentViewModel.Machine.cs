using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using Darg.Core;

namespace Darg.Desktop.ViewModels;

public partial class AgentViewModel
{
    MachineMark _here => Services.Machine;
    MachineMark? _machine;
    DateTimeOffset? _turnStarted;
    string? _foreignPending;

    public MachineMark Here => _here;
    public MachineMark? Machine => _machine;
    public DateTimeOffset? TurnStarted => _turnStarted;
    public bool OnOtherMachine => !Machines.IsThis(_machine, _here);
    public string? OtherMachine => _machine is { } m && OnOtherMachine ? Machines.Label(m, _here) : null;
    public string? RunningOn => Machines.RunningOn(_machine, _turnStarted, _here, Services.Clock);
    public bool RunningElsewhere => RunningOn is not null;
    public RunningOnMark? RunningMark => RunningOnMark.Of(_machine, _turnStarted, _here, Services.Clock);
    public bool CanCompose => !RunningElsewhere;
    public string ComposeHint => RunningOn is { } on
        ? $"{on}. Nothing can be sent to it here until that turn ends, or Take over."
        : "Message this agent… (Enter sends, Shift+Enter for a new line)";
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

    bool LoadMark(AgentRecord r)
    {
        _machine = r.Machine;
        _turnStarted = r.TurnStarted;
        if (!Machines.IsThis(r.Machine, _here) || r.TurnStarted is null) return false;
        _turnStarted = null;
        return true;
    }

    void MarkTurnStarted()
    {
        _machine = _here;
        _foreignPending = null;
        _turnStarted = Services.Clock.GetLocalNow();
        MarkChanged();
    }

    void MarkTurnEnded()
    {
        if (_turnStarted is null || !Machines.IsThis(_machine, _here)) return;
        _turnStarted = null;
        MarkChanged();
    }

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

    [RelayCommand]
    void AskTakeOver() { if (RunningElsewhere) ConfirmingTakeOver = true; }

    [RelayCommand]
    void CancelTakeOver() => ConfirmingTakeOver = false;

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

    public void NoteTakenOver()
    {
        var note = $"Taken over on {OtherMachine ?? "another machine"}: its session here has ended. Send a message to carry it on here once it is free there.";
        Items.Add(new NoteItem(note, false));
        Activity = note;
    }
}
