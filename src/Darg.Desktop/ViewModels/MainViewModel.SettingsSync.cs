using Darg.Core;

namespace Darg.Desktop.ViewModels;

public partial class MainViewModel
{
    public SyncState? SettingsSyncState { get; private set; }
    public bool SettingsSyncRunning { get; private set; }

    public event Action? SettingsSyncChanged;

    IReadOnlySet<SyncedKind> PullSettingsFirst()
    {
        var instance = InstanceConfig.Folder(Services.Environment, Services.Files);
        Sync.Started += t => { if (t.Key == SettingsSync.Key) { SettingsSyncRunning = true; SettingsSyncChanged?.Invoke(); } };
        Sync.Ended += (t, r) => { if (t.Key == SettingsSync.Key) { SettingsSyncState = r.State; SettingsSyncChanged?.Invoke(); } };
        Sync.Stopped += t => { if (t.Key == SettingsSync.Key) { SettingsSyncRunning = false; SettingsSyncChanged?.Invoke(); } };
        Sync.Add(new AutoSync.Target(SettingsSync.Key, SyncedFolder.Path(instance), "main", () => (SettingsSync.Round(instance, Services.Hub, machine: Services.Machine, store: Services.Files), ""))
        {
            QuietFor = SettingsSync.Quiet,
            OpensItself = true,
        });
        if (!SettingsRepo.IsConnected(instance)) return new HashSet<SyncedKind>();
        var pulled = Sync.PullNow(SettingsSync.Key, SettingsSync.StartWait);
        return (pulled?.Pulled ?? []).Select(SyncedWatch.KindOf).OfType<SyncedKind>().Where(k => k != SyncedKind.LastOpen).ToHashSet();
    }

    void ApplyStartPull(IReadOnlySet<SyncedKind> kinds)
    {
        if (kinds.Count > 0) _ = ReadSynced(kinds);
    }

    public void SettingsConnected() => Sync.Poke(SettingsSync.Key, AutoSync.Trigger.Asked);
}
