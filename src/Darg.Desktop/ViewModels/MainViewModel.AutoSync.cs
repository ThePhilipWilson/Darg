using Avalonia.Threading;
using CommunityToolkit.Mvvm.ComponentModel;
using Darg.Core;

namespace Darg.Desktop.ViewModels;

/// <summary>Auto-sync (AUT-0004): each project's <c>.darg</c>, once it is on its own <c>darg</c> branch, synced by
/// <see cref="AutoSync"/> at open, on switching to it, on focus, on a timer and after changes, each round being
/// <see cref="DargSync.Round"/> (where the branch pushes, decided by <see cref="DargRemote"/> as each starts, and the
/// mass-delete guard); a project switched off in Setup never syncs.</summary>
public partial class MainViewModel
{
    /// <summary>The scheduler of sync rounds: one target per project, keyed by its id.</summary>
    public AutoSync Sync { get; } = new();

    readonly Dictionary<string, ProjectViewModel> _synced = new(StringComparer.OrdinalIgnoreCase);

    /// <summary>The footer's sync line (AUT-0006): the project on screen's state, from the rounds' ends below.</summary>
    public SyncLineViewModel SyncStatus { get; }

    /// <summary>Each round's start and end land on its project, which the footer's line and the tab's conflict dot read.</summary>
    void FollowSync()
    {
        Sync.Started += t => { if (_synced.GetValueOrDefault(t.Key) is { } p) p.SyncRunning = true; };
        Sync.Ended += (t, r) => { if (_synced.GetValueOrDefault(t.Key) is { } p) p.NoteSync(r); };
        Sync.Stopped += t => { if (_synced.GetValueOrDefault(t.Key) is { } p) p.SyncRunning = false; };
    }

    /// <summary>Register the projects open now (after start and after Setup is saved): a new or rebuilt project gets a target,
    /// one gone loses its own, one kept as it was keeps its target and what it knows of its last round.</summary>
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
            // read as each round starts, so the switch in Setup takes effect without reopening the project; off asks no one
            // where the branch would go
            if (!config.Syncs) return (SyncRound.Run(new SyncRequest(folder, machine, Services.Hub, DargRemote.Branch) { On = false }), "");
            // WOR-0343: a round asked for (closing, a settled conflict) commits agents' conversations too; the rest hold back
            // those written in the last few minutes, so each turn doesn't push a fresh copy of the whole conversation
            var done = DargSync.Round(Files, Services.Hub, repo, machine, config.GitHub, holdConversations: !whole);
            return (done.Round, done.Note);
        }, () => SaveTyped(p, folder));
    }

    /// <summary>Before a round: what's typed in the open card or note and not saved yet goes into its file, so a pull never
    /// lands under it (a change on both machines is then kept both ways, as any conflict is). The panel stays open.</summary>
    static void SaveTyped(ProjectViewModel p, string folder)
    {
        if (!p.Config.Syncs) return;
        p.Board?.Root.Editor?.SaveTyped(folder);
        p.Notes?.Editor?.SaveTyped(folder);
    }

    /// <summary>A card renumbered before a pull merged (MER-0007), by any round: the project's agents on it take the new id
    /// (a live one is told, as the plan's second Question settles), a decision waiting on the phone answers the new id, and
    /// the status line says which card and what it is now.</summary>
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

    /// <summary>The project whose <c>.darg</c> a renumber was in (WOR-0390): the one with a repo of <paramref name="scope"/>'s,
    /// told from the configs in memory. Not through <see cref="ProjectData.Root"/>, which reads instance.json (and DARG_HOME)
    /// again whenever its write time moved: a read that failed (the file held a moment) made that the legacy folder, nothing
    /// matched, and the agents on the card never took the new id.</summary>
    public static ProjectViewModel? RenumberedProject(IEnumerable<ProjectViewModel> projects, RenumberScope scope)
    {
        static string Full(string path) => Path.TrimEndingDirectorySeparator(Path.GetFullPath(path));
        var darg = Full(scope.Darg);
        var repos = scope.Repos.Where(r => !string.IsNullOrWhiteSpace(r)).Select(Full).ToHashSet(StringComparer.OrdinalIgnoreCase);
        repos.Add(Full(Path.GetDirectoryName(darg) ?? darg)); // .darg sits at the top of the project's repo
        return projects.FirstOrDefault(x => x.Config.Repos.Any(r => !string.IsNullOrWhiteSpace(r) && repos.Contains(Full(r))));
    }

    /// <summary>What an agent on a renumbered card is told.</summary>
    public static string RenumberMessage(CardRenumbered r) =>
        $"Darg: your card {r.From} is now {r.To}: the other machine made a card {r.From} too, so this machine's was renumbered before the sync merged. " +
        $"Use {r.To} from now on, for its report, QA notes and anything else that names it" +
        (r.File.Length > 0 ? $"; its file is now {r.File.Replace('\\', '/')}" : "") +
        (r.BranchRenamed is { } b ? $"; its branch is now {b} (renamed from {r.From.ToLowerInvariant()}, which was never pushed)" : "") +
        (r.BranchKept is { } k ? $"; it keeps its branch {k}, which was already pushed, and its card now names it" : "") + ".";

    /// <summary>The window got focus: a round for the project on screen and one for the settings repo (PER-0009), each
    /// unless one ended within the minute.</summary>
    void SyncOnFocus()
    {
        Sync.Poke(Selected?.Config.Id, AutoSync.Trigger.Focus);
        Sync.Poke(SettingsSync.Key, AutoSync.Trigger.Focus);
    }

    /// <summary>A project switched to: a round for it (unless one ended within the minute).</summary>
    void SyncOnSwitch(ProjectViewModel? to) => Sync?.Poke(to?.Config.Id, AutoSync.Trigger.Switch);

    /// <summary>"Pushing…" while closing, or ⟳ Restart or Update, waits on the push (AUT-0005); null otherwise.</summary>
    [ObservableProperty] public partial string? Pushing { get; set; }

    /// <summary>Whether closing should wait on <see cref="PushBeforeClosing"/>: some project's <c>.darg</c> is on its branch.</summary>
    public bool PushesOnClose => Sync.MayPushOnClose();

    /// <summary>Closing, or ⟳ Restart or Update (the close Question: commit at once, wait up to 10 seconds for the push with
    /// "Pushing…" showing, then close anyway): a round for every synced project with something to go. What didn't go is
    /// committed, and counted to push when this machine next opens.</summary>
    public async Task PushBeforeClosing()
    {
        if (!Sync.MayPushOnClose()) return;
        Pushing = $"Pushing… Darg closes in {Sync.Times.CloseWait.TotalSeconds:0} s at most.";
        try { await Sync.PushBeforeClosing(); }
        finally { Pushing = null; }
    }

    /// <summary>At start, once the window is up: a round for every project, staggered.</summary>
    void StartSync()
    {
        FollowSync();
        SyncProjects();
        Ui.Post(Sync.Open, UiPriority.Background);
    }
}
