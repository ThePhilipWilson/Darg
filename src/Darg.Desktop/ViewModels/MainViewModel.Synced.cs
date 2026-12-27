using Avalonia.Threading;
using Darg.Core;

namespace Darg.Desktop.ViewModels;

public partial class MainViewModel
{
    SyncedWatch? _syncedWatch;
    bool _optimiseFromDisk;
    int _optimiseSaves;

    public event Action? SyncedProjectsChanged;

    public string SyncedApplied { get; private set; } = "";

    void WatchSynced() { _syncedWatch?.Dispose(); _syncedWatch = new SyncedWatch(SyncedFolder.Path(instanceFolder: Services.InstanceFolder), kinds => _ = ReadSynced(kinds), _files, Services.Files, Services.Clock); }

    async Task ReadSynced(IReadOnlySet<SyncedKind> kinds)
    {
        try
        {
            var savesBefore = Volatile.Read(ref _optimiseSaves);
            var settings = kinds.Contains(SyncedKind.Settings) ? AppSettings.Load(instanceFolder: Services.InstanceFolder, files: Services.Files) : null;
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
        if (_syncedWatch is null) return;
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
            Setup?.RefreshOtherMachine();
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
