using CommunityToolkit.Mvvm.ComponentModel;
using Darg.Core;

namespace Darg.Desktop.ViewModels;

/// <summary>A project's sync as this machine last saw it (AUT-0006): the last round's state, whether one runs now, the tab's
/// conflict dot, and the Sync section the footer's line opens.</summary>
public partial class ProjectViewModel
{
    /// <summary>The state the last round on this machine ended in (auto-sync's or Sync now's); null before one has ended.</summary>
    [ObservableProperty, NotifyPropertyChangedFor(nameof(HasSyncConflict), nameof(SyncConflictTip), nameof(ShowsSyncRail))]
    public partial SyncState? LastSync { get; set; }

    /// <summary>A round for this project is under way.</summary>
    [ObservableProperty] public partial bool SyncRunning { get; set; }

    /// <summary>The last round left conflicts unsettled: the project's tab carries a <c>Warn</c> dot, and the rail a Sync button.</summary>
    public bool HasSyncConflict => LastSync is { Kind: SyncKind.Conflict };

    public string SyncConflictTip => LastSync is { Kind: SyncKind.Conflict, Conflicts: var n }
        ? $"{(n == 1 ? "1 sync conflict" : $"{n} sync conflicts")}: both versions are kept. The footer's sync line opens them."
        : "";

    /// <summary>The Sync section's rail button shows only while there is a conflict (Philip's answer, 2026-11-24), and while
    /// the section is open, so settling the last one doesn't pull the button from under the pointer.</summary>
    public bool ShowsSyncRail => HasSyncConflict || Section == Section.Sync;

    public bool OnSync => Section == Section.Sync;

    SyncViewModel? _syncPanel;

    /// <summary>The Sync section (AUT-0007): the state with Sync now, the conflicts side by side and settled there, and the
    /// last syncs on this machine.</summary>
    public SyncViewModel SyncPanel => _syncPanel ??= new SyncViewModel(this)
    {
        RoundNow = () => SyncRoundNow?.Invoke(),
        SyncNowAsked = () => SyncNowAsked?.Invoke() ?? Task.CompletedTask,
    };

    /// <summary>Set by the app: a round for this project now (the Sync panel, after settling a conflict).</summary>
    public Action? SyncRoundNow { get; set; }

    /// <summary>Set by the app: the footer's Sync now, for this project.</summary>
    public Func<Task>? SyncNowAsked { get; set; }

    /// <summary>A round for this project ended (auto-sync's or Sync now's): its state is the last, and it goes into the last
    /// syncs on this machine (<see cref="SyncHistory"/>, written off the UI thread; the panel reads them again once it is,
    /// if it is showing). A round that ended off isn't kept: nothing was tried.</summary>
    public void NoteSync(SyncResult result)
    {
        LastSync = result.State;
        if (result.State.Kind == SyncKind.Off) return;
        var id = Config.Id;
        var entry = SyncHistory.Of(result);
        Task.Run(() => SyncHistory.Add(id, entry, instanceFolder: Services.InstanceFolder)).ContinueWith(_ => Ui.Post(() =>
        {
            if (OnSync) SyncPanel.Reload();
        }), TaskScheduler.Default);
    }

    partial void OnLastSyncChanged(SyncState? value)
    {
        if (OnSync) SyncPanel.Reload();
    }
}
