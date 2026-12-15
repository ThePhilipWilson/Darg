using Avalonia.Threading;
using Darg.Core;

namespace Darg.Desktop.ViewModels;

/// <summary>Settings that change in <c>synced/</c> while Darg is open (PER-0007; a pull from the settings repo, another
/// machine's change): <see cref="SyncedWatch"/> says which kinds changed once the folder is still, the files are read off the
/// UI thread and each is applied by the part that shows it. The theme through <see cref="ThemeManager"/>, Optimise tokens
/// through <see cref="TokenSaver"/> (running agents take it from their next turn, as the toggle does), idle close, every
/// project's Flows list read again, phone notifications restarted on the new topic, and <see cref="SyncedProjectsChanged"/>
/// for Setup's list of projects on the other machine. Profiles need nothing: they are read as each agent starts.
/// <c>last-open.json</c> is never applied while running. What already matches what shows (Darg's own saves coming back
/// through the watcher) does nothing.</summary>
public partial class MainViewModel
{
    SyncedWatch? _syncedWatch;
    bool _optimiseFromDisk;
    int _optimiseSaves; // counts the toggle's own saves: a read of settings.json begun before one is stale for Optimise tokens (WOR-0426)

    /// <summary>Raised on the UI thread when <c>synced/projects.json</c> changed (PER-0003's list): Setup's "On your other
    /// machine" reads it again.</summary>
    public event Action? SyncedProjectsChanged;

    /// <summary>What the last synced change applied, in a line; empty before any.</summary>
    public string SyncedApplied { get; private set; } = "";

    void WatchSynced() { _syncedWatch?.Dispose(); _syncedWatch = new SyncedWatch(SyncedFolder.Path(instanceFolder: Services.InstanceFolder), kinds => _ = ReadSynced(kinds), _files); }

    /// <summary>On a pool thread: reads what changed, then applies it on the UI thread.</summary>
    async Task ReadSynced(IReadOnlySet<SyncedKind> kinds)
    {
        try
        {
            var savesBefore = Volatile.Read(ref _optimiseSaves);
            var settings = kinds.Contains(SyncedKind.Settings) ? AppSettings.Load(instanceFolder: Services.InstanceFolder) : null;
            var push = kinds.Contains(SyncedKind.Ntfy) ? new PushRead(NtfySettings.Load(Files, instanceFolder: Services.InstanceFolder)) : null;
            Dictionary<AgentsViewModel, List<Flow>>? flows = null;
            if (kinds.Contains(SyncedKind.Flows))
            {
                var lists = await Ui.InvokeAsync(() => Projects.Select(p => p.Agents).OfType<AgentsViewModel>()
                    .Select(a => (a, a.FlowProject)).ToList());
                flows = await Task.Run(() => lists.ToDictionary(l => l.a, l =>
                {
                    try { return FlowStore.ForProject(l.FlowProject, Files, Services.InstanceFolder); } catch (Exception) { return new List<Flow>(); }
                }));
            }
            var projects = kinds.Contains(SyncedKind.Projects);
            if (settings is null && push is null && flows is null && !projects) return;
            Ui.Post(() => ApplySynced(settings, push, flows, projects, savesBefore));
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException or InvalidOperationException or TaskCanceledException) { }
    }

    sealed record PushRead(PushConfig? Config);

    void ApplySynced(AppSettings? settings, PushRead? push, Dictionary<AgentsViewModel, List<Flow>>? flows, bool projects, int savesBefore = -1)
    {
        if (_syncedWatch is null) return; // closed meanwhile
        var did = new List<string>();
        if (settings is not null)
        {
            var theme = Themes.Get(settings.Theme);
            if (theme != ThemeManager.Current)
            {
                ThemeManager.Apply(theme);
                OnPropertyChanged(nameof(Mark));
                SettingsPage?.Refresh();
                did.Add($"theme {theme.Name}");
            }
            var idleWas = IdleClose.Limit;
            IdleClose.Load(settings);
            if (IdleClose.Limit != idleWas)
            {
                IdleLimitChanged();
                SettingsPage?.IdleFromDisk();
                did.Add($"idle close {IdleClose.Words(IdleClose.Minutes)}");
            }
            var memWas = MemoryCharge.HoldAbovePercent;
            MemoryCharge.Load(settings);
            if (MemoryCharge.HoldAbovePercent != memWas)
            {
                MemoryHoldChanged();
                SettingsPage?.MemoryFromDisk();
                did.Add($"memory hold {MemoryCharge.HoldAbovePercent}%");
            }
            var capWas = AgentCap.InstanceMax;
            AgentCap.LoadInstance(settings);
            if (AgentCap.InstanceMax != capWas)
            {
                MemoryHoldChanged();
                SettingsPage?.CapFromDisk();
                did.Add($"most agents at once {(AgentCap.InstanceMax > 0 ? AgentCap.InstanceMax : "no limit")}");
            }
            // a file read before the toggle (or the API) last saved holds the old value and would put it back; that save's own watcher event brings the current one
            if ((savesBefore < 0 || savesBefore == Volatile.Read(ref _optimiseSaves))
                && (settings.OptimiseTokens != TokenSaver.On || Usage.OptimiseTokens != settings.OptimiseTokens))
            {
                TokenSaver.Load(settings);
                _optimiseFromDisk = true;
                try { Usage.OptimiseTokens = settings.OptimiseTokens; }
                finally { _optimiseFromDisk = false; }
                SwitchAgentsToTokenSaver();
                did.Add($"Optimise tokens {(settings.OptimiseTokens ? "on" : "off")}");
            }
        }
        if (push is not null && !SamePush(push.Config, PushConfig))
        {
            StartPush(push.Config);
            SettingsPage?.PushFromDisk();
            did.Add(push.Config is { } c ? $"phone notifications to {c.Topic}" : "phone notifications off");
        }
        if (flows is not null)
        {
            foreach (var (agents, list) in flows) if (Projects.Any(p => p.Agents == agents)) agents.ShowFlows(list);
            did.Add("flows");
        }
        if (projects)
        {
            Setup?.RefreshOtherMachine(); // the open Setup page's "On your other machine" (a closed one reads it as it opens)
            SyncedProjectsChanged?.Invoke();
            did.Add("project list");
        }
        if (did.Count > 0) SyncedApplied = "From synced/: " + string.Join(", ", did) + ".";
    }

    static bool SamePush(PushConfig? a, PushConfig? b) =>
        a is null || b is null ? a is null && b is null
        : a.Base == b.Base && a.Topic.Trim() == b.Topic.Trim() && (a.Token ?? "") == (b.Token ?? "");

    void StopWatchingSynced()
    {
        _syncedWatch?.Dispose();
        _syncedWatch = null;
    }
}
