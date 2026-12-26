using System.Collections.ObjectModel;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using Darg.Core;

namespace Darg.Desktop.ViewModels;

public partial class AgentsViewModel
{
    RunningAgents _running => RunningAgents.For(Services.InstanceFolder, Services.Files);

    public ObservableCollection<WasRunningRow> WasRunning { get; } = [];
    [ObservableProperty] public partial bool HasWasRunning { get; set; }
    [ObservableProperty] public partial string WasRunningTitle { get; set; } = "";
    [ObservableProperty] public partial bool CanRestartAll { get; set; }

    void NoteRunning(AgentViewModel a)
    {
        if (a.RunningHere)
        {
            _running.Running(a.AsRunning(project.Id, project.Name));
            _running.CarriedOn(project.Id, a.Id);
        }
        else _running.Stopped(a.Id);
    }

    void LoadWasRunning()
    {
        WasRunning.Clear();
        foreach (var e in _running.WasRunning(project.Id)) WasRunning.Add(new WasRunningRow(e));
        RefreshWasRunning();
    }

    void RefreshWasRunning()
    {
        foreach (var row in WasRunning) row.Update(Find(row.Entry.Id));
        HasWasRunning = WasRunning.Count > 0;
        WasRunningTitle = WasRunning.Count == 1 ? "1 agent was running when Darg last stopped" : $"{WasRunning.Count} agents were running when Darg last stopped";
        CanRestartAll = WasRunning.Count(r => r.CanRestart) > 1;
    }

    [RelayCommand]
    public void RestartWasRunning(WasRunningRow? row)
    {
        if (row is null) return;
        var free = RestartRoom();
        RestartRow(row, ref free);
        Fill();
    }

    [RelayCommand]
    void RestartAllWasRunning()
    {
        var free = RestartRoom();
        foreach (var row in WasRunning.Where(r => r.CanRestart).ToList()) RestartRow(row, ref free);
        Fill();
    }

    int RestartRoom()
    {
        CheckDisk(); CheckMemory();
        return _diskHold || _memHold ? 0
            : Math.Min(AgentCap.Free(project.MaxAgents, Running()), AgentCap.Free(AgentCap.InstanceMax, RunningEverywhere()));
    }

    void RestartRow(WasRunningRow row, ref int free)
    {
        Restart(row.Entry, ref free);
        _running.Dismiss(project.Id, row.Entry.Id);
        WasRunning.Remove(row);
        RefreshWasRunning();
    }

    [RelayCommand]
    void DismissWasRunning()
    {
        _running.Dismiss(project.Id);
        WasRunning.Clear();
        RefreshWasRunning();
    }

    public const string RestartLabel = "↻ Restart (it was running when Darg stopped)";
    public const string RestoredNote = "Listed again from Darg's record of running agents: its transcript here was lost when it stopped, but its Claude session carries on.";

    void Restart(RunningEntry e, ref int free)
    {
        var a = Find(e.Id);
        if (e.CarriedOn is not null || a is not null && a.RunningHere) return;
        if (a is null)
        {
            if (e.Record is not { } kept) return;
            var r = kept.Clone();
            r.Updated = Services.Clock.GetLocalNow().DateTime;
            a = new AgentViewModel(Services, r, _store, _fileStore);
            a.ArrivedFromDisk();
            a.Items.Add(new NoteItem(RestoredNote, false));
            Add(a, select: true);
            a.Save();
        }
        else Selected = a;
        Shown = a;
        if (free > 0 && !_pending.Any(p => p.IsPending)) { free--; a.Say(RestartLabel, AgentViewModel.CutOffMessage); }
        else if (a.SayWhenFree(RestartLabel, AgentViewModel.CutOffMessage)) _pending.Add(a);
    }
}

public partial class WasRunningRow(RunningEntry entry) : ObservableObject
{
    public RunningEntry Entry { get; } = entry;
    public string Title => Entry.Name.Length > 0 ? Entry.Name : Entry.Id;
    public string Detail => string.Join(" · ", new[] { Entry.Card, Entry.Purpose, $"since {Entry.Since.ToLocalTime():HH:mm}" }.Where(s => !string.IsNullOrEmpty(s)));
    public string Prompt => Entry.Prompt;
    [ObservableProperty] public partial string Now { get; set; } = "";
    [ObservableProperty] public partial bool CanRestart { get; set; }

    public void Update(AgentViewModel? agent)
    {
        (Now, CanRestart) = agent switch
        {
            { RunningHere: true } => ("carrying on now", false),
            { RunningElsewhere: true } => (agent.RunningOn ?? "running elsewhere", false),
            not null when Entry.CarriedOn is { } at => ($"carried on at {at.ToLocalTime():HH:mm}, stopped since", false),
            null when Entry.CarriedOn is { } at => ($"carried on at {at.ToLocalTime():HH:mm} and finished", false),
            not null => ("listed, stopped", true),
            null when Entry.Record is null => ("not listed, and nothing kept to restart it from", false),
            null => ("no longer listed: Restart lists it again and resumes its session", true),
        };
    }
}
