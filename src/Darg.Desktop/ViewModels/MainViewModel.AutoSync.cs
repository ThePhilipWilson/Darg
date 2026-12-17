using Avalonia.Threading;
using CommunityToolkit.Mvvm.ComponentModel;
using Darg.Core;

namespace Darg.Desktop.ViewModels;

public partial class MainViewModel
{
    public AutoSync Sync { get; } = new();

    readonly Dictionary<string, ProjectViewModel> _synced = new(StringComparer.OrdinalIgnoreCase);

    public SyncLineViewModel SyncStatus { get; }

    void FollowSync()
    {
        Sync.Started += t => { if (_synced.GetValueOrDefault(t.Key) is { } p) p.SyncRunning = true; };
        Sync.Ended += (t, r) => { if (_synced.GetValueOrDefault(t.Key) is { } p) p.NoteSync(r); };
        Sync.Stopped += t => { if (_synced.GetValueOrDefault(t.Key) is { } p) p.SyncRunning = false; };
    }

    void SyncProjects()
    {
        foreach (var (id, vm) in _synced.ToList())
            if (!Projects.Contains(vm)) { Sync.Remove(id); _synced.Remove(id); }
        foreach (var p in Projects)
        {
            if (_synced.TryGetValue(p.Config.Id, out var had) && had == p) continue;
            _synced[p.Config.Id] = p;
            Sync.Add(SyncTarget(p));
        }
    }

    AutoSync.Target SyncTarget(ProjectViewModel p)
    {
        var config = p.Config;
        var folder = ProjectData.Root(config.Id, instanceFolder: Services.InstanceFolder);
        var repo = Path.GetDirectoryName(folder)!;
        var machine = Services.Machine;
        return new AutoSync.Target(config.Id, folder, DargRemote.Branch, whole =>
        {
            if (!config.Syncs) return (SyncRound.Run(new SyncRequest(folder, machine, Services.Hub, DargRemote.Branch) { On = false }), "");
            var done = DargSync.Round(Files, Services.Hub, repo, machine, config.GitHub, holdConversations: !whole);
            return (done.Round, done.Note);
        }, () => SaveTyped(p, folder));
    }

    static void SaveTyped(ProjectViewModel p, string folder)
    {
        if (!p.Config.Syncs) return;
        p.Board?.Root.Editor?.SaveTyped(folder);
        p.Notes?.Editor?.SaveTyped(folder);
    }

    void Renumbered(RenumberScope scope, CardRenumbered r)
    {
        if (RenumberedProject(Projects, scope) is not { } p) return;
        var message = RenumberMessage(r);
        foreach (var a in (p.Agents?.Agents ?? []).Where(a => string.Equals(a.CardId, r.From, StringComparison.OrdinalIgnoreCase)).ToList())
            a.RenumberCard(r, message);
        PushRenumbered(p, r);
        _syncLines[p.Config.Id] = $"{Services.Clock.GetLocalNow():HH:mm} {r.Text}.";
        OnPropertyChanged(nameof(SyncLine));
    }

    public static ProjectViewModel? RenumberedProject(IEnumerable<ProjectViewModel> projects, RenumberScope scope)
    {
        static string Full(string path) => Path.TrimEndingDirectorySeparator(Path.GetFullPath(path));
        var darg = Full(scope.Darg);
        var repos = scope.Repos.Where(r => !string.IsNullOrWhiteSpace(r)).Select(Full).ToHashSet(StringComparer.OrdinalIgnoreCase);
        repos.Add(Full(Path.GetDirectoryName(darg) ?? darg));
        return projects.FirstOrDefault(x => x.Config.Repos.Any(r => !string.IsNullOrWhiteSpace(r) && repos.Contains(Full(r))));
    }

    public static string RenumberMessage(CardRenumbered r) =>
        $"Darg: your card {r.From} is now {r.To}: the other machine made a card {r.From} too, so this machine's was renumbered before the sync merged. " +
        $"Use {r.To} from now on, for its report, QA notes and anything else that names it" +
        (r.File.Length > 0 ? $"; its file is now {r.File.Replace('\\', '/')}" : "") +
        (r.BranchRenamed is { } b ? $"; its branch is now {b} (renamed from {r.From.ToLowerInvariant()}, which was never pushed)" : "") +
        (r.BranchKept is { } k ? $"; it keeps its branch {k}, which was already pushed, and its card now names it" : "") + ".";

    void SyncOnFocus()
    {
        Sync.Poke(Selected?.Config.Id, AutoSync.Trigger.Focus);
        Sync.Poke(SettingsSync.Key, AutoSync.Trigger.Focus);
    }

    void SyncOnSwitch(ProjectViewModel? to) => Sync?.Poke(to?.Config.Id, AutoSync.Trigger.Switch);

    [ObservableProperty] public partial string? Pushing { get; set; }

    public bool PushesOnClose => Sync.MayPushOnClose();

    public async Task PushBeforeClosing()
    {
        if (!Sync.MayPushOnClose()) return;
        Pushing = $"Pushing… Darg closes in {Sync.Times.CloseWait.TotalSeconds:0} s at most.";
        try { await Sync.PushBeforeClosing(); }
        finally { Pushing = null; }
    }

    void StartSync()
    {
        FollowSync();
        SyncProjects();
        Ui.Post(Sync.Open, UiPriority.Background);
    }
}
