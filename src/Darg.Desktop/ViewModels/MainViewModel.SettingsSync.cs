using Darg.Core;

namespace Darg.Desktop.ViewModels;

/// <summary>The settings repo kept synced (PER-0009): once connected (PER-0008), <c>synced/</c> is one more Auto-sync target
/// (<see cref="SettingsSync.Key"/>), so it is pulled as Darg opens (before the last project is picked, waiting up to
/// <see cref="SettingsSync.StartWait"/>), when the window gets focus and on the timer, committed and pushed
/// <see cref="SettingsSync.Quiet"/> after changes stop, and pushed on close with the projects. What a pull brings is applied
/// by PER-0007's watcher; Settings' Sync part says how the last round went.</summary>
public partial class MainViewModel
{
    /// <summary>How the settings repo's last round ended here (null before one has), and whether one runs now.</summary>
    public SyncState? SettingsSyncState { get; private set; }
    public bool SettingsSyncRunning { get; private set; }

    /// <summary>Raised on the UI thread when a settings round starts or ends: Settings' Sync part says it again.</summary>
    public event Action? SettingsSyncChanged;

    /// <summary>In the constructor, before the last project is picked: register the settings repo with Auto-sync and, when it
    /// is connected, pull. Answers what the pull changed, for <see cref="ApplyStartPull"/> once the watcher runs.</summary>
    IReadOnlySet<SyncedKind> PullSettingsFirst()
    {
        // the instance is read once, here: a round runs off the UI thread, and two copies in one process (the tests) each
        // keep their own
        var instance = InstanceConfig.Folder(env: Services.Environment);
        Sync.Started += t => { if (t.Key == SettingsSync.Key) { SettingsSyncRunning = true; SettingsSyncChanged?.Invoke(); } };
        Sync.Ended += (t, r) => { if (t.Key == SettingsSync.Key) { SettingsSyncState = r.State; SettingsSyncChanged?.Invoke(); } };
        Sync.Stopped += t => { if (t.Key == SettingsSync.Key) { SettingsSyncRunning = false; SettingsSyncChanged?.Invoke(); } };
        Sync.Add(new AutoSync.Target(SettingsSync.Key, SyncedFolder.Path(instance), "main", () => (SettingsSync.Round(instance, Services.Hub, machine: Services.Machine), ""))
        {
            QuietFor = SettingsSync.Quiet,
            OpensItself = true, // pulled just below when connected; else nothing to pull, and no project waits its turn behind it
        });
        if (!SettingsRepo.IsConnected(instance)) return new HashSet<SyncedKind>();
        var pulled = Sync.PullNow(SettingsSync.Key, SettingsSync.StartWait);
        return (pulled?.Pulled ?? []).Select(SyncedWatch.KindOf).OfType<SyncedKind>().Where(k => k != SyncedKind.LastOpen).ToHashSet();
    }

    /// <summary>The start's pull landed before the watcher on <c>synced/</c> began: what it changed (a theme, say) is applied
    /// as a later pull's would be.</summary>
    void ApplyStartPull(IReadOnlySet<SyncedKind> kinds)
    {
        if (kinds.Count > 0) _ = ReadSynced(kinds);
    }

    /// <summary>Settings connected the repo: a round now, which also starts watching the folder.</summary>
    public void SettingsConnected() => Sync.Poke(SettingsSync.Key, AutoSync.Trigger.Asked);
}
