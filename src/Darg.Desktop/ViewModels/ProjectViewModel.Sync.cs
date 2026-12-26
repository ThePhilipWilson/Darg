using CommunityToolkit.Mvvm.ComponentModel;
using Darg.Core;

namespace Darg.Desktop.ViewModels;

public partial class ProjectViewModel
{
    [ObservableProperty, NotifyPropertyChangedFor(nameof(HasSyncConflict), nameof(SyncConflictTip), nameof(ShowsSyncRail))]
    public partial SyncState? LastSync { get; set; }

    [ObservableProperty] public partial bool SyncRunning { get; set; }

    public bool HasSyncConflict => LastSync is { Kind: SyncKind.Conflict };

    public string SyncConflictTip => LastSync is { Kind: SyncKind.Conflict, Conflicts: var n }
        ? $"{(n == 1 ? "1 sync conflict" : $"{n} sync conflicts")}: both versions are kept. The footer's sync line opens them."
        : "";

    public bool ShowsSyncRail => HasSyncConflict || Section == Section.Sync;

    public bool OnSync => Section == Section.Sync;

    SyncViewModel? _syncPanel;

    public SyncViewModel SyncPanel => _syncPanel ??= new SyncViewModel(this)
    {
        RoundNow = () => SyncRoundNow?.Invoke(),
        SyncNowAsked = () => SyncNowAsked?.Invoke() ?? Task.CompletedTask,
    };

    public Action? SyncRoundNow { get; set; }

    public Func<Task>? SyncNowAsked { get; set; }

    public void NoteSync(SyncResult result)
    {
        LastSync = result.State;
        if (result.State.Kind == SyncKind.Off) return;
        var id = Config.Id;
        var entry = SyncHistory.Of(result);
        Task.Run(() => SyncHistory.Add(Files, id, entry, instanceFolder: Services.InstanceFolder)).ContinueWith(_ => Ui.Post(() =>
        {
            if (OnSync) SyncPanel.Reload();
        }), TaskScheduler.Default);
    }

    partial void OnLastSyncChanged(SyncState? value)
    {
        if (OnSync) SyncPanel.Reload();
    }
}
