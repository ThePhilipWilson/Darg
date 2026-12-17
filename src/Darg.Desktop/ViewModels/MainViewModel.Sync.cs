using System.Text.Json.Nodes;
using Avalonia.Threading;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using Darg.Core;
using SyncNowCore = Darg.Core.Sync.SyncNow;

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

    public const string SyncUsage =
        "a project's .darg sync as it stands (AUT-0008): {project}. Answers on (Setup's Sync .darg tick), branch (whether .darg is on its darg branch yet), " +
        "running, state (the last round's: kind synced|syncing|to-push|offline|cant-push|conflict|no-remote|off, text as the footer says it, when, ahead: commits " +
        "not pushed, conflicts, reason), conflicts (each file both machines changed: path in .darg, when, kind edited|mine-deleted|theirs-deleted, theirs and " +
        "mine: the machine that wrote each side, mineFiles: this machine's version beside it), last (this machine's last 50 rounds, as the Sync panel lists " +
        "them, newest first: when, kind, text, reason, in: files pulled by kind, out: what it committed, pushed, met: conflicts met, times: alike rounds folded " +
        "into one, line) and text (a line to say). Use it to explain why something from the other machine isn't showing.";

    public const string SyncKeepUsage =
        "settle a sync conflict (AUT-0008): {project, path, keep: theirs|mine|done}. path is the conflict's path as sync lists it (in .darg, e.g. " +
        "tasks/Main/items/WOR-0201 - Title.md). theirs keeps the version pulled from the other machine (the one in the file now), mine the one this machine " +
        "had (its .mine copy), done the file as it is after a hand edit. Deletes the .mine copies, takes the conflict off sync/conflicts.json and starts a " +
        "round so the other machine gets it. Only when Philip has said which to keep.";

    void RegisterSyncApi(DargApi api)
    {
        api.Add("sync-now", SyncNowUsage, a => Ui.InvokeAsync(async () =>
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
        api.Add("sync", SyncUsage, SyncApiState);
        api.Add("sync-keep", SyncKeepUsage, SyncKeep);
    }

    /// <summary>The API's <c>sync</c>: the project's sync settings, the last round's state (<see cref="ProjectViewModel.LastSync"/>,
    /// which auto rounds and Sync now both set; after a restart, the newest round in <see cref="SyncHistory"/>), the conflicts
    /// read from <c>conflicts.json</c> now (so one settled since shows gone), and the last syncs the Sync panel lists.</summary>
    async Task<string> SyncApiState(ApiArgs a)
    {
        var (p, seen, running) = await Ui.InvokeAsync(() =>
        {
            var p = FindProject(a);
            return (p, p.LastSync, (Sync[p.Config.Id]?.Syncing ?? false) || Syncing);
        });
        var config = p.Config;
        return await Task.Run(() =>
        {
            var instance = InstanceConfig.Folder(env: Services.Environment);
            var folder = ProjectData.Root(config.Id, instance);
            var onBranch = DiskProjectData.IsSynced(folder);
            var last = SyncHistory.Read(config.Id, instance);
            var state = seen ?? (last.FirstOrDefault() is { } e ? new SyncState(e.Kind, e.When, 0, e.Met, e.Reason) : null);
            if (!config.Syncs) state = SyncState.Off("sync is switched off for this project in Setup");
            else if (!onBranch) state = SyncState.Off($"{config.Name}'s .darg isn't on its darg branch yet; its first sync (sync-now with confirm: true, only when Philip asks) puts it there");
            var conflicts = onBranch ? SyncConflicts.List(folder) : [];

            string text;
            if (state is null) text = $"{config.Name}: no sync round has run on this machine yet.";
            else
            {
                text = $"{config.Name}: {state.Text}";
                if (state.Kind != SyncKind.Off) text += $", as of {state.When.LocalDateTime:yyyy-MM-dd HH:mm}";
                if (state.Kind != SyncKind.CantPush && state.Reason.Length > 0) text += $" ({state.Reason})";
                text += ".";
            }
            if (running) text += " A round is running now.";
            if (conflicts.Count > 0)
                text += $" {(conflicts.Count == 1 ? "1 file both machines changed waits" : $"{conflicts.Count} files both machines changed wait")} to be settled: " +
                        string.Join(", ", conflicts.Select(c => c.Path)) + ".";

            return Json(new JsonObject
            {
                ["project"] = config.Id,
                ["name"] = config.Name,
                ["folder"] = folder,
                ["on"] = config.Syncs,
                ["branch"] = onBranch,
                ["running"] = running,
                ["state"] = state is null ? null : StateJson(state),
                ["conflicts"] = new JsonArray(conflicts.Select(c => (JsonNode?)c.ToJson()).ToArray()),
                ["last"] = new JsonArray(last.Select(e =>
                {
                    var o = e.ToJson();
                    o["kind"] = KindName(e.Kind);
                    o["line"] = e.Line;
                    return (JsonNode?)o;
                }).ToArray()),
                ["text"] = text,
            });
        });
    }

    static JsonObject StateJson(SyncState s) => new()
    {
        ["kind"] = KindName(s.Kind),
        ["text"] = s.Text,
        ["when"] = s.When.ToString("o", System.Globalization.CultureInfo.InvariantCulture),
        ["ahead"] = s.Ahead,
        ["conflicts"] = s.Conflicts,
        ["reason"] = s.Reason,
        ["restored"] = s.Restored,
    };

    /// <summary>A state's kind as the API says it: synced, syncing, to-push, offline, cant-push, conflict, no-remote, off.</summary>
    internal static string KindName(SyncKind k) => k switch
    {
        SyncKind.ToPush => "to-push",
        SyncKind.CantPush => "cant-push",
        SyncKind.NoRemote => "no-remote",
        _ => k.ToString().ToLowerInvariant(),
    };

    /// <summary>The API's <c>sync-keep</c>: settle one conflict (<see cref="SyncConflicts.Settle"/>), then a round, so the
    /// other machine gets the settled file and the record without it.</summary>
    async Task<string> SyncKeep(ApiArgs a)
    {
        var p = await Ui.InvokeAsync(() => FindProject(a));
        var config = p.Config;
        var raw = a.Need("path");
        var keepArg = a.Need("keep").Trim();
        var keep = keepArg.ToLowerInvariant() switch
        {
            "theirs" => Darg.Core.Sync.SyncKeep.Theirs,
            "mine" => Darg.Core.Sync.SyncKeep.Mine,
            "done" => Darg.Core.Sync.SyncKeep.Done,
            _ => throw new ApiError($"keep is theirs, mine or done, not \"{keepArg}\"."),
        };
        var line = await Task.Run(() =>
        {
            var folder = ProjectData.Root(config.Id, instanceFolder: Services.InstanceFolder);
            var rows = DiskProjectData.IsSynced(folder) ? SyncConflicts.List(folder) : [];
            var listed = rows.Count == 0 ? $"{config.Name} has no sync conflicts." : $"Its conflicts: {string.Join(", ", rows.Select(r => r.Path))}.";
            string path;
            try
            {
                // a full path inside .darg is taken too, as is either slash
                var given = Path.IsPathRooted(raw) && AutoSync.Inside(raw, folder) ? Path.GetRelativePath(folder, raw) : raw;
                path = SyncConflicts.Normal(given);
            }
            catch (ArgumentException) { throw new ApiError($"\"{raw}\" isn't a path inside {config.Name}'s .darg. {listed}"); }
            if (rows.FirstOrDefault(r => r.Path.Equals(path, StringComparison.OrdinalIgnoreCase)) is not { } row)
                throw new ApiError($"No sync conflict recorded for \"{path}\" in {config.Name}. {listed}");
            try { SyncConflicts.Settle(folder, row.Path, keep); }
            catch (InvalidOperationException e) { throw new ApiError(e.Message); }
            var did = (row.Kind, keep) switch
            {
                (ConflictKind.TheirsDeleted, Darg.Core.Sync.SyncKeep.Theirs) => $"Deleted {row.Path}, as {Side(row.Theirs, "the other machine")} had",
                (ConflictKind.MineDeleted, Darg.Core.Sync.SyncKeep.Mine) => $"Deleted {row.Path}, as {Side(row.Mine, "this machine")} had",
                (_, Darg.Core.Sync.SyncKeep.Theirs) => $"Kept the version of {row.Path} from {Side(row.Theirs, "the other machine")}",
                (_, Darg.Core.Sync.SyncKeep.Mine) => $"Kept the version of {row.Path} from {Side(row.Mine, "this machine")}",
                _ => $"Kept {row.Path} as it is now",
            };
            return $"{did}, and took the conflict off the record.";
        });
        if (!config.Syncs) return line + $" Sync is switched off for {config.Name}, so the other machine gets it once it is on again.";
        await Ui.InvokeAsync(() => Sync.Poke(config.Id, AutoSync.Trigger.Asked));
        return line + " A round is syncing it.";

        static string Side(MachineMark? m, string otherwise) => m is null ? otherwise : m.Name.Length > 0 ? m.Name : m.Id;
    }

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
            var instance = InstanceConfig.Folder(env: Services.Environment);
            var config = p.Config;
            var machine = Machines.This(env: Services.Environment, instanceFolder: Services.InstanceFolder);
            var plan = await Task.Run(() => SyncNowCore.Plan(instance, Services.Hub, config));
            if (plan.Ready)
            {
                // the footer's sync line (AUT-0006) says this round as it says auto-sync's
                p.SyncRunning = true;
                try
                {
                    var done = await Task.Run(() => DargSync.Round(Files, Services.Hub, plan.Repo!, machine, config.GitHub));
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
            try { line = (await Task.Run(() => SyncNowCore.First(Files, Services.Hub, instance, Services.Home, config, plan.Repo!, machine))).Line; }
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
        var config = InstanceConfig.Load(folder: Services.InstanceFolder);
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
