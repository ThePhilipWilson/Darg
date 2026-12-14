using System.ComponentModel;
using Avalonia.Threading;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using Darg.Core;

namespace Darg.Desktop.ViewModels;

/// <summary>The footer's sync line (AUT-0006; the Auto-sync plan's "The footer line"): the project on screen's sync state on
/// the right of the footer, "synced 2 min ago" (ticking), "syncing…", "3 changes to push", "offline · 3 changes to push",
/// "can't push: …", and "1 conflict" in the <c>Warn</c> colour. A click opens the project's Sync section. A new conflict
/// notifies nothing (the plan's answer: footer and rail only).</summary>
public sealed partial class SyncLineViewModel : ObservableObject, IDisposable
{
    /// <summary>How often "synced n min ago" is said again (20 s; a test shortens it).</summary>
    public TimeSpan TickEvery
    {
        get => _tick.Interval;
        set => _tick.Interval = value;
    }

    readonly IUiTimer _tick;
    readonly TimeProvider _clock;
    Func<DateTimeOffset>? _now;
    ProjectViewModel? _project;

    /// <summary>The clock the line reads (a test can move it on).</summary>
    public Func<DateTimeOffset> Now { get => _now ?? (() => _clock.GetLocalNow()); set => _now = value; }

    public SyncLineViewModel(TimeProvider? clock = null, IUiTimers? timers = null)
    {
        _clock = clock ?? TimeProvider.System;
        _tick = (timers ?? UiTimers.Real).Create(TimeSpan.FromSeconds(20), Changed);
    }

    /// <summary>The project on screen, whose sync the line says.</summary>
    public ProjectViewModel? Project
    {
        get => _project;
        set
        {
            if (_project == value) return;
            if (_project is not null) _project.PropertyChanged -= ProjectChanged;
            _project = value;
            if (_project is not null) _project.PropertyChanged += ProjectChanged;
            Changed();
        }
    }

    void ProjectChanged(object? sender, PropertyChangedEventArgs e)
    {
        if (e.PropertyName is nameof(ProjectViewModel.LastSync) or nameof(ProjectViewModel.SyncRunning)) Changed();
    }

    /// <summary>Say it again: the state changed, the project did, or the clock moved on.</summary>
    public void Changed()
    {
        OnPropertyChanged(nameof(Text));
        OnPropertyChanged(nameof(Shows));
        OnPropertyChanged(nameof(IsWarn));
        OnPropertyChanged(nameof(Tip));
        // only "synced n min ago" changes with the clock
        var ticking = Project is { SyncRunning: false, LastSync.Kind: SyncKind.Synced };
        if (ticking && !_tick.IsEnabled) _tick.Start();
        else if (!ticking && _tick.IsEnabled) _tick.Stop();
    }

    public string Text => Words(Project?.LastSync, Project?.SyncRunning == true, Now());

    public bool Shows => Text.Length > 0;

    /// <summary>Conflicts: the line is in the <c>Warn</c> colour.</summary>
    public bool IsWarn => Project is { SyncRunning: false, HasSyncConflict: true };

    public string Tip
    {
        get
        {
            if (Project is not { } p) return "";
            var lines = new List<string>();
            if (p.SyncRunning) lines.Add($"Syncing {p.Name}'s .darg with its darg branch.");
            if (p.LastSync is { } s)
            {
                lines.Add($"Last round ended at {s.When.LocalDateTime:HH:mm}: {s.Text}.");
                if (s.Reason.Length > 0 && s.Kind != SyncKind.CantPush) lines.Add(s.Reason);
            }
            lines.Add("Click to open the Sync panel.");
            return string.Join("\n", lines);
        }
    }

    /// <summary>The line's words: empty before a round has ended here (and none runs), "syncing…" while one runs, "synced
    /// 2 min ago", "sync off", "not pushed: why" for a folder that pushes nowhere, else the state's own words
    /// (<see cref="SyncState.Text"/>).</summary>
    public static string Words(SyncState? state, bool running, DateTimeOffset now)
    {
        if (running) return "syncing…";
        if (state is null) return "";
        return state.Kind switch
        {
            SyncKind.Synced => $"synced {ProjectHome.Ago(state.When, now)}{state.Text["synced".Length..]}",
            SyncKind.Off => "sync off",
            SyncKind.NoRemote when state.Reason.Length > 0 => $"not pushed: {state.Reason}",
            _ => state.Text,
        };
    }

    /// <summary>Open the project's Sync section.</summary>
    [RelayCommand]
    void Open() => Project?.OpenCommand.Execute(nameof(Section.Sync));

    public void Dispose()
    {
        _tick.Stop();
        Project = null;
    }
}
