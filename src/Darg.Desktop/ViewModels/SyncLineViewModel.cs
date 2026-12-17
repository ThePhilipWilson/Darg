using System.ComponentModel;
using Avalonia.Threading;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using Darg.Core;

namespace Darg.Desktop.ViewModels;

public sealed partial class SyncLineViewModel : ObservableObject, IDisposable
{
    readonly IUiTimer _tick;
    readonly TimeProvider _clock;
    ProjectViewModel? _project;

    public DateTimeOffset Now() => _clock.GetLocalNow();

    public SyncLineViewModel(TimeProvider? clock = null, IUiTimers? timers = null)
    {
        _clock = clock ?? TimeProvider.System;
        _tick = (timers ?? UiTimers.Real).Create(TimeSpan.FromSeconds(20), Changed);
    }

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

    public void Changed()
    {
        OnPropertyChanged(nameof(Text));
        OnPropertyChanged(nameof(Shows));
        OnPropertyChanged(nameof(IsWarn));
        OnPropertyChanged(nameof(Tip));
        var ticking = Project is { SyncRunning: false, LastSync.Kind: SyncKind.Synced };
        if (ticking && !_tick.IsEnabled) _tick.Start();
        else if (!ticking && _tick.IsEnabled) _tick.Stop();
    }

    public string Text => Words(Project?.LastSync, Project?.SyncRunning == true, Now());

    public bool Shows => Text.Length > 0;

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

    [RelayCommand]
    void Open() => Project?.OpenCommand.Execute(nameof(Section.Sync));

    public void Dispose()
    {
        _tick.Stop();
        Project = null;
    }
}
