using Avalonia.Threading;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using Darg.Core;
using SyncNowCore = Darg.Core.SyncNow;

namespace Darg.Desktop.ViewModels;

/// <summary>Sync now (DAR-0006; plan docs/design/darg-on-its-own-branch.md, "Sync now"): the footer's button and the API's
/// <c>sync-now</c> run a round for a project whose <c>.darg</c> is on its <c>darg</c> branch (<see cref="SyncNowCore"/>).
/// On a project without the branch the button first shows the first sync's confirm inline (what it makes, moves and
/// pushes), and the API wants <c>confirm: true</c>; yes closes the project (so its views let go of their <c>.darg</c>
/// watchers, which stop the folder's rename) and Fettle's chats watchers, attaches it with its vault boards and notes, runs
/// a round, and opens the project again from instance.json as the move left it. One sync at a time, for any project.</summary>
public partial class MainViewModel
{
    public const string SyncNowUsage =
        "sync a project's .darg with its darg branch now, as the footer's Sync now button does (DAR-0006): {project, confirm?}. Answers the result line " +
        "(its state, files pulled, pushed, or why nothing was pushed). A project whose .darg isn't on its branch yet needs confirm: true for its first sync, " +
        "which moves .darg (and boards and notes kept outside the repo) onto the branch, may make a private <repo>-darg repo on GitHub, and pushes; " +
        "without it the answer is an error saying what it would do. Refused while another sync runs, and a first sync while the project's agents are at work. Only when Philip asks.";

    void RegisterSyncApi(DargApi api) =>
        api.Add("sync-now", SyncNowUsage, a => Dispatcher.UIThread.InvokeAsync(async () =>
        {
            var p = FindProject(a);
            var (kind, text) = await RunSync(p, a.Get("confirm") is { } c && (c.Equals("true", StringComparison.OrdinalIgnoreCase) || c is "1" or "yes"));
            return kind switch
            {
                SyncOutcome.Done => text,
                SyncOutcome.NeedsConfirm => throw new ApiError(text + " Nothing was done; send confirm: true to go ahead."),
                _ => throw new ApiError(text),
            };
        }));

    enum SyncOutcome { Done, NeedsConfirm, Refused }

    /// <summary>A sync is running (for any project): Sync now is disabled and says so.</summary>
    [ObservableProperty, NotifyCanExecuteChangedFor(nameof(SyncNowCommand))]
    public partial bool Syncing { get; set; }

    partial void OnSyncingChanged(bool value) => OnPropertyChanged(nameof(SyncButtonText));

    public string SyncButtonText => Syncing ? "Syncing…" : "Sync now";

    /// <summary>The first sync's confirm, shown beside the button while set (for <see cref="_confirmFor"/>).</summary>
    [ObservableProperty] public partial string? SyncConfirm { get; set; }
    string? _confirmFor;

    /// <summary>Each project's last Sync now line, shown under the status line while that project is on screen.</summary>
    readonly Dictionary<string, string> _syncLines = new(StringComparer.OrdinalIgnoreCase);

    public string SyncLine => Selected is { } p && _syncLines.TryGetValue(p.Config.Id, out var line) ? line : "";

    bool CanSyncNow() => !Syncing;

    [RelayCommand(CanExecute = nameof(CanSyncNow))]
    async Task SyncNow()
    {
        if (Selected is { } p) await SyncNowFor(p);
    }

    /// <summary>Sync now for one project (the footer's button for the one on screen, and the Sync panel's): a project without
    /// its branch gets the first sync's confirm beside the footer's button.</summary>
    async Task SyncNowFor(ProjectViewModel p)
    {
        SyncConfirm = null;
        var (kind, text) = await RunSync(p, confirm: false);
        if (kind == SyncOutcome.NeedsConfirm) { _confirmFor = p.Config.Id; SyncConfirm = text; }
    }

    [RelayCommand]
    async Task ConfirmSync()
    {
        var p = Projects.FirstOrDefault(x => string.Equals(x.Config.Id, _confirmFor, StringComparison.OrdinalIgnoreCase));
        SyncConfirm = null;
        _confirmFor = null;
        if (p is not null) await RunSync(p, confirm: true);
    }

    [RelayCommand]
    void CancelSync() { SyncConfirm = null; _confirmFor = null; }

    /// <summary>Sync now for <paramref name="p"/>: a round, the first sync's confirm, the first sync itself (with
    /// <paramref name="confirm"/>), or why not. What it did goes in the project's sync line.</summary>
    async Task<(SyncOutcome, string)> RunSync(ProjectViewModel p, bool confirm)
    {
        if (Syncing) return (SyncOutcome.Refused, "A sync is running already; try again when it ends.");
        Syncing = true;
        var id = p.Config.Id;
        try
        {
            var instance = InstanceConfig.Folder();
            var config = p.Config;
            var machine = Machines.This();
            var plan = await Task.Run(() => SyncNowCore.Plan(instance, config));
            if (plan.Ready)
            {
                // the footer's sync line (AUT-0006) says this round as it says auto-sync's
                p.SyncRunning = true;
                try
                {
                    var done = await Task.Run(() => DargSync.Round(plan.Repo!, config.GitHub, machine: machine));
                    p.NoteSync(AutoSync.WithNote(done.Round, done.Note));
                    return Said(SyncOutcome.Done, SyncNowCore.Line(config.Name, done));
                }
                finally { p.SyncRunning = Sync[p.Config.Id] is { Syncing: true }; } // an auto round may have started meanwhile
            }
            if (!plan.FirstSync) return Said(SyncOutcome.Refused, plan.Text);
            if (!confirm) return (SyncOutcome.NeedsConfirm, plan.Text);
            if (p.Agents?.LeavingAgents() is { Count: > 0 } live)
                return Said(SyncOutcome.Refused,
                    $"{p.Name}'s first sync closes it for the move, and {(live.Count == 1 ? "an agent is" : $"{live.Count} agents are")} at work on it " +
                    $"({string.Join(", ", live.Select(a => a.Name))}). Wait for {(live.Count == 1 ? "it" : "them")} to finish, then press Sync now again.");

            // let go of every watcher in .darg (and the vault's boards and notes): a watcher inside a folder stops its rename
            _syncLines[id] = $"Moving {p.Name}'s .darg onto its darg branch…";
            OnPropertyChanged(nameof(SyncLine));
            p.Close();
            Mascot?.LetGoOfChats();
            await Task.Run(() => AgentStore.Flush());
            string line;
            try { line = (await Task.Run(() => SyncNowCore.First(instance, config, plan.Repo!, machine))).Line; }
            finally { Reopen(p); }
            return Said(SyncOutcome.Done, line);
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException or InvalidOperationException)
        {
            return Said(SyncOutcome.Refused, $"Sync now for {p.Name} stopped: {e.Message}");
        }
        finally { Syncing = false; }

        (SyncOutcome, string) Said(SyncOutcome kind, string text)
        {
            _syncLines[id] = text;
            OnPropertyChanged(nameof(SyncLine));
            return (kind, text);
        }
    }

    /// <summary>A project closed for its first sync, opened again from instance.json as the move left it (its boards and
    /// notes may now be in .darg), in the same place among the tabs, and Fettle watching the chats folders again.</summary>
    void Reopen(ProjectViewModel old)
    {
        var config = InstanceConfig.Load();
        var c = config.Projects.FirstOrDefault(x => string.Equals(x.Id, old.Config.Id, StringComparison.OrdinalIgnoreCase)) ?? old.Config;
        var vm = Make(c, old.Consoles);
        vm.Section = old.Section; // back where the person was, not on Home
        var at = Projects.IndexOf(old);
        var wasSelected = Selected == old;
        if (at >= 0) Projects[at] = vm; else Projects.Add(vm);
        if (wasSelected) Selected = vm;
        foreach (var p in Projects) p.IsActive = p == Selected;
        if (Mascot is not null) Mascot.Projects = config.Projects;
        SyncProjects(); // Auto-sync (AUT-0004) takes the reopened project, its .darg now on the branch
    }
}
