using System.Collections.ObjectModel;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using Darg.Core;

namespace Darg.Desktop.ViewModels;

/// <summary>WOR-0259: which agents are running is kept on disk as they start and stop (<see cref="RunningAgents"/>), so
/// after a crash or close the Agents view lists what was running when Darg stopped, each with Restart, whether or not its
/// own record survived (a card agent's goes once it stops, WOR-0183).</summary>
public partial class AgentsViewModel
{
    /// <summary>This run's record of running agents for the instance.</summary>
    RunningAgents _running => RunningAgents.For(Services.InstanceFolder);

    /// <summary>What was running in this project when Darg last stopped, until restarted or dismissed.</summary>
    public ObservableCollection<WasRunningRow> WasRunning { get; } = [];
    [ObservableProperty] public partial bool HasWasRunning { get; set; }
    /// <summary>"3 agents were running when Darg last stopped".</summary>
    [ObservableProperty] public partial string WasRunningTitle { get; set; } = "";
    /// <summary>More than one can be restarted: Restart all shows.</summary>
    [ObservableProperty] public partial bool CanRestartAll { get; set; }

    /// <summary>Its running state as the record keeps it: noted while it runs here, taken off once it stops.</summary>
    void NoteRunning(AgentViewModel a)
    {
        if (a.RunningHere)
        {
            _running.Running(a.AsRunning(project.Id, project.Name));
            _running.CarriedOn(project.Id, a.Id); // listed as was running: it carries on, so it isn't one to restart once it ends
        }
        else _running.Stopped(a.Id);
    }

    void LoadWasRunning()
    {
        WasRunning.Clear();
        foreach (var e in _running.WasRunning(project.Id)) WasRunning.Add(new WasRunningRow(e));
        RefreshWasRunning();
    }

    /// <summary>Each row says how its agent stands now: carrying on, listed and stopped, or not listed.</summary>
    void RefreshWasRunning()
    {
        foreach (var row in WasRunning) row.Update(Find(row.Entry.Id));
        HasWasRunning = WasRunning.Count > 0;
        WasRunningTitle = WasRunning.Count == 1 ? "1 agent was running when Darg last stopped" : $"{WasRunning.Count} agents were running when Darg last stopped";
        CanRestartAll = WasRunning.Count(r => r.CanRestart) > 1;
    }

    /// <summary>Start it again: a listed agent that has stopped is sent the carry-on message, which resumes its session; one
    /// whose record is gone is listed again from what was kept and resumed the same way. One running already is left be.</summary>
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

    /// <summary>How many restarted agents may start now (WOR-0458): what the project's cap and the instance's leave, none
    /// while the drive or memory holds, as Continue all saved counts it.</summary>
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

    /// <summary>Done with the list: it goes, here and on disk.</summary>
    [RelayCommand]
    void DismissWasRunning()
    {
        _running.Dismiss(project.Id);
        WasRunning.Clear();
        RefreshWasRunning();
    }

    /// <summary>The message a restarted agent is sent: as an agent cut off mid-turn is (WOR-0221).</summary>
    public const string RestartLabel = "↻ Restart (it was running when Darg stopped)";
    /// <summary>The note a restarted agent whose record was gone carries: its transcript here is lost, Claude's isn't.</summary>
    public const string RestoredNote = "Listed again from Darg's record of running agents: its transcript here was lost when it stopped, but its Claude session carries on.";

    void Restart(RunningEntry e, ref int free)
    {
        var a = Find(e.Id);
        if (e.CarriedOn is not null || a is not null && a.RunningHere) return; // carried on already: running, or finished
        if (a is null)
        {
            if (e.Record is not { } kept) return;
            var r = kept.Clone();
            r.Updated = DateTime.Now;
            a = new AgentViewModel(Services, r, _store, _fileStore);
            a.ArrivedFromDisk(); // not a cut-off to resume by itself: the restart below carries it on
            a.Items.Add(new NoteItem(RestoredNote, false));
            Add(a, select: true);
            a.Save();
        }
        else Selected = a;
        Shown = a;
        // WOR-0458: a resume starts a claude process like a new agent, so only as many as the caps leave room for start now;
        // the rest wait in the cap's line, first asked first, and start as agents at work stop
        if (free > 0 && !_pending.Any(p => p.IsPending)) { free--; a.Say(RestartLabel, AgentViewModel.CutOffMessage); }
        else if (a.SayWhenFree(RestartLabel, AgentViewModel.CutOffMessage)) _pending.Add(a);
    }
}

/// <summary>A row of the Agents view's "was running" list (WOR-0259).</summary>
public partial class WasRunningRow(RunningEntry entry) : ObservableObject
{
    public RunningEntry Entry { get; } = entry;
    public string Title => Entry.Name.Length > 0 ? Entry.Name : Entry.Id;
    /// <summary>Its card, what it was for and since when: "WOR-0259 · work · since 05:22".</summary>
    public string Detail => string.Join(" · ", new[] { Entry.Card, Entry.Purpose, $"since {Entry.Since.ToLocalTime():HH:mm}" }.Where(s => !string.IsNullOrEmpty(s)));
    public string Prompt => Entry.Prompt;
    /// <summary>How it stands now.</summary>
    [ObservableProperty] public partial string Now { get; set; } = "";
    [ObservableProperty] public partial bool CanRestart { get; set; }

    public void Update(AgentViewModel? agent)
    {
        (Now, CanRestart) = agent switch
        {
            { RunningHere: true } => ("carrying on now", false),
            { RunningElsewhere: true } => (agent.RunningOn ?? "running elsewhere", false),
            // it carried on after Darg started again and has since stopped: finished, nothing to restart (a task agent that
            // finished is forgotten, WOR-0183; Restart would send its finished card "carry on")
            not null when Entry.CarriedOn is { } at => ($"carried on at {at.ToLocalTime():HH:mm}, stopped since", false),
            null when Entry.CarriedOn is { } at => ($"carried on at {at.ToLocalTime():HH:mm} and finished", false),
            not null => ("listed, stopped", true),
            null when Entry.Record is null => ("not listed, and nothing kept to restart it from", false),
            null => ("no longer listed: Restart lists it again and resumes its session", true),
        };
    }
}
