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

    /// <summary>The Sync section: the state and the conflicts kept (AUT-0007 adds both versions side by side and settling).</summary>
    public SyncViewModel SyncPanel => _syncPanel ??= new SyncViewModel(this);

    partial void OnLastSyncChanged(SyncState? value)
    {
        if (OnSync) SyncPanel.Reload();
    }
}
