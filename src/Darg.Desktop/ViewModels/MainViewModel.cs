using System.Globalization;
using System.Collections.ObjectModel;
using Avalonia.Media;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using Darg.Core;

namespace Darg.Desktop.ViewModels;

public partial class MainViewModel : ObservableObject, IDisposable
{
    public ObservableCollection<ProjectViewModel> Projects { get; } = [];

    IAgentLauncher? _agentLauncher;
    /// <summary>What starts every agent's claude, Fettle's too (WOR-0492); null: the real one. A test gives it a fake so agents
    /// run with no process. Set before an agent starts: one already started keeps the process it has.</summary>
    public IAgentLauncher? AgentLauncher
    {
        get => _agentLauncher;
        set
        {
            _agentLauncher = value;
            Mascot.Launcher = value;
            foreach (var p in Projects) GiveLauncher(p);
        }
    }

    void GiveLauncher(ProjectViewModel p)
    {
        if (p.Agents is { } a)
        {
            a.Launcher = _agentLauncher;
            // agents the project restored as it was made took the launcher it had then (WOR-0540): a cut-off one resumes on this
            foreach (var agent in a.Agents) agent.Launcher = _agentLauncher;
        }
        if (p.Board is { } b) b.Launcher = _agentLauncher;
        if (p.Notes is { } n) n.Launcher = _agentLauncher;
        if (p.Queues is { } q) q.Launcher = _agentLauncher;
        if (p.Consoles is { } c) c.Launcher = _agentLauncher;
    }
    /// <summary>The project on screen. A reference to one the list owns, never to dispose: it is set through SetProperty
    /// rather than as an observable property, so the disposal analyzers do not take each assignment for an owner replacing what it owned.</summary>
    public ProjectViewModel? Selected
    {
        get => _selected;
        set { if (SetProperty(ref _selected, value)) OnSelectedChanged(value); }
    }
    ProjectViewModel? _selected;
    public string InstanceFile { get; }
    /// <summary>The size in GB past which a project's agent worktrees are warned about (WOR-0275): instance.json's
    /// <c>worktreeWarnGb</c>, read as the app starts; 0: never.</summary>
    public double WorktreeWarnGb { get; set; }
    public bool Empty => Projects.Count == 0;
    public MascotViewModel Mascot { get; }
    static readonly IBrush FettleLightDefault = new SolidColorBrush(Color.Parse("#f5c56b"));
    static readonly IBrush FettleDarkDefault = new SolidColorBrush(Color.Parse("#d08a2e"));
    static readonly IBrush FettleShavingDefault = new SolidColorBrush(Color.Parse("#b8741f"));
    /// <summary>Fettle takes the colour of the project on screen.</summary>
    public Color FettleLight => (Selected?.LightBrush ?? FettleLightDefault) is SolidColorBrush b ? b.Color : Colors.Orange;
    public Color FettleDark => (Selected?.DarkBrush ?? FettleDarkDefault) is SolidColorBrush b ? b.Color : Colors.Orange;
    public IBrush FettleShaving => Selected?.ShavingBrush ?? FettleShavingDefault;
    public IBrush FettleEdge => Selected?.Brush ?? Brushes.Orange;
    const string MascotId = "~bench";
    bool _movedShown;

    // PER-0001: the settings that travel with the person (theme, Optimise tokens, profiles, shared flows) move into synced/
    // as an argument here, since a this(...) call's arguments run before the fields' initializers (Usage reads Optimise
    // tokens). The app moved them already as it started, before reading the theme; this takes that line for the footer.
    public MainViewModel(DesktopSeams seams) : this(MigrateSettings(seams), seams) { }

    /// <summary>The agents.log of an instance folder, as a function that holds the folder and nothing else: a lambda made
    /// in the constructor shares its closure with <c>this</c>, and the static hook then kept every closed window alive.</summary>
    static Func<string?> AgentsLogIn(string folder) => () => Path.Combine(folder, "agents.log");

    /// <summary>What the app reads of the process and the machine, handed to the views that need it (WOR-0498, WOR-0509).</summary>
    internal DesktopSeams Services { get; }

    /// <summary>Where this window's work goes back to the UI thread (WOR-0493); the board and project view models take it from here.</summary>
    public IUiThread Ui { get; }

    /// <summary>Opens a path or link the way the desktop does (the one every view model below here is given).</summary>
    public IShellOpen Shell { get; }
    /// <summary>The filesystem the board, note, plan, report and flow stores read and write (WOR-0511); the app's composition hands it in.</summary>
    public IFileStore Files { get; }
    public IProcessStarter Processes { get; }
    /// <summary>What the app reads of the process's environment (WOR-0498).</summary>
    public IEnvironment Env { get; }
    readonly IMachineReadings _readings;
    readonly IToasts _toasts;
    readonly Lazy<IReadOnlyList<ShellInfo>> _shells;
    IReadOnlyList<ShellInfo> DetectShells() => Shells.Detect(Processes);
    void WriteExit(string what) => ExitLog.Write(Services.InstanceFolder, what, Env);

    static string MigrateSettings(DesktopSeams services)
    {
        try { return SyncedFolder.TakeMigrated(services.InstanceFolder); }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException) { return ""; }
    }

    MainViewModel(string settingsMoved, DesktopSeams seams)
    {
        Services = seams; SyncStatus = new SyncLineViewModel(seams.Clock, seams.Timers);
        AgentTimings.LogFile = AgentsLogIn(seams.InstanceFolder); // this instance's, read on every line
        Usage = new UsageViewModel(seams);
        RemoteHost.Services = seams;
        ArtifactHost.Start(seams.InstanceFolder, seams.Files);
        Ui = seams.Ui;
        Files = seams.Files;
        Shell = seams.Shell; Processes = seams.Processes; _toasts = seams.Toasts;
        Env = seams.Environment; _readings = seams.Readings;
        _shells = new(DetectShells); // a method, not a lambda over seams: a closure here would be the target of every lambda below and Unhook couldn't tell them from this
        // first: each project's own settings out of instance.json into its .darg/project.json (PRO-0004), before Migrate's
        // save would split them without a word
        var settings = "";
        try { settings = ProjectData.MoveSettings(instanceFolder: Services.InstanceFolder); } catch (Exception e) when (e is IOException or UnauthorizedAccessException) { }
        // before anything opens a path: a project's working files move into .darg in its repo (WOR-0144)
        try { Moved = ProjectData.Migrate(instanceFolder: Services.InstanceFolder); } catch (Exception e) when (e is IOException or UnauthorizedAccessException) { }
        Moved = string.Join(" ", new[] { settings, Moved, settingsMoved }.Where(s => s.Length > 0));
        // WOR-0259: what the last run left running (a crash or close) becomes each project's "was running" list
        RunningAgents.Start(instanceFolder: Services.InstanceFolder);
        var config = InstanceConfig.Load(folder: Services.InstanceFolder);
        // PER-0003: a project another machine removed everywhere goes from here too, then the synced project list is
        // written from what this machine has (off the UI thread: it reads each repo's origin)
        try { if (SyncedProjects.DropRemoved(config, instanceFolder: Services.InstanceFolder) is { Length: > 0 } dropped) Moved = string.Join(" ", new[] { Moved, dropped }.Where(s => s.Length > 0)); }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException) { }
        SyncedProjects.WriteLater(config, Services.InstanceFolder, Services.Machine.Name);
        InstanceFile = InstanceConfig.FilePath(folder: Services.InstanceFolder);
        WorktreeWarnGb = config.WorktreeWarnGb ?? AgentWorktrees.DefaultWarnGb;
        foreach (var p in config.Projects) Projects.Add(Make(p, opening: true));
        Mascot = new MascotViewModel(config.Projects, Shell, Files, seams) { Context = Where };
        Mascot.Restore();
        Usage.OptimiseChanged = on => { if (!_optimiseFromDisk) SetOptimiseTokens(on); };
        Usage.Breakdown.OpenAgent = OpenSpender; // the bar's breakdown opens the agent or card a row names (WOR-0249)
        Usage.Breakdown.OpenCard = OpenCardLink;
        foreach (var p in Projects) if (p.Agents is { } a) a.Mascot = Mascot;
        Mascot.Notify += (agent, what, detail) =>
        {
            Log(MascotId, agent.Id, "Fettle", agent.Name, what, detail);
            if (NotificationEntry.Pings(what) && !(WindowActive && Mascot.Open))
            {
                _toasts.Show(MascotId, agent.Id, NotificationEntry.HeaderFor("Fettle", agent.Name, what), "Fettle", detail, NotificationEntry.Asks(what));
                PushTell(NotificationEntry.HeaderFor("Fettle", agent.Name, what), what, detail);
            }
        };
        Mascot.AsksSettled += agent => Settle(MascotId, agent.Id);
        _opened = n => Ui.Post(() => OpenAgent(n.ProjectId, n.AgentId, n.CardId));
        _toasts.Opened += _opened;
        // PER-0009: the settings repo pulled first (a few seconds at most), so the last place read next is the newest
        var startPull = PullSettingsFirst();
        OpenWhereLast(); // the project and section open last, on this machine or the other (PER-0005)
        if (ArtifactHost.Server is { } artifacts)
        {
            artifacts.Runs = new PluginRunner(Processes);
            _reply = r => Ui.Post(() => FromArtifact(r));
            artifacts.Reply += _reply;
            artifacts.ListAgents = () => Ui.InvokeAsync(() => ListAgents());
            artifacts.Refuse = r => Ui.InvokeAsync(() => RefuseArtifact(r));
            artifacts.CloseAgents = ids => Ui.InvokeAsync(() => CloseAgents(ids));
            artifacts.FindPlugin = FindPlugin;
            artifacts.Theme = () => ThemeManager.Current.Colours;
            RegisterApi(artifacts.Api);
            StartRemote(config, artifacts.Api);
        }
        _openArtifact = file => Ui.Post(() => OpenArtifact(file));
        ArtifactHost.OpenRequested += _openArtifact;
        Restart = new RestartViewModel(seams, BusyAgents, SaveAll, seams.Processes, ui: Ui)
        {
            PushFirst = PushBeforeClosing,
            NoteExit = WriteExit,
        };
        StartPush(NtfySettings.Load(Files, instanceFolder: Services.InstanceFolder)); // AND-0006: phone notifications, when the instance has a topic
        StartSync(); // AUT-0004: each project's .darg synced by itself
        WatchSynced(); // PER-0007: settings another machine changed show without a restart
        ApplyStartPull(startPull); // and what the start's pull brought, which landed before the watcher
        WatchSettings(); // PRO-0010: a project.json changed by a pull or an editor reloads its project
        _renumbered = (scope, r) => Ui.Post(() => Renumbered(scope, r));
        CardRenumber.Renumbered += _renumbered; // MER-0007: live agents and a waiting decision follow a renumbered card
        DevHooks();
    }

    readonly Action<RenumberScope, CardRenumbered> _renumbered;

    readonly Action<Notifier.Notification> _opened;
    readonly Action<string> _openArtifact;
    readonly Action<ArtifactReply>? _reply;

    /// <summary>The window has closed: let go of everything static that points back here (the notifier's and the
    /// artifact server's events, the API's commands, the phone notification stream), so this and every view bound to
    /// it can be collected. The app's own window closes as it exits; the integration tests open and close one per
    /// test in one process, and each closed one stayed alive, restyled by every later theme switch (WOR-0226).</summary>
    public void Unhook() => Dispose();
    public void Dispose()
    {
        _toasts.Opened -= _opened;
        ArtifactHost.OpenRequested -= _openArtifact;
        CardRenumber.Renumbered -= _renumbered;
        if (ArtifactHost.Server is { } artifacts)
        {
            artifacts.Runs = new PluginRunner(new NoProcessStarter()); // lets go of this window's starter
            artifacts.Reply -= _reply;
            if (artifacts.ListAgents?.Target == this) artifacts.ListAgents = null;
            if (artifacts.Refuse?.Target == this) artifacts.Refuse = null;
            if (artifacts.CloseAgents?.Target == this) artifacts.CloseAgents = null;
            if (artifacts.FindPlugin?.Target == this) artifacts.FindPlugin = null;
            artifacts.Api.Clear();
        }
        StopWatchingSynced();
        _push?.Dispose();
        _push = null;
        StopWatchingSettings();
        Sync.Dispose();
        SyncStatus.Dispose();
        Usage.Stop();
        foreach (var p in Projects) p.Agents?.Worktrees.Dispose(); // WOR-0275: their sweep timers
        foreach (var p in Projects) p.Hub?.Close(); // WOR-0365: a GitHub read still running holds nothing of the window
        LastOpen?.Dispose(); // its timer, once SaveAll has written what waited
    }

    /// <summary>The header's ⟳ menu: restart, or update from the repo and restart.</summary>
    public RestartViewModel Restart { get; }

    /// <summary>The header's usage bar and timer (WOR-0069).</summary>
    public UsageViewModel Usage { get; }

    /// <summary>The header's Optimise tokens toggle (WOR-0159): saved, shown, and every agent open now switches
    /// (from its next turn); null when saved, else why it wasn't.</summary>
    public string? SetOptimiseTokens(bool on)
    {
        Interlocked.Increment(ref _optimiseSaves);
        var why = TokenSaver.Set(on, instanceFolder: Services.InstanceFolder);
        if (Usage.OptimiseTokens != on) Usage.OptimiseTokens = on; // comes back here, which does no harm
        SwitchAgentsToTokenSaver();
        return why;
    }

    /// <summary>How long an agent may sit idle before its claude process is closed (WOR-0209; set in Settings or the API's
    /// idle-close, WOR-0291): saved, and every agent idle now takes it at once. Null when saved, else why it wasn't.</summary>
    public string? SetIdleClose(int minutes)
    {
        var why = IdleClose.Set(minutes, instanceFolder: Services.InstanceFolder);
        IdleLimitChanged();
        return why;
    }

    /// <summary>The commit charge above which new agents wait (WOR-0294, set in Settings): saved, and agents waiting for memory
    /// are looked at again now. Null when saved, else why it wasn't.</summary>
    public string? SetMemoryHold(int percent)
    {
        var why = MemoryCharge.Set(percent, instanceFolder: Services.InstanceFolder);
        MemoryHoldChanged();
        return why;
    }

    /// <summary>The most agents at work at once across every project (WOR-0332, set in Settings or the API's max-agents with no
    /// project): saved, and every project's waiting agents are looked at again now. Null when saved, else why it wasn't.</summary>
    public string? SetInstanceMax(int max)
    {
        var why = AgentCap.SetInstance(max, instanceFolder: Services.InstanceFolder);
        MemoryHoldChanged();
        return why;
    }

    /// <summary>A hold on new agents changed (memory, the instance's cap): every project's line is looked at again.</summary>
    void MemoryHoldChanged()
    {
        foreach (var p in Projects.ToList()) p.Agents?.CapChanged();
    }

    /// <summary>Every agent open now takes the idle limit as it stands (an idle one counted from when it went idle).</summary>
    void IdleLimitChanged()
    {
        foreach (var a in Projects.SelectMany(p => p.Agents?.Agents ?? []).Concat(Mascot.Live()).Distinct().ToList()) a.IdleLimitChanged();
    }

    /// <summary>Every agent open now takes Optimise tokens as it stands, from its next turn.</summary>
    void SwitchAgentsToTokenSaver()
    {
        foreach (var a in Projects.SelectMany(p => p.Agents?.Agents ?? []).Concat(Mascot.Live()).Distinct().ToList()) a.ApplyTokenSaver();
        Mascot.RefreshSpare(); // a new chat's model changed with it
    }

    /// <summary>Agents in the middle of a turn, by name (Fettle's chats as "Fettle: name"): what a restart would cut off.</summary>
    IReadOnlyList<string> BusyAgents()
    {
        static bool Busy(AgentViewModel a) => a.State is AgentState.Starting or AgentState.Working or AgentState.NeedsYou;
        return Projects.SelectMany(p => p.Agents?.Agents ?? []).Where(Busy).Select(a => $"\"{a.Name}\"")
            .Concat(Mascot.Live().Where(Busy).Select(a => $"Fettle's \"{a.Name}\""))
            .Distinct().ToList();
    }

    /// <summary>A project's plugin by their ids, for the page server (called off the UI thread: a copy of the list is read).</summary>
    PluginInfo? FindPlugin(string project, string plugin)
    {
        try
        {
            return Projects.ToArray().FirstOrDefault(p => p.Config.Id == project)?.Plugins
                .FirstOrDefault(x => x.Info.Id.Equals(plugin, StringComparison.OrdinalIgnoreCase))?.Info;
        }
        catch (Exception e) when (e is InvalidOperationException or ArgumentException) { return null; } // the list changed while copied
    }

    /// <summary>What an artifact page sent: to the agent that made it, as a message from the person.</summary>
    void FromArtifact(ArtifactReply r)
    {
        var project = Projects.FirstOrDefault(p => string.Equals(p.Config.Id, r.Project, StringComparison.OrdinalIgnoreCase));
        var file = Path.Combine(ArtifactStore.Folder(r.Project, instanceFolder: Services.InstanceFolder), r.Agent, r.File);
        var title = File.Exists(file) ? ArtifactStore.Title(file, Files) : r.File;
        if (project?.Agents?.Find(r.Agent) is not { } agent)
        {
            project?.Artifacts?.Tell($"\"{title}\" sent something, but the agent that made it is no longer listed, so it went nowhere.");
            return;
        }
        if (agent.RunningOn is { } on) { project.Artifacts?.Tell(ArtifactRefusal(title, agent, on)); return; } // refused already, normally (AGE-0006)
        agent.Say($"From artifact \"{title}\":\n{r.Text}", $"From artifact \"{title}\" ({file}):\n{r.Text}");
        project.Artifacts?.Tell($"Sent to {agent.Name}.");
    }

    /// <summary>Why what an artifact page sends can't go to the agent that made it (AGE-0006: it runs on another machine), said
    /// to the page as the send's refusal and in the Artifacts section; null when it can go.</summary>
    string? RefuseArtifact(ArtifactReply r)
    {
        var project = Projects.FirstOrDefault(p => string.Equals(p.Config.Id, r.Project, StringComparison.OrdinalIgnoreCase));
        if (project?.Agents?.Find(r.Agent) is not { RunningOn: { } on } agent) return null;
        var file = Path.Combine(ArtifactStore.Folder(r.Project, instanceFolder: Services.InstanceFolder), r.Agent, r.File);
        var why = ArtifactRefusal(File.Exists(file) ? ArtifactStore.Title(file, Files) : r.File, agent, on);
        project.Artifacts?.Tell(why);
        return why;
    }

    static string ArtifactRefusal(string title, AgentViewModel agent, string on) =>
        $"\"{title}\" sent something, but {agent.Name} is {char.ToLowerInvariant(on[0])}{on[1..]}, so it wasn't sent. Send again once that turn ends, or take it over in Agents.";

    /// <summary>Every project's agents, for Fettle: which project, id, name, state, card, and whether a session is open.</summary>
    /// <summary>The agents as JSON: every project's, or only <paramref name="only"/>'s.</summary>
    string ListAgents(ProjectViewModel? only = null)
    {
        var list = new System.Text.Json.Nodes.JsonArray();
        foreach (var p in Projects.Where(p => only is null || p == only))
            foreach (var a in p.Agents?.Agents ?? [])
                list.Add(new System.Text.Json.Nodes.JsonObject
                {
                    ["project"] = p.Config.Name, ["projectId"] = p.Config.Id, ["id"] = a.Id, ["name"] = a.Name, ["state"] = a.State.ToString().ToLowerInvariant(),
                    ["doing"] = a.Activity, ["open"] = a.Open, ["card"] = a.CardId, ["flow"] = a.Flow?.Status, ["runningOn"] = RunningOnJson(a),
                    ["model"] = a.ModelChoice.Value, ["effort"] = a.EffortChoice.Value, ["profile"] = ProfileJson(a),
                });
        return list.ToJsonString();
    }

    /// <summary>The model profile an agent was started on (WOR-0263), null when none was picked (no profiles, or a
    /// saved agent from before).</summary>
    internal static string? ProfileJson(AgentViewModel a) => a.Profile.Length > 0 ? a.Profile : null;

    /// <summary>AGE-0006: where an agent runs, when that's another machine mid-turn: machine (as said on screen), since (ISO time)
    /// and text ("Running on the PC since 14:02"). Null when it runs here or nowhere.</summary>
    internal static System.Text.Json.Nodes.JsonObject? RunningOnJson(AgentViewModel? a) => a?.RunningMark?.ToJson();

    /// <summary>Fettle asked to close these agents' sessions: close them, and say what happened to each.</summary>
    string CloseAgents(IReadOnlyList<string> ids)
    {
        var all = Projects.SelectMany(p => p.Agents?.Agents ?? []).ToList();
        return string.Join(Environment.NewLine, ids.Select(id => all.FirstOrDefault(a => a.Id == id) is not { } a ? $"{id}: no such agent"
            : a.CloseSession("Fettle") ? $"{id} ({a.Name}): closed" : $"{id} ({a.Name}): wasn't open"));
    }

    /// <summary>Show an artifact: its project's tab, the Artifacts section, that page.</summary>
    void OpenArtifact(string file)
    {
        if (ArtifactStore.Owner(file, Services.InstanceFolder, Files) is not { } owner) return;
        var project = Projects.FirstOrDefault(p => string.Equals(p.Config.Id, owner.Project, StringComparison.OrdinalIgnoreCase));
        if (project?.Artifacts is null) return;
        Selected = project;
        project.OpenCommand.Execute(nameof(Section.Artifacts));
        _ = project.Artifacts.Show(file);
    }

    /// <param name="opening">Darg is opening, not making a project again while it runs: its queues that were running when
    /// Darg closed wait for the person (WOR-0284).</param>
    ProjectViewModel Make(ProjectConfig p, ConsolesViewModel? consoles = null, bool opening = false)
    {
        var vm = new ProjectViewModel(Ui, p, Shell, Processes, _shells, Files, _readings, Services, consoles, opening);
        GiveLauncher(vm);
        // AUT-0005: a card is made after a pull and synced straight after
        vm.CardMaking.Before = () => Sync.BeforeCard(vm.Config.Id);
        vm.CardMaking.After = () => Sync.AfterCard(vm.Config.Id);
        // WOR-0264: a board counts as seen only while the person is looking at it here
        if (vm.Board is { } board) board.OnScreen = () => WindowActive && vm == Selected && vm.OnBoard;
        vm.PropertyChanged += (_, e) => { if (e.PropertyName == nameof(ProjectViewModel.StatusLine) && vm == Selected) OnPropertyChanged(nameof(FooterLine)); };
        if (vm.Agents is { } diskWatch) diskWatch.PropertyChanged += (_, e) => { if (e.PropertyName == nameof(AgentsViewModel.DiskLine) && vm == Selected) OnPropertyChanged(nameof(FooterLine)); };
        if (vm.Agents is { } agents)
        {
            // WOR-0275: the project's agent worktrees, cleaned up and warned about past this machine's size
            agents.Worktrees.WarnGb = () => WorktreeWarnGb;
            agents.Worktrees.Start();
            agents.Notify += (agent, what, detail) => Tell(vm, agent, what, detail);
            agents.AsksSettled += agent => Settle(vm.Config.Id, agent.Id);
            // WOR-0124: a card waiting on a decision notifies as a question does; clicking opens the card
            vm.CardNotify += (card, title, decision) => TellCard(vm, card, title, decision);
            vm.CardSettled += card => { Settle(vm.Config.Id, CardPrefix + card); PushSettled(vm, card); };
            agents.Mascot = Mascot; // null while the app starts; set just after Bench is made
        }
        if (vm.Notes is { } notes) notes.Organise = (shown, text) => Mascot?.Ask(shown, text) ?? false;
        if (vm.Docs is { } docs) docs.OpenElsewhere = full => ShowDocElsewhere(vm, full);
        // AUT-0007: the Sync panel settles a conflict and starts a round, and has a Sync now of its own
        vm.SyncRoundNow = () => Sync.Poke(vm.Config.Id, AutoSync.Trigger.Asked);
        vm.SyncNowAsked = () => SyncNowFor(vm);
        WatchNav(vm);
        return vm;
    }

    /// <summary>A link to a markdown file clicked where nothing else handles links (an agent's transcript, Fettle; WOR-0192):
    /// it opens in a project's Docs section. A relative path is looked for from the repos and docs folder of the project
    /// on screen, then the others'; the first that exists wins. A file inside another project's docs opens in that
    /// project, else in the project on screen as outside its docs folder. A missing file still switches to Docs,
    /// whose status line says so. False when the link can't be a file path.</summary>
    public bool OpenDocLink(string link)
    {
        link = link.Trim().Trim('<', '>');
        string path;
        try
        {
            path = link.StartsWith("file:", StringComparison.OrdinalIgnoreCase) ? new Uri(link).LocalPath : Uri.UnescapeDataString(link.Split('#', '?')[0]);
        }
        catch (UriFormatException) { return false; }
        path = path.Replace('\\', '/');
        // a report (WOR-0261) opens in its project's Reports section, whether or not the project has docs
        if (FindLinkedFile(path) is { } found && ShowReportFile(found)) return true;
        var order = Projects.Where(p => p == Selected).Concat(Projects.Where(p => p != Selected)).Where(p => p.Docs is not null).ToList();
        if (order.Count == 0) return false;
        string? full = null;
        if (IsAbsolute(path)) full = Path.GetFullPath(path);
        else
        {
            foreach (var p in order)
            {
                var bases = p.Config.ExistingRepos().Append(p.Docs!.Folder).Append(Path.GetDirectoryName(Path.GetFullPath(p.Docs.Folder)) ?? "");
                full = bases.Where(b => b.Length > 0).Select(b => Path.GetFullPath(Path.Combine(b, path.TrimStart('/')))).FirstOrDefault(File.Exists);
                if (full is not null) break;
            }
            full ??= Path.GetFullPath(Path.Combine(order[0].Config.ExistingRepos().FirstOrDefault() ?? order[0].Docs!.Folder, path.TrimStart('/')));
        }
        Setup = null; ToolsPage = null; SettingsPage = null;
        // the project whose docs hold it (the deepest folder wins), else the one on screen
        var owner = order.Select(p => (p, rel: Path.GetRelativePath(Path.GetFullPath(p.Docs!.Folder), full)))
            .Where(x => x.rel != ".." && !x.rel.StartsWith(".." + Path.DirectorySeparatorChar, StringComparison.Ordinal) && !x.rel.StartsWith("../", StringComparison.Ordinal) && !Path.IsPathRooted(x.rel))
            .OrderByDescending(x => x.p.Docs!.Folder.Length).Select(x => x.p).FirstOrDefault() ?? order[0];
        Selected = owner;
        owner.OpenCommand.Execute(nameof(Section.Docs));
        owner.Docs!.Show(full);
        return true;
    }

    static bool IsAbsolute(string path) => Path.IsPathRooted(path) && path.Length > 1 && (path[1] == ':' || path[0] == '/');

    /// <summary>The file a path in a reply names, when it exists here (WOR-0261): an absolute path as it is, a relative
    /// one looked for from each project's repos, working-files folder (.darg, where reports/ is), reports folder and
    /// docs folder and the folder above it, the project on screen first. Null when none has it. A network path isn't
    /// looked at: this runs as a reply is drawn, and an unreachable share would hold the UI.</summary>
    public string? FindLinkedFile(string path)
    {
        path = path.Trim().Trim('<', '>').Replace('\\', '/');
        if (path.Length == 0 || path.StartsWith("//", StringComparison.Ordinal)) return null;
        try
        {
            if (IsAbsolute(path)) return File.Exists(path) ? Path.GetFullPath(path) : null;
            var rel = path.TrimStart('/');
            foreach (var p in Projects.Where(p => p == Selected).Concat(Projects.Where(p => p != Selected)))
            {
                var bases = p.Config.ExistingRepos().ToList();
                if (p.Reports is { } r) { bases.Add(Path.GetDirectoryName(Path.GetFullPath(r.Folder)) ?? ""); bases.Add(r.Folder); }
                if (p.Docs is { } d) { bases.Add(d.Folder); bases.Add(Path.GetDirectoryName(Path.GetFullPath(d.Folder)) ?? ""); }
                if (bases.Where(b => b.Length > 0).Select(b => Path.GetFullPath(Path.Combine(b, rel))).FirstOrDefault(File.Exists) is { } full) return full;
            }
        }
        catch (Exception e) when (e is ArgumentException or NotSupportedException or IOException or UnauthorizedAccessException) { }
        return null;
    }

    /// <summary>A report the Reports section lists (the top of a project's reports folder, or a story's archive folder)
    /// opens in that project's Reports section, picked. False for anything else, a QA report archived flat in
    /// <c>archive/</c> included, which then opens as any .md link does.</summary>
    bool ShowReportFile(string full)
    {
        foreach (var p in Projects)
        {
            if (p.Reports is not { } reports || !ReportArchive.Lists(reports.Folder, full)) continue;
            Setup = null; ToolsPage = null; SettingsPage = null;
            Selected = p;
            p.OpenCommand.Execute(nameof(Section.Reports));
            _ = reports.Show(full);
            return true;
        }
        return false;
    }

    /// <summary>A doc link that left a project's docs folder: if another project's docs hold the doc, that
    /// project comes up with it open (the deepest folder wins when one is inside another).</summary>
    bool ShowDocElsewhere(ProjectViewModel from, string full)
    {
        var owner = Projects.Where(p => p != from && p.Docs is not null)
            .Select(p => (p, rel: Path.GetRelativePath(Path.GetFullPath(p.Docs!.Folder), full)))
            .Where(x => x.rel != ".." && !x.rel.StartsWith(".." + Path.DirectorySeparatorChar, StringComparison.Ordinal) && !x.rel.StartsWith("../", StringComparison.Ordinal) && !Path.IsPathRooted(x.rel))
            .OrderByDescending(x => x.p.Docs!.Folder.Length)
            .Select(x => x.p).FirstOrDefault();
        if (owner is null) return false;
        Setup = null; ToolsPage = null; SettingsPage = null;
        Selected = owner;
        owner.OpenCommand.Execute(nameof(Section.Docs));
        return owner.Docs!.Show(full);
    }

    /// <summary>What Philip is looking at, in a line Bench reads before each message: the project, the
    /// section, and what's open there (board and card, docs folder and doc, file, agent).</summary>
    public string Where()
    {
        if (Setup is not null) return "the Setup page";
        if (ToolsPage is not null) return "the Tools page";
        if (SettingsPage is not null) return "the Settings page";
        if (Selected is not { } p) return "";
        var s = new System.Text.StringBuilder($"{p.Name} › {p.Section}");
        switch (p.Section)
        {
            case Section.Home:
                s.Append(p.Home.ReadmePath is { } readme ? $", its home page showing {readme}" : ", its home page (no README)");
                break;
            case Section.Board when p.Board is not null:
                s.Append(CultureInfo.InvariantCulture, $", board {p.Board.SelectedBoard} in {p.Board.Folder}");
                if (p.Board.Filter.Length > 0) s.Append(CultureInfo.InvariantCulture, $", filtered by \"{p.Board.Filter}\"");
                if (p.Board.Editor is { IsNew: false } card) s.Append($", card {card.Heading} ({card.Title}) open, in column {card.Status}" + (card.FilePath is { } cf ? $", file {cf}" : ""));
                break;
            case Section.Notes when p.Notes is not null:
                s.Append(CultureInfo.InvariantCulture, $", notes wall in {p.Notes.Folder}");
                break;
            case Section.Docs when p.Docs is not null:
                s.Append(CultureInfo.InvariantCulture, $", docs folder {p.Docs.Folder}");
                if (p.Docs.Selected is { } doc) s.Append(CultureInfo.InvariantCulture, $", doc {doc.Path} open");
                break;
            case Section.Design when p.Design is not null:
                s.Append(CultureInfo.InvariantCulture, $", plans folder {p.Design.Folder}");
                if (p.Design.Page is { } plan) s.Append(CultureInfo.InvariantCulture, $", plan \"{plan.Title}\" open ({plan.File})");
                break;
            case Section.Code when p.Code is not null:
                s.Append(CultureInfo.InvariantCulture, $", repos {string.Join(", ", p.Config.Repos)}");
                if (p.Code.Current is { } f) s.Append(CultureInfo.InvariantCulture, $", file {f.FullPath} open");
                break;
            case Section.Agents when p.Agents?.Shown is { } a:
                s.Append(CultureInfo.InvariantCulture, $", agent \"{a.Name}\" (id {a.Id}{(a.CardId is { } c ? $", on card {c}" : "")}, {a.StateText}), its folder {a.Cwd}"); // "working in" read as its state
                break;
            case Section.Reports when p.Reports is not null:
                s.Append($", reports folder {p.Reports.Folder}" + (p.Reports.Selected is { } r ? $", report \"{r.Heading}\" ({r.Report.File})" : ""));
                break;
            case Section.Artifacts when p.Artifacts is not null:
                s.Append(CultureInfo.InvariantCulture, $", artifacts folder {p.Artifacts.Folder}");
                if (p.Artifacts.Selected is { } art) s.Append(CultureInfo.InvariantCulture, $", artifact \"{art.Title}\" open ({art.Artifact.Path}; {p.Artifacts.Owner})");
                break;
            case Section.Mistakes when p.Mistakes is not null:
                s.Append(CultureInfo.InvariantCulture, $", mistake log {p.Mistakes.File}");
                break;
            case Section.Plugin when p.ShownPlugin is { } plugin:
                s.Append(CultureInfo.InvariantCulture, $", the {plugin.Name} plugin's page (its folder {plugin.Info.Folder})");
                break;
            case Section.Context:
                s.Append(CultureInfo.InvariantCulture, $", context page (CLAUDE.md files and memory for {p.Config.WorkingFolder(home: Services.Home)})");
                break;
            case Section.GitHub:
                s.Append(CultureInfo.InvariantCulture, $", repos {string.Join(", ", p.Config.Repos)}");
                break;
            case Section.Preview when p.Preview is not null:
                s.Append(CultureInfo.InvariantCulture, $", showing {p.Preview.Address}");
                break;
            case Section.Terminal:
                s.Append(CultureInfo.InvariantCulture, $", consoles in {p.Config.WorkingFolder(home: Services.Home)}");
                break;
            case Section.Sync:
                s.Append($", sync of {p.SyncPanel.Folder}" + (p.LastSync is { } st ? $", {st.Text}" : "") + $" (conflicts listed in {SyncConflicts.FileIn(p.SyncPanel.Folder)})");
                break;
        }
        return s.ToString();
    }

    /// <summary>Save every agent (on closing, so nothing since the last turn is lost).</summary>
    public void SaveAll()
    {
        RunningAgents.For(instanceFolder: Services.InstanceFolder).Freeze(); // WOR-0259: agents ending as the app goes stay on record as running, as after a crash
        LastOpen?.Flush(); // PER-0005: the place, if a change is still waiting out its 30 seconds
        foreach (var p in Projects) p.Agents?.SaveAll();
        Mascot.SaveAll();
        AgentStore.Flush(); // saves are written in the background: all of them before the app goes
        UsageMeter.Shared.Flush(); // WOR-0326: the last reading, if its burst hasn't been written yet
    }

    // ---------------------------------------------------------------- Setup
    [ObservableProperty] public partial SetupViewModel? Setup { get; set; }
    [RelayCommand] void OpenSetup() => Setup = new SetupViewModel(this, InstanceConfig.Load(folder: Services.InstanceFolder));
    public void CloseSetup() => Setup = null;

    // ---------------------------------------------------------------- Tools
    [ObservableProperty] public partial ToolsViewModel? ToolsPage { get; set; }
    [RelayCommand] void OpenTools() => ToolsPage = new ToolsViewModel(this, InstanceConfig.Load(folder: Services.InstanceFolder).ToolsOrDefaults());
    public void CloseTools() => ToolsPage = null;

    // ---------------------------------------------------------------- Settings
    [ObservableProperty] public partial SettingsViewModel? SettingsPage { get; set; }
    [RelayCommand] void OpenSettings() => SettingsPage = new SettingsViewModel(this);
    public void CloseSettings() => SettingsPage = null;

    /// <summary>The glyph before the app's name in the header: the theme's (girlypop's is a heart).</summary>
    public string Mark => ThemeManager.Current.Mark + " Darg";

    /// <summary>Shows a theme at once and saves it as the instance's; null when saved, else why it wasn't.</summary>
    public string? SetTheme(Theme theme)
    {
        ThemeManager.Apply(theme);
        OnPropertyChanged(nameof(Mark));
        var settings = AppSettings.Load(instanceFolder: Services.InstanceFolder);
        settings.Theme = theme.Id;
        return settings.Save(instanceFolder: Services.InstanceFolder) is { } why ? $"Showing {theme.Name}, but couldn't save it: {why}" : null;
    }

    /// <summary>A project's cap on agents at once (WOR-0245), set and saved to instance.json; its waiting agents start now if
    /// it was raised or taken off. Null when saved, else why it wasn't (the cap still holds for this run).</summary>
    public string? SetMaxAgents(ProjectViewModel p, int? max)
    {
        p.Config.MaxAgents = AgentCap.Of(max);
        p.Agents?.CapChanged();
        try
        {
            var config = InstanceConfig.Load(folder: Services.InstanceFolder);
            if (config.Projects.FirstOrDefault(c => string.Equals(c.Id, p.Config.Id, StringComparison.OrdinalIgnoreCase)) is { } saved)
            {
                saved.MaxAgents = p.Config.MaxAgents;
                config.Save(folder: Services.InstanceFolder);
            }
            return null;
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException or System.Text.Json.JsonException)
        {
            return $"Couldn't save it: {e.Message}";
        }
    }

    /// <summary>A project tab dragged to a new place: the order is saved, so it opens that way next time.</summary>
    public void MoveProject(int from, int to)
    {
        Projects.Move(from, to);
        var config = InstanceConfig.Load(folder: Services.InstanceFolder);
        var order = Projects.Select((p, i) => (p.Config.Id, i)).ToDictionary(x => x.Id, x => x.i, StringComparer.OrdinalIgnoreCase);
        config.Projects = config.Projects.OrderBy(c => order.GetValueOrDefault(c.Id, int.MaxValue)).ToList();
        try { config.Save(folder: Services.InstanceFolder); } catch (IOException) { } // the order still holds for this run
        Mascot.Projects = config.Projects;
    }

    /// <summary>A saved instance config, applied: projects whose settings didn't change stay exactly as
    /// they are (their agents and terminals keep running); changed ones are rebuilt; removed ones close. Setup closes, except
    /// for a clone made from it (PRO-0008), which applies its new repo while Setup stays open.</summary>
    public void Apply(InstanceConfig config, bool closeSetup = true)
    {
        Swap(config.Projects);
        if (closeSetup) Setup = null;
    }

    /// <summary>Apply's swap, without closing Setup (a project.json changed outside, PRO-0010, swaps one project in while
    /// Setup may be open on others). When every project stays as it is, the list isn't touched.</summary>
    void Swap(List<ProjectConfig> configs)
    {
        var old = Projects.ToDictionary(p => p.Config.Id, StringComparer.OrdinalIgnoreCase);
        var keep = new List<ProjectViewModel>();
        foreach (var c in configs)
        {
            if (!old.TryGetValue(c.Id, out var vm) || !SetupViewModel.SameButCap(vm.Config, c)) { keep.Add(Make(c)); continue; }
            // only its cap on agents at once changed (WOR-0245): the open project takes it, its agents carry on
            if (vm.Config.MaxAgents != c.MaxAgents) { vm.Config.MaxAgents = c.MaxAgents; vm.Agents?.CapChanged(); }
            vm.Config.DefaultFlow = c.DefaultFlow; // read as each card is started (WOR-0268)
            vm.Config.Sync = c.Sync; // read as each sync round starts (AUT-0004)
            // auto-continue (WOR-0271) is read as a turn stops on the limit; switched on, those already stopped are set to carry on
            if (vm.Config.AutoContinue != c.AutoContinue) { vm.Config.AutoContinue = c.AutoContinue; vm.Agents?.AutoContinueChanged(); }
            vm.Config.Commits = c.Commits; // read as each agent is started (PRO-0010)
            vm.Config.FavourSonnet = c.FavourSonnet; // read as each agent is started (WOR-0289)
            keep.Add(vm);
        }
        if (!keep.SequenceEqual(Projects))
        {
            foreach (var gone in Projects.Where(p => !keep.Contains(p)).ToList()) gone.Close();
            var selectedId = Selected?.Config.Id;
            Projects.Clear();
            foreach (var p in keep) Projects.Add(p);
            Selected = Projects.FirstOrDefault(p => p.Config.Id == selectedId) ?? Projects.FirstOrDefault();
            foreach (var p in Projects) p.IsActive = p == Selected;
        }
        Mascot.Projects = configs;
        SyncProjects();
        WatchSettings();
        OnPropertyChanged(nameof(Empty));
    }

    /// <summary>For checking the app without clicking: DARG_SECTION opens a section of the first
    /// project (Board, Agents, Terminal); DARG_AGENT starts an agent there with that prompt, in
    /// DARG_AGENT_CWD if set, or with DARG_FLOW runs it through that flow.</summary>
    void DevHooks()
    {
        // DARG_ADD_FOLDER: open Setup and add that folder as a project (unsaved), as the folder picker would
        if (Environment.GetEnvironmentVariable("DARG_ADD_FOLDER") is { Length: > 0 } add)
        {
            OpenSetupCommand.Execute(null);
            Setup?.AddFolder(add);
        }
        var section = Environment.GetEnvironmentVariable("DARG_SECTION");
        var prompt = Environment.GetEnvironmentVariable("DARG_AGENT");
        // these act on the first project, whichever was open last
        if (!string.IsNullOrWhiteSpace(section) || !string.IsNullOrWhiteSpace(prompt)) Selected = Projects.FirstOrDefault();
        if (Selected is null) return;
        if (Enum.TryParse<Section>(section, true, out var s)) Selected.OpenCommand.Execute(s.ToString());
        if (string.IsNullOrWhiteSpace(prompt) || Selected.Agents is null) return;
        var cwd = Environment.GetEnvironmentVariable("DARG_AGENT_CWD");
        // DARG_FLOW: run the prompt through that flow (by name) instead of starting one agent
        if (Environment.GetEnvironmentVariable("DARG_FLOW") is { Length: > 0 } flowName)
        {
            if (Selected.Agents.Flows.FirstOrDefault(f => f.Name.Equals(flowName, StringComparison.OrdinalIgnoreCase)) is { } flow)
                Selected.Agents.RunFlow(flow, prompt, ChatTitle.Guess(prompt), cwd);
            return;
        }
        Selected.Agents.Start(prompt, cwd);
    }

    /// <summary>Set by the window: whether it is the active window. Becoming active syncs the project on screen (AUT-0004)
    /// and sees the board on screen (WOR-0264).</summary>
    public bool WindowActive
    {
        get;
        set
        {
            if (field == value) return;
            field = value;
            if (!value) { _inactiveSince = DateTime.Now; return; }
            ShowRecap();
            _inactiveSince = null;
            SyncOnFocus();
            Selected?.Board?.SeeAttention();
        }
    }
    /// <summary>Raised when the window should come to the front (a notification was clicked).</summary>
    public event Action? BringToFront;

    /// <summary>Every notification agents have raised this run, newest first: the popups come and go, this stays.</summary>
    public System.Collections.ObjectModel.ObservableCollection<NotificationEntry> Notifications { get; } = [];
    [ObservableProperty] public partial bool ShowNotifications { get; set; }
    [RelayCommand] void ShowChatTab() => ShowNotifications = false;
    [RelayCommand] void ShowNotificationsTab() => ShowNotifications = true;
    /// <summary>Empty the list and go back to the chat: an empty Notifications tab has nothing to show (WOR-0090).</summary>
    [RelayCommand] void ClearNotifications() { Notifications.Clear(); ShowNotifications = false; }
    [RelayCommand] void OpenNotification(NotificationEntry? n) { if (n is not null) OpenAgent(n.ProjectId, n.AgentId, n.CardId); }

    /// <summary>An agent's questions and permission asks are all answered: their entries leave the list (WOR-0094).</summary>
    void Settle(string projectId, string agentId)
    {
        void Remove()
        {
            for (var i = Notifications.Count - 1; i >= 0; i--)
                if (Notifications[i] is { } n && n.ProjectId == projectId && n.AgentId == agentId && n.IsAsk) Notifications.RemoveAt(i);
            if (Notifications.Count == 0) ShowNotifications = false;
        }
        if (Ui.CheckAccess()) Remove(); else Ui.Post(Remove);
    }

    void Log(string projectId, string agentId, string project, string agent, string what, string detail, string? cardId = null)
    {
        void Add()
        {
            Notifications.Insert(0, new NotificationEntry(projectId, agentId, project, agent, what, detail, DateTime.Now, cardId));
            while (Notifications.Count > 100) Notifications.RemoveAt(Notifications.Count - 1);
        }
        if (Ui.CheckAccess()) Add(); else Ui.Post(Add);
    }

    DateTime? _inactiveSince;
    readonly AwayRecap _recap = new();
    readonly List<AwayRecap.Item> _heldForPush = [];
    bool _pushBatchOpen;
    /// <summary>How long routine finishes are gathered before the phone gets them as one line per project (WOR-0468).</summary>
    public static TimeSpan PushBatch { get; set; } = TimeSpan.FromMinutes(2);

    /// <summary>The window has been in the background long enough that routine finishes are held for the recap.</summary>
    bool Away => _inactiveSince is { } since && DateTime.Now - since >= AwayRecap.AwayAfter;

    /// <summary>While away, notes this notice for the recap; true when away (so a routine one is held, not toasted).
    /// Held finishes reach the phone as one batched line per project instead of one push each.</summary>
    bool NoteAway(string projectId, string project, string agent, string what)
    {
        if (!Away) return false;
        var item = new AwayRecap.Item(projectId, project, AwayRecap.KindOf(what), agent, DateTime.Now);
        _recap.Add(item);
        if (AwayRecap.IsRoutine(what)) HoldForPush(item);
        return true;
    }

    void HoldForPush(AwayRecap.Item item)
    {
        lock (_heldForPush) { _heldForPush.Add(item); if (_pushBatchOpen) return; _pushBatchOpen = true; }
        _ = Task.Delay(PushBatch).ContinueWith(_ => Ui.Post(FlushPush), TaskScheduler.Default);
    }

    void FlushPush()
    {
        AwayRecap.Item[] held;
        lock (_heldForPush) { held = _heldForPush.ToArray(); _heldForPush.Clear(); _pushBatchOpen = false; }
        foreach (var (_, project, counts, _) in AwayRecap.Lines(held)) PushTell($"{project}: while you were away", "finished", counts);
    }

    /// <summary>The window is back: what happened while away is told as one line per project, listed in the notifications
    /// tab (a click opens that project's agents) and the tab shown (WOR-0468).</summary>
    void ShowRecap()
    {
        lock (_heldForPush) _heldForPush.Clear();
        if (!Away) { _recap.Take(); return; }
        var lines = AwayRecap.Lines(_recap.Take());
        foreach (var (projectId, project, counts, _) in lines)
            Log(projectId, RecapAgent, project, "", AwayRecap.Heading, counts);
        if (lines.Count > 0) { Mascot.Open = true; ShowNotifications = true; }
    }

    /// <summary>A recap entry's "agent": no such agent, so a click opens the project's Agents section.</summary>
    public const string RecapAgent = "recap";
    /// <summary>A notification, unless the person is already looking at that agent.</summary>
    void Tell(ProjectViewModel project, AgentViewModel agent, string what, string detail)
    {
        var card = agent.HasCard ? agent.CardId : null; // so a click still leads somewhere once the agent is forgotten (WOR-0308)
        Log(project.Config.Id, agent.Id, project.Name, agent.Name, what, detail, card);
        var looking = WindowActive && Selected == project && project.OnAgents && project.Agents?.Shown == agent;
        using var timing = StallWatch.Shared.Section("Notifier.Show");
        if (looking) return;
        if (NoteAway(project.Config.Id, project.Name, agent.Name, what) && AwayRecap.IsRoutine(what)) return; // held for the recap (WOR-0468)
        if (!NotificationEntry.Pings(what)) return; // a finish is listed only (WOR-0469)
        _toasts.Show(project.Config.Id, agent.Id, NotificationEntry.HeaderFor(project.Name, agent.Name, what), project.Name, detail, NotificationEntry.Asks(what), card);
        PushTell($"{project.Name}: " + NotificationEntry.HeaderFor(project.Name, agent.Name, what), what, detail);
    }

    /// <summary>A notification's "agent" for a card waiting on a decision (WOR-0124): opening it opens the card.</summary>
    public const string CardPrefix = "card:";

    /// <summary>A card is waiting on my decision (WOR-0124), unless I'm looking at it already.</summary>
    void TellCard(ProjectViewModel project, string card, string title, CardDecision decision)
    {
        var question = decision.Question;
        Log(project.Config.Id, CardPrefix + card, project.Name, $"{card} {title}", NotificationEntry.DecisionWaits, question);
        var looking = WindowActive && Selected == project && project.OnBoard && project.Board?.Editor?.CardId == card;
        if (looking) return;
        NoteAway(project.Config.Id, project.Name, card, NotificationEntry.DecisionWaits);
        _toasts.Show(project.Config.Id, CardPrefix + card, NotificationEntry.HeaderFor(project.Name, $"{card} {title}", NotificationEntry.DecisionWaits), project.Name, question, needsYou: true);
        PushDecision(project, card, title, decision); // AND-0006: its options as buttons on the phone
    }

    /// <summary>The usage bar's breakdown opens an agent it names (WOR-0249): false when no list has it any more.</summary>
    bool OpenSpender(string projectId, string agentId, string? kind)
    {
        if (kind == "fettle")
        {
            if (Mascot.ProjectOf(agentId) is null && Mascot.Saved().All(r => r.Id != agentId)) return false;
            OpenAgent(MascotId, agentId);
            return true;
        }
        if (Projects.FirstOrDefault(p => p.Config.Id == projectId)?.Agents?.Find(agentId) is null) return false;
        OpenAgent(projectId, agentId);
        return true;
    }

    /// <summary>Open a project's agent: its tab, the agents section, that agent, the window to the front. What a
    /// notification's click does (WOR-0308): a card's decision opens the card; an agent no longer listed (a card agent is
    /// forgotten once its turn ends, so a finished one's always is) opens its card's newest report, else the card, else
    /// the project's Agents section. A page over the tabs (Setup, Tools, Settings) is closed, or it would hide it all.</summary>
    public void OpenAgent(string projectId, string agentId, string? cardId = null)
    {
        Setup = null; ToolsPage = null; SettingsPage = null;
        if (agentId.StartsWith(CardPrefix, StringComparison.Ordinal))
        {
            if (Projects.FirstOrDefault(p => p.Config.Id == projectId) is { } owner)
            {
                Selected = owner;
                var card = agentId[CardPrefix.Length..];
                if (owner.Board?.OpenById(card) == true) owner.OpenCommand.Execute(nameof(Section.Board));
                else _ = OpenReportOrCard(owner, card);
            }
            BringToFront?.Invoke();
            return;
        }
        if (projectId == MascotId)
        {
            // a Bench chat: its project's tab, then that chat in Bench's box
            if (Mascot.ProjectOf(agentId) is { } home && Projects.FirstOrDefault(p => p.Config.Id == home) is { } owner) Selected = owner;
            Mascot.OpenChat(agentId);
            Mascot.Open = true;
            BringToFront?.Invoke();
            return;
        }
        var project = Projects.FirstOrDefault(p => p.Config.Id == projectId);
        var agent = project?.Agents?.Find(agentId);
        if (project is null) { BringToFront?.Invoke(); return; }
        if (agent is null)
        {
            Selected = project;
            if (cardId is { Length: > 0 }) _ = OpenReportOrCard(project, cardId);
            else project.OpenCommand.Execute(nameof(Section.Agents));
            BringToFront?.Invoke();
            return;
        }
        Selected = project;
        project.OpenCommand.Execute(nameof(Section.Agents));
        project.Agents!.Selected = agent;
        BringToFront?.Invoke();
    }

    /// <summary>A card's newest report in the Reports section, else the card on the board, else the Board section (WOR-0308).
    /// The reports are read again first: the one a finishing agent wrote may be newer than the list.</summary>
    async Task OpenReportOrCard(ProjectViewModel project, string card)
    {
        if (project.Reports is { } reports)
        {
            try { await reports.ReloadAsync(); }
            catch (Exception e) when (e is IOException or UnauthorizedAccessException) { }
            if (Selected != project) return; // the person moved on meanwhile
            if (reports.LatestFor(card) is { } file)
            {
                project.OpenCommand.Execute(nameof(Section.Reports));
                await reports.Show(file);
                return;
            }
        }
        if (Selected != project) return;
        project.Board?.OpenById(card);
        project.OpenCommand.Execute(nameof(Section.Board));
    }

    /// <summary>What moved into .darg at start (WOR-0144), said in the status line until another project is picked.</summary>
    [ObservableProperty] public partial string Moved { get; set; } = "";

    /// <summary>The window's bottom line: what moved at start, else the project's.</summary>
    public string FooterLine => SettingsNote.Length > 0 ? SettingsNote : Moved.Length > 0 ? Moved : Selected?.Agents?.DiskLine is { Length: > 0 } disk ? disk : Selected?.StatusLine ?? "";

    partial void OnMovedChanged(string value) => OnPropertyChanged(nameof(FooterLine));

    void OnSelectedChanged(ProjectViewModel? value)
    {
        if (_movedShown) Moved = ""; // the first pick is the project opened at start; the next one clears the note
        SettingsNote = ""; // PRO-0010: a reload's line, set again after its own swap picks the project
        _movedShown = true;
        OnPropertyChanged(nameof(FooterLine));
        OnPropertyChanged(nameof(SyncLine)); // DAR-0006: each project's own last Sync now line
        if (_confirmFor is not null && !string.Equals(_confirmFor, value?.Config.Id, StringComparison.OrdinalIgnoreCase)) CancelSync();
        foreach (var p in Projects) p.IsActive = p == value;
        OnPropertyChanged(nameof(FettleLight)); OnPropertyChanged(nameof(FettleDark));
        OnPropertyChanged(nameof(FettleShaving)); OnPropertyChanged(nameof(FettleEdge));
        Mascot?.ShowProject(value?.Config.Id); // Bench lists the chats of the project on screen
        NoteLastOpen();
        SyncOnSwitch(value);
        SyncStatus.Project = value; // AUT-0006: the footer's line says the project on screen's sync
        NavMoved();
    }
}

/// <summary>One notification an agent raised, kept in the list Fettle shows.</summary>
public record NotificationEntry(string ProjectId, string AgentId, string Project, string Agent, string What, string Detail, DateTime At, string? CardId = null)
{
    /// <summary>The agent's name leads, so headers differ at a glance; the project (or Fettle) follows in Sub.</summary>
    public static string HeaderFor(string project, string agent, string what) =>
        string.IsNullOrWhiteSpace(agent) ? $"{project}: {what}" : $"{agent}: {what}";
    /// <summary>A question or permission ask, which goes stale once answered.</summary>
    public bool IsAsk => Asks(What);
    /// <summary>Whether a notification saying this waits on my answer: a question, a permission ask or a card's decision.
    /// The list and the toast mark those (WOR-0163).</summary>
    public static bool Asks(string what) => what == "has a question" || what == DecisionWaits || what.StartsWith("wants to use ", StringComparison.Ordinal);
    public const string Finished = "finished";
    public const string Failed = "stopped with an error";
    /// <summary>Whether this pings the system (a toast and the phone): an ask or a failure. Anything else, a finished
    /// turn, only goes to the list (WOR-0469).</summary>
    public static bool Pings(string what) => Asks(what) || what == Failed;
    /// <summary>What a card waiting on a decision says (WOR-0124).</summary>
    public const string DecisionWaits = "needs your decision";
    public string Title => HeaderFor(Project, Agent, What);
    public string Sub => $"{Project} · {At:HH:mm}";
}

public enum Section { Home, Board, Notes, Docs, Design, Agents, Flows, Reports, Artifacts, Mistakes, Plugin, Context, Code, GitHub, Preview, Terminal, Sync }

public partial class ProjectViewModel : ObservableObject, IDisposable
{
    internal readonly IUiThread Ui;
    internal DesktopSeams Services { get; }
    public ProjectConfig Config { get; }
    public string Name => Config.Name;
    public IBrush Brush { get; }
    /// <summary>The project colour, lightened and darkened: Fettle wears it.</summary>
    public IBrush LightBrush { get; }
    public IBrush DarkBrush { get; }
    public IBrush ShavingBrush { get; }
    public BoardViewModel? Board { get; }
    public NotesViewModel? Notes { get; }
    public DocsViewModel? Docs { get; }
    /// <summary>The project's plans in docs/design/, as a tree and a page each (WOR-0175; there with a docs folder).</summary>
    public DesignViewModel? Design { get; }
    public CodeViewModel? Code { get; }
    public GitHubViewModel? Hub { get; }
    public PreviewViewModel? Preview { get; }
    public AgentsViewModel? Agents { get; }
    public ConsolesViewModel? Consoles { get; }
    /// <summary>Pages the project's agents made (there with the agents feature).</summary>
    public ArtifactsViewModel? Artifacts { get; }
    /// <summary>The project's mistake log, read and counted (there with the agents feature, which writes it).</summary>
    public MistakesViewModel? Mistakes { get; }
    /// <summary>Its plugins (HOM-0001): each a rail button and a page, owned by the repo its folder is in.</summary>
    public IReadOnlyList<PluginSection> Plugins { get; }
    /// <summary>Plugin folders that couldn't be read, and why (the footer says so).</summary>
    public IReadOnlyList<string> PluginProblems { get; }
    /// <summary>The plugin whose page shows while the section is <see cref="Section.Plugin"/>.</summary>
    [ObservableProperty] public partial PluginSection? ShownPlugin { get; set; }
    /// <summary>The instructions, memory and added context agents start with, to read (WOR-0145; every project has it).</summary>
    public ContextViewModel Context { get; }
    /// <summary>Where a project opens: its README and what's going on (every project has one).</summary>
    public HomeViewModel Home { get; }
    /// <summary>The project's card queues (WOR-0212; there with a board and agents).</summary>
    public QueuesViewModel? Queues { get; }
    /// <summary>What card agents filed when they finished (there with the agents feature).</summary>
    public ReportsViewModel? Reports { get; }
    public bool UsesTerminal => Consoles is not null;
    /// <summary>A card is waiting on my decision (WOR-0124): its id, title and decision. Notifies as an agent's question does.</summary>
    public event Action<string, string, CardDecision>? CardNotify;
    /// <summary>A card's decision was answered (WOR-0124): its notification goes from the list.</summary>
    public event Action<string>? CardSettled;

    [ObservableProperty] [NotifyPropertyChangedFor(nameof(OnHome), nameof(OnBoard), nameof(OnNotes), nameof(OnDocs), nameof(OnDesign), nameof(OnAgents), nameof(OnFlows), nameof(OnReports), nameof(OnArtifacts), nameof(OnMistakes), nameof(OnPlugin), nameof(OnContext), nameof(OnCode), nameof(OnHub), nameof(OnPreview), nameof(OnTerminal), nameof(OnSync), nameof(ShowsSyncRail))]
    public partial Section Section { get; set; }
    /// <summary>The terminal starts the first time its section is opened, not with the app.</summary>
    [ObservableProperty] public partial bool TerminalStarted { get; set; }
    [ObservableProperty] public partial bool IsActive { get; set; }
    /// <summary>A card's worktree that had to stay when its card was done, and why (WOR-0276): the footer's line until the next change.</summary>
    [ObservableProperty] public partial string WorktreeLine { get; set; } = "";
    CancellationTokenSource? _worktreeClear;
    partial void OnWorktreeLineChanged(string value) => OnPropertyChanged(nameof(StatusLine));
    /// <summary>The footer's line: the project, its folder and the board on screen (all boards on the All board, WOR-0214).</summary>
    /// <summary>A QA worktree that stayed when its agent ended (WOR-0277), named in the footer until the next one is cleared.</summary>
    [ObservableProperty] [NotifyPropertyChangedFor(nameof(StatusLine))] public partial string QaNote { get; set; } = "";

    public string StatusLine => WorktreeLine.Length > 0 ? WorktreeLine : $"{Name} · {Config.WorkingFolder(home: Services.Home)}" + (Board switch
    {
        { ShowingAll: true } => " · all boards",
        { SelectedBoard: { } b } => $" · board {b}",
        _ => "",
    }) + (PluginProblems.Count > 0 ? " · plugin not loaded: " + string.Join("; ", PluginProblems) : "")
        + (QaNote.Length > 0 ? " · " + QaNote : "")
        + (Agents?.Worktrees.Warning is { } big ? $" · {big}" + (Agents.Worktrees.KeptWithWork is > 0 and var n ? $", {n} kept with work in them" : "") + ": see Setup" : "");

    public bool OnHome => Section == Section.Home;
    public bool OnBoard => Section == Section.Board;
    public bool OnNotes => Section == Section.Notes;
    public bool OnDocs => Section == Section.Docs;
    public bool OnDesign => Section == Section.Design;
    public bool OnCode => Section == Section.Code;
    public bool OnHub => Section == Section.GitHub;
    public bool OnPreview => Section == Section.Preview;
    public bool OnAgents => Section == Section.Agents;
    public bool OnFlows => Section == Section.Flows;
    public bool OnArtifacts => Section == Section.Artifacts;
    public bool OnMistakes => Section == Section.Mistakes;
    /// <summary>A plugin's page is on screen (which one: <see cref='ShownPlugin'/>).</summary>
    public bool OnPlugin => Section == Section.Plugin;
    public bool OnContext => Section == Section.Context;
    public bool OnReports => Section == Section.Reports;
    public bool OnTerminal => Section == Section.Terminal;

    static Color Mix(Color a, Color b, double t) => Color.FromRgb(
        (byte)(a.R + (b.R - a.R) * t), (byte)(a.G + (b.G - a.G) * t), (byte)(a.B + (b.B - a.B) * t));

    /// <summary>How the project's cards are made (AUT-0005): every way of making one goes through it, and MainViewModel has
    /// it sync before and after.</summary>
    public CardMaking CardMaking { get; }

    /// <summary>How this project's Open buttons reach the desktop (given by the root, WOR-0496).</summary>
    public IShellOpen Shell { get; }
    /// <summary>The filesystem the board, note, plan, report and flow stores read and write (WOR-0511); the app's composition hands it in.</summary>
    public IFileStore Files { get; }

    /// <param name="consoles">The consoles of the project this one replaces (its first sync's reopen, DAR-0006): they hold no
    /// .darg watcher, so the open shells carry across instead of being left running with nothing showing them.</param>
    public ProjectViewModel(IUiThread ui, ProjectConfig config, IShellOpen shell, IProcessStarter processes, Lazy<IReadOnlyList<ShellInfo>> shells, IFileStore fileStore, IMachineReadings readings, DesktopSeams services, ConsolesViewModel? consoles = null, bool opening = false)
    {
        Ui = ui;
        Services = services;
        Config = config;
        Shell = shell;
        CardMaking = new CardMaking(fileStore);
        Files = fileStore;
        Brush = Color.TryParse(config.Color, out var c) ? new SolidColorBrush(c) : Brushes.Orange;
        var baseColour = Color.TryParse(config.Color, out var bc) ? bc : Colors.Orange;
        LightBrush = new SolidColorBrush(Mix(baseColour, Colors.White, 0.35));
        DarkBrush = new SolidColorBrush(Mix(baseColour, Colors.Black, 0.25));
        ShavingBrush = new SolidColorBrush(Mix(baseColour, Colors.Black, 0.4));
        Context = new ContextViewModel(config, shell, fileStore, services);
        if (config.Uses(Features.Board))
        {
            Board = new BoardViewModel(ui, config, fileStore, services) { CardMaking = CardMaking };
            // the footer names the board on screen, so it follows the pick and the All board (WOR-0214)
            Board.PropertyChanged += (_, e) =>
            {
                if (e.PropertyName is nameof(BoardViewModel.SelectedBoard) or nameof(BoardViewModel.ShowingAll)) OnPropertyChanged(nameof(StatusLine));
            };
        }
        if (config.Uses(Features.Agents))
        {
            Agents = new AgentsViewModel(config, shell, fileStore, readings, services);
            Agents.ShowAgents = () => Section = Section.Agents;
            Agents.WatchDisk(); // WOR-0278
            Agents.Worktrees.Changed += () => OnPropertyChanged(nameof(StatusLine)); // WOR-0275: the footer's warning
            Artifacts = new ArtifactsViewModel(config.Id, id => Agents.Find(id)?.Name, shell, services, ui: ui);
            Mistakes = new MistakesViewModel(MistakeLog.PathFor(config.Id, instanceFolder: Services.InstanceFolder), config.Name, shell, fileStore, ui: ui);
            Reports = new ReportsViewModel(ReportStore.FolderFor(config.Id, instanceFolder: Services.InstanceFolder), shell, fileStore, Services.Hub, ui: ui);
            // an agent that filed a report goes once its turn ends well: the report is what's kept of it
            Reports.Loaded += Agents.Reported;
            Agents.Reported(ReportStore.List(Reports.Folder, fileStore));
        }
        if (config.Uses(Features.Terminal)) Consoles = consoles ?? new ConsolesViewModel(config, shells, services, ui);
        var (plugins, problems) = PluginStore.For(config);
        Plugins = plugins.Select(p => new PluginSection(config.Id, p, shell)).ToList();
        PluginProblems = problems;
        if (config.Uses(Features.Docs) && config.Docs is { Length: > 0 } docs) Docs = new DocsViewModel(docs, shell, fileStore, ui: ui);
        if (PlanStore.FolderFor(config) is { } plans)
            Design = new DesignViewModel(config, plans, shell, fileStore, ui)
            {
                CardMaking = CardMaking,
                AgentFor = id => Agents?.ForCard(id),
                ReportsFolder = Reports?.Folder,
                OpenReport = file => { if (Reports is null) return; _ = Reports.Show(file); Section = Section.Reports; },
                OpenCard = id => { if (Board?.OpenById(id) != true) return false; Section = Section.Board; return true; },
                SendBack = (id, notes) => Board?.SendBackById(id, notes),
                BoardsChanged = () => Board?.ReloadAll(),
                OpenBoard = name => { if (Board is null) return; if (Board.Boards.Contains(name)) Board.SelectedBoard = name; Section = Section.Board; },
            };
        // the planner beside the page (WOR-0176): + Plan starts one, the chat talks to the plan's own
        if (Design is not null && Agents is not null)
        {
            Design.StartPlanner = (idea, kind) => StartPlan(idea, kind).Agent;
            Design.PlannerFor = Agents.PlannerFor;
            Design.StartReviser = StartReviser;
            Design.AdoptPlanner = AdoptPlanner;
            Design.StartFeaturePlanner = (idea, parent) => StartPlan(idea, PlanKind.Feature, parent, show: false);
        }
        if (config.Uses(Features.Notes) && config.NotesFolder() is { } notes)
            Notes = new NotesViewModel(notes, fileStore, config.Boards, ui: ui)
            {
                CardMaking = CardMaking,
                // tickets land on the inbox board, and Haiku moves each to its story's board (WOR-0087)
                TicketBoard = () => Board?.InboxFolder,
                Ticketed = (board, id, retitled) => Board?.PlaceLater(board, id, retitled),
                OpenTicket = id => { if (Board?.OpenById(id) == true) Section = Section.Board; },
            };
        if (config.Uses(Features.Code) && config.Repos.Count > 0) Code = new CodeViewModel(config, fileStore);
        if (config.Uses(Features.GitHub) && config.Repos.Count > 0) Hub = new GitHubViewModel(config, () => Board?.Folder, shell, fileStore, Services.Hub, ui) { CardMaking = CardMaking };
        if (config.Uses(Features.Preview) && Core.Projects.Preview.For(config, home: Services.Home) is { } preview) Preview = new PreviewViewModel(preview, shell, processes, ui);
        Home = new HomeViewModel(this);
        // every project opens to Home (Section's default), read in the background
        _ = Home.Load();
        if (Board is not null && Agents is not null)
        {
            Board.AgentFor = Agents.ForCard;
            Board.CardAgents = id => Agents.Agents.Where(a => a.CardId == id).ToList();
            Board.QaRunning = Agents.QaRunningFor;
            Agents.CardAgentChanged += a => { Board.StatesChanged(); Board.CardAgentChanged(a.CardId!); };
            // a card agent shows its card's state: "Complete, pending removal" once the card is done
            Agents.DoneCardIds = Board.DoneCardIds;
            Agents.CardBoards = Board.CardBoards;
            Agents.CardFromLastRead = Board.CardFromLastRead;
            // WOR-0227: these answer from the boards' last read, which lands off the UI thread and then runs RefreshCards
            Agents.BoardsRead = () => Board.BoardsRead;
            Board.Reloaded += Agents.RefreshCards;
            // a plan's made cards show their column and agent as the board has them
            Board.Reloaded += () => { if (OnDesign) Design?.Reload(); };
            Reports!.StoryMap = Board.CardBoards;
            Reports.Reload();
            Reports!.OpenCard = id => { if (!Board.OpenById(id)) return false; Section = Section.Board; return true; };
            Agents.OpenCard = Reports.OpenCard;
            // a work or rework agent cut off mid-turn when Darg last closed carries on if its card is still being worked (WOR-0221)
            Agents.CardStillWorked = Board.StillWorked;
            Agents.RefreshCards();
            // a card landing in Needs Attention gets its decision report, whoever moved it (WOR-0092)
            // WOR-0102: a card entering QA gets a QA report, one reaching done has it archived and a done report written
            // (ReportFlow, where the rules and their tests are); this only says which agent is at work on the card.
            // a card agent at work wins over a QA agent: it is the one that writes its own report
            string? AtWork(Card card) => Agents.Agents.Where(a => a.CardId == card.Id && a.State is AgentState.Starting or AgentState.Working)
                .Select(a => a.Purpose ?? "").OrderBy(p => p == AgentPurposes.Qa).Cast<string?>().FirstOrDefault();
            Task InBackground(Action write) => Task.Run(() => { try { write(); } catch (Exception e) when (e is IOException or UnauthorizedAccessException) { } });
            Board.NeedsAttention = (card, file) =>
            {
                var folder = Reports!.Folder; var repo = CardFolder(card);
                InBackground(() => ReportFlow.EnteredAttention(Files, folder, card, file, repo, DateTime.Now));
                DecisionOnLanding(card, file);
            };
            // WOR-0124: a card in For Human Attention waits on a decision. Once the turn of the agent that moved it has
            // ended (it may write the section just after the move), the decision tells me; with none, that agent is
            // asked for one, and if it gives none (or there's no agent to ask) Haiku drafts one from the card.
            void DecisionOnLanding(Card card, string file)
            {
                var mover = Agents.Agents.Where(a => a.CardId == card.Id).MaxBy(a => a.Created);
                // a task agent goes once it stops (WOR-0183); this one stays until it's known whether it has to be asked
                if (mover is not null) Agents.Hold(mover);
                AfterTurn(mover, () => Check(nudged: false));
                void Check(bool nudged)
                {
                    var asking = false;
                    try { asking = Ask(nudged); }
                    finally { if (!asking) Agents.Release(mover); }
                }
                // true: the mover has been asked for the decision, and is held until that turn ends
                bool Ask(bool nudged)
                {
                    if (!Board.CardInAttention(card.Id)) return false; // answered or moved on meanwhile
                    var column = AttentionColumn.Find(Board.Columns) ?? BoardStore.AttentionName;
                    string text;
                    try { text = File.ReadAllText(file); } catch (Exception e) when (e is IOException or UnauthorizedAccessException) { return false; }
                    if (CardDecision.Read(text) is { Valid: true } d) { DecisionWaits(card, d); return false; }
                    if (!nudged && mover is not null && Agents.Find(mover.Id) is not null && mover.SessionId is not null)
                    {
                        mover.Say($"Darg: {card.Id} landed in {column} with no decision. Asked for one.", CardDecision.Nudge(card, file, column));
                        AfterTurn(mover, () => Check(nudged: true));
                        return true;
                    }
                    _ = Task.Run(async () =>
                    {
                        var draft = await CardDecision.Draft(card, text, column, launcher: Agents?.Launcher);
                        if (draft is null) return;
                        Ui.Post(() =>
                        {
                            try
                            {
                                if (!Board.CardInAttention(card.Id) || CardDecision.Read(File.ReadAllText(file)) is { Valid: true }) return;
                                draft.WriteTo(Files, file);
                            }
                            catch (Exception e) when (e is IOException or UnauthorizedAccessException) { return; }
                            DecisionWaits(card, draft);
                        });
                    });
                    return false;
                }
            }
            // after the agent's turn (and any question it is waiting on) has ended; at once when there is none
            void AfterTurn(AgentViewModel? agent, Action go)
            {
                static bool Busy(AgentViewModel a) => a.State is AgentState.Starting or AgentState.Working or AgentState.NeedsYou;
                if (agent is null || !Busy(agent)) { Ui.Post(go); return; }
                System.ComponentModel.PropertyChangedEventHandler? ended = null;
                ended = (_, e) =>
                {
                    if (e.PropertyName != nameof(AgentViewModel.State) || Busy(agent)) return;
                    agent.PropertyChanged -= ended;
                    Ui.Post(go);
                };
                agent.PropertyChanged += ended;
            }
            void DecisionWaits(Card card, CardDecision d) => CardNotify?.Invoke(card.Id, card.Title, d);
            // WOR-0124: an answer with no done/back/stay goes to the agent that asked if it's still listed, else to a new card agent
            Board.DecisionToAgent = (card, file, decision, answer, notes) =>
            {
                var asker = Agents.AskerOf(card.Id, decision.AgentId);
                if (asker is not null && asker.SessionId is not null)
                {
                    // one mid-turn gets it when the turn ends, as a message typed then would
                    var message = CardDecision.AnswerMessage(card, decision, answer, notes);
                    AfterTurn(asker, () => asker.Say(message, message));
                    return;
                }
                var id = AgentsViewModel.NewId();
                var prompt = CardDecision.AnswerPreface(decision, answer, notes) + Environment.NewLine + Environment.NewLine + CardPrompt(card, file, [], id);
                Watch(Agents.Start(prompt, CardFolder(card), cardId: card.Id, name: $"{card.Id} {card.Title} (answered)", job: CardJob(card), id: id, purpose: AgentPurposes.Work));
            };
            // AGE-0006: an answer for an agent running on the other machine is refused, saying so, before anything is written
            Board.DecisionRefusal = (card, decision) => Agents.AskerOf(card.Id, decision.AgentId)?.RunningOn is { } on
                ? $"Not answered: the agent that asked is {char.ToLowerInvariant(on[0])}{on[1..]}. Answer once that turn ends, or take it over in Agents." : null;
            Board.DecisionSettled = (card, decision, notes) =>
            {
                Reports!.SettledFromBoard(card, decision, notes);
                CardSettled?.Invoke(card);
                // WOR-0169: and on the agent that showed it
                var how = decision == DecisionReport.Approved ? "approved, moved to done" : decision == DecisionReport.SentBack ? "sent back" : "answered";
                foreach (var a in Agents.Agents) a.CloseDecision(card, $"Settled on the card: {how}");
            };
            // WOR-0169: a card's open decision shows on the agent responsible for it (the one that asked, else the
            // card's newest), linked: picking there answers the card through Decide, and answering the card, or the
            // card leaving the attention column, closes it there. Kept in step on every board read, which a card
            // file changing triggers, and when an agent joins the list (a restored one included).
            AgentViewModel? DecisionAgent(Card card, CardDecision d) =>
                (d.AgentId is { } aid ? Agents.Find(aid) : null)
                ?? Agents.Agents.Where(a => a.CardId == card.Id).MaxBy(a => a.Created);
            void SyncDecisions()
            {
                var owners = Board.OpenDecisions().Select(x => (x.Card, x.Decision, Agent: DecisionAgent(x.Card, x.Decision))).ToList();
                foreach (var a in Agents.Agents.ToList())
                    foreach (var item in a.OpenDecisions.ToList())
                    {
                        if (owners.Any(o => o.Card.Id == item.CardId && o.Agent == a)) continue;
                        if (owners.Any(o => o.Card.Id == item.CardId)) { item.Close("Now shown on the card's newer agent"); continue; }
                        // posted: when Decide moved the card, this read runs inside it, and DecisionSettled, just after,
                        // closes it first saying how (approved, sent back); this is for a card moved or edited by hand
                        Ui.Post(() => item.Close("Settled on the card: it has no open decision now"));
                    }
                foreach (var (card, d, agent) in owners) agent?.ShowDecision(card.Id, d, Board.Decide);
            }
            Board.Reloaded += SyncDecisions;
            Agents.Agents.CollectionChanged += (_, e) =>
            {
                if (e.Action == System.Collections.Specialized.NotifyCollectionChangedAction.Add)
                    Ui.Post(SyncDecisions);
            };
            SyncDecisions();
            Board.EnteredQa = (card, file) =>
            {
                QaAfterRework(card, file);
                var folder = Reports!.Folder; var repo = CardFolder(card); var agent = AtWork(card);
                InBackground(() => ReportFlow.EnteredQa(Files, folder, card, file, repo, DateTime.Now, agent));
            };
            Board.EnteredDone = (card, file) =>
            {
                var folder = Reports!.Folder; var repo = CardFolder(card); var agent = AtWork(card); var docs = Config.Docs;
                // then (WOR-0131) the card's agents close and go: settled ones now, ones mid-turn once their turn ends well
                InBackground(() => ReportFlow.EnteredDone(Files, folder, card, file, repo, DateTime.Now, agent, docs))
                    .ContinueWith(_ => Ui.Post(() => Agents.CardFinished(card.Id)), TaskScheduler.Default);
            };
            Board.ReportFor = id => Reports!.LatestFor(id);
            Board.OpenReport = file => { _ = Reports!.Show(file); Section = Section.Reports; };
            Reports!.ApproveCard = Board.Approve;
            Reports.CleanUpDone = () =>
            {
                var (archived, written) = DecisionReport.CleanUp(Files, Reports.Folder, Board.DoneCards(), CardFolder, DateTime.Now, Config.Docs);
                // and the agents left on done cards close and go (WOR-0131), after their reports are in
                var forgotten = Agents.ClearDoneCards(Board.DoneCards(completedToo: true).Select(d => d.Card.Id));
                return archived == 0 && written == 0 && forgotten == 0 ? "Nothing to clean up: no done card has a QA report left in the list, a missing done report or an agent."
                    : $"Cleaned up: {archived} QA {(archived == 1 ? "report" : "reports")} archived, {written} done {(written == 1 ? "report" : "reports")} written, " +
                      $"{forgotten} {(forgotten == 1 ? "agent" : "agents")} on done cards forgotten.";
            };
            Board.Approved = Reports.ApprovedFromBoard;
            Reports.SendCardBack = Board.SendBackById;
            // a card looks up its agent only when the board rebuilds: forgetting the agent frees the card now
            Agents.WorktreeNote = note =>
            {
                WorktreeLine = note; // says why a worktree stayed, for a while, then the project's own line is back
                _worktreeClear?.Cancel();
                _worktreeClear?.Dispose();
                var clear = _worktreeClear = new CancellationTokenSource();
                _ = Task.Delay(TimeSpan.FromSeconds(45), clear.Token).ContinueWith(_ => Ui.Post(() => { if (WorktreeLine == note) WorktreeLine = ""; }),
                    CancellationToken.None, TaskContinuationOptions.OnlyOnRanToCompletion, TaskScheduler.Default);
            };
            Agents.Forgotten += a => { if (a.CardId is { } card) Board.AgentGone(card); };
            Agents.QaWorktreesKept += note => { QaNote = note; };
            Board.OpenAgent = a => { Agents.Selected = a; Section = Section.Agents; };
            Board.StartAgent = (prompt, cwd, name, dirs) => { Agents.Start(prompt, cwd, name: name, dirs: dirs); Section = Section.Agents; };
            // finishWith: what to do with the card when the work is done, in place of the usual QA-or-done rules (a flow that takes it to done)
            string CardPrompt(Card card, string file, IReadOnlyList<string> alongside, string? agentId = null, string? finishWith = null)
            {
                using var timing = StallWatch.Shared.Section("CardPrompt");
                // everyone at work in this folder: the batch this card was started with, and agents busy here now
                var folder = CardFolder(card);
                var busy = Agents.Agents
                    .Where(x => x.State is AgentState.Starting or AgentState.Working or AgentState.NeedsYou && SameFolder(x.Cwd, folder))
                    .Select(x => x.CardId ?? $"\"{x.Name}\"");
                var others = alongside.Concat(busy).Where(x => x != card.Id).Distinct().ToList();
                var repo = Directory.Exists(Path.Combine(folder, ".git")) || File.Exists(Path.Combine(folder, ".git")) ? folder : null;
                var commits = Core.Projects.Commits.For(Config, folder) is { } rule ? Core.Projects.Commits.Describe(rule, folder) : null;
                // done and a report when it's sure, the board's QA column when I should look (WOR-0061)
                var finish = finishWith ?? ReportStore.Rules(Reports!.Folder, card, BoardColumns.Qa(Board.Columns), agentId, AttentionColumn.Find(Board.Columns));
                // what it waits on, where that is and its newest report, so it builds on their work (WOR-0173)
                var reports = Reports.Folder;
                IReadOnlyList<string> blockers;
                using (StallWatch.Shared.Section("CardPrompt.Blockers"))
                    blockers = !card.HasBlockers ? [] : BlockedStart.PromptLines(
                        Blockers.Of(card, Board.BlockIndex()), // the kept lookup (WOR-0279): no read of every board per card started
                        id => CardIndex.ReportsFor(Files, reports, id).FirstOrDefault()?.File is { } f ? Path.GetFullPath(f).Replace('\\', '/') : null);
                // the plan it was made from, and the rule for a choice the plan didn't settle (WOR-0178)
                IReadOnlyList<string>? plan;
                using (StallWatch.Shared.Section("CardPrompt.Plan"))
                    plan = PlanStore.FolderFor(Config) is { } pf && PlanRules.PlanOf(PlanStore.ListKept(pf, Files), card.Id) is { } pd ? PlanRules.Prompt(pd.File, card.Id, Files) : null;
                return AgentsViewModel.CardPrompt(Name, card, file, others, repo, commits, finish, blockers, plan, Config.Id);
            }
            // what picks a card agent's model profile: the card's words, type and labels, not the house rules around them
            static AgentJob CardJob(Card card) => new(JobKinds.Card, $"{card.Title}\n\n{card.Description}".Trim(), card.Type, card.Labels);
            // the card shows the agent's state; when the agent ends, the card drops its link
            void Watch(AgentViewModel a) =>
                a.PropertyChanged += (_, e) => { if (e.PropertyName == nameof(AgentViewModel.State) && a.State == AgentState.Exited) Board.ReloadAll(); };
            Board.WorkOn = (card, file, alongside, show, profile) =>
            {
                using var timing = StallWatch.Shared.Section("Board.WorkOn");
                var id = AgentsViewModel.NewId();
                // a card in QA: Work on gets the result running for me to try (WOR-0075), not more work
                var inQa = Board.InQa(card);
                // a card QA sent to needs more work: its agent is reworking it, so its return to QA runs QA (WOR-0115)
                var purpose = inQa ? AgentPurposes.Qa : Board.InRework(card) ? AgentPurposes.Rework : AgentPurposes.Work;
                Watch(Agents.Start(inQa ? ReportStore.CheckPrompt(Name, card, file, QaWorktrees.FolderFor(CardFolder(card), id), Config.Id) : CardPrompt(card, file, alongside, id), CardFolder(card), cardId: card.Id, name: $"{card.Id} {card.Title}", job: CardJob(card) with { Profile = profile }, id: id, purpose: purpose));
                if (show) Section = Section.Agents;
            };
            // WOR-0322: the board is read again when a QA or Improve agent stops being busy (its turn ended) or starts again,
            // not on every state change it makes (starting to working, working to asking and back), each a read of every board
            void ReloadWhenBusyFlips(AgentViewModel a)
            {
                static bool Busy(AgentViewModel a) => a.State is AgentState.Starting or AgentState.Working or AgentState.NeedsYou or AgentState.Pending;
                var was = Busy(a);
                a.PropertyChanged += (_, e) =>
                {
                    if (e.PropertyName != nameof(AgentViewModel.State) || Busy(a) == was) return;
                    was = !was;
                    Board.ReloadAll();
                };
            }
            // Run QA (WOR-0108): an agent checks the card from its How to check section; the board stays showing
            Board.RunQa = (card, file) =>
            {
                if (Agents.QaRunningFor(card.Id)) return;
                var id = AgentsViewModel.NewId();
                Watch(Agents.Start(ReportStore.QaRunPrompt(Name, card, file, Board.Columns.LastOrDefault()?.Name, AttentionColumn.Find(Board.Columns), BoardColumns.Rework(Board.Columns), QaWorktrees.FolderFor(CardFolder(card), id), Config.Id), CardFolder(card), cardId: card.Id, name: $"{card.Id} {card.Title} (QA)", job: CardJob(card), id: id, purpose: AgentPurposes.Qa));
                // the button comes back once the QA agent's turn ends: the board reads its state again
                if (Agents.Find(id) is { } qa) ReloadWhenBusyFlips(qa);
                Board.ReloadAll(); // the button goes at once, not when the agent's state next changes
            };
            // WOR-0115: a card back in QA after rework (sent back from QA, or Work on in the needs-more-work column) gets
            // Run QA without asking. Only once the reworking agent's turn has ended: it may still be merging or writing its
            // report, and QA should check what landed. Not if the card has left QA meanwhile or a QA agent is already on it.
            void QaAfterRework(Card card, string file)
            {
                var last = Agents.Agents.Where(a => a.CardId == card.Id).MaxBy(a => a.Created);
                if (last is not { Purpose: AgentPurposes.Rework }) return;
                static bool Busy(AgentViewModel a) => a.State is AgentState.Starting or AgentState.Working or AgentState.NeedsYou;
                // WOR-0283: nor beside any agent still live on it (one stopped on the usage limit waits to carry on)
                void Go() { if (Board.CardInQa(card.Id) && Board.QaRefusal(card.Id) is null) Board.RunQa?.Invoke(card, file); }
                if (!Busy(last)) { Go(); return; }
                System.ComponentModel.PropertyChangedEventHandler? ended = null;
                ended = (_, e) =>
                {
                    if (e.PropertyName != nameof(AgentViewModel.State) || Busy(last)) return;
                    last.PropertyChanged -= ended;
                    // after this change has been handled, as Forget is: the board may still be reading the agent's last move
                    Ui.Post(Go);
                };
                last.PropertyChanged += ended;
            }
            // sent back from QA with notes (WOR-0079): the usual card prompt, after the notes and how to build on the last round
            Board.Rework = (card, file, notes) =>
            {
                var id = AgentsViewModel.NewId();
                var prompt = ReportStore.ReworkPreface(notes) + Environment.NewLine + Environment.NewLine + CardPrompt(card, file, [], id);
                Watch(Agents.Start(prompt, CardFolder(card), cardId: card.Id, name: $"{card.Id} {card.Title} (sent back)", job: CardJob(card), id: id, purpose: AgentPurposes.Rework));
                // stays on the board (WOR-0129): the card just moves to In Progress
            };
            // tied to the card (WOR-0155): the card shows the agent at work and is locked (no second Improve, no Work on)
            // until its turn ends. The board stays on screen (WOR-0103): improving is a background chore, and a question
            // it asks reaches me as a notification like any agent's.
            Board.Improve = (card, file) =>
            {
                var folder = Path.GetDirectoryName(file)!;
                var commits = Core.Projects.Commits.For(Config, folder) is { } rule ? Core.Projects.Commits.Describe(rule, folder) : null;
                var prompt = CardImprover.Prompt(Name, card, file, CardImprover.NoteFile(Config.NotesFolder(), card.Description, Files), commits);
                var improver = Agents.Start(prompt, CardFolder(card), cardId: card.Id, name: $"Improve {card.Id} {card.Title}", job: CardJob(card), purpose: AgentPurposes.Improve);
                // the lock lifts when its turn ends: the board reads its state again
                ReloadWhenBusyFlips(improver);
                Board.ReloadAll(); // the lock shows at once, not when the agent's state next changes
            };
            // WOR-0212: named queues of cards, worked one at a time; the next starts as the one before finishes
            Queues = new QueuesViewModel(config, Agents, fileStore, opening: opening)
            {
                Start = id => Board.StartQueued(id), StartWith = Board.StartQueued, Categorise = Board.PlaceQueued, Changed = Board.ReloadAll,
                // WOR-0220: a queue's lane draws its cards' own tiles, and a card on a board not showing opens by id
                TileFor = Board.LaneTile, OpenCard = id => Board.OpenById(id),
            };
            Board.Queues = Queues;
            Agents.QueueOf = Queues.QueueOf; // the token ledger files a queued card's turns under its queue (WOR-0249)
            Queues.Showing = () => Board.ShowingAll ? null : Board.Rows.Select(r => r.SelectedBoard).OfType<string>().ToList();
            Queues.ShowingChanged();
            Board.Reloaded += Queues.Look;
            // WOR-0253: a queued card's lane shows its agent's state as it changes, and a running queue looks again at once
            Agents.CardAgentChanged += a => Queues.AgentChanged(a.CardId);
            Agents.Forgotten += a => Queues.AgentChanged(a.CardId);
            Board.Flows = () => Agents.Flows;
            Board.RunFlow = (card, file, flow, show) =>
            {
                Agents.ReloadFlows(); // its file may have been edited since the board last looked
                var current = Agents.Flows.FirstOrDefault(f => f.Name == flow.Name) ?? flow;
                // a flow that takes its card to done (Full sweep, WOR-0253): its stages leave the card be, and it goes to done when the last passes
                var finish = current.DoneOnPass ? FlowStore.CardFinish(current) : null;
                var run = Agents.RunFlow(current, CardPrompt(card, file, [], finishWith: finish), $"{card.Id} {card.Title}", cwd: CardFolder(card), cardId: card.Id, job: CardJob(card));
                // each stage is a new agent: the card follows the one at work
                run.PropertyChanged += (_, e) => { if (e.PropertyName == nameof(FlowRun.Status)) Board.ReloadAll(); };
                if (current.DoneOnPass) run.Finished += (last, _, ok) => { if (ok) FlowDone(card.Id, current, run, last); };
                if (show) Section = Section.Agents;
            };
            // the boards were read before their cards' agents could be looked up
            Board.ReloadAll();
        }
    }

    /// <summary>A flow that takes its card to done (<see cref="Flow.DoneOnPass"/>, WOR-0253) ended with its last stage
    /// passing: the card goes to its board's done column with a Done line, on whichever board holds it, and the last
    /// agent's transcript says so. Darg's own report on a card reaching done follows from the move.
    /// Off the UI thread, tried again while a file is held (WOR-0253, the third QA pass's finding 5): the flow's last Status
    /// sets off a read of every board just before this runs, and a write meeting it failed, leaving a card that passed short
    /// of done (its file held) or done with board.json's order still in In Progress (board.json held), and its queue paused
    /// on it as "agent stopped". Until the move is through, the run is <see cref="FlowRun.Finishing"/>, which a queue reads
    /// as still at work; a move that still fails says why in the run's status, which the queue's pause line quotes.</summary>
    void FlowDone(string cardId, Flow flow, FlowRun run, AgentViewModel? last)
    {
        var boards = Config.Boards;
        run.Finishing = true;
        Task.Run(() =>
        {
            if (boards is null || CardIndex.Find(Files, boards, cardId) is not { } found) return (Said: $"no board has {cardId} now to move to done", Ok: false);
            if (found.Done) return (Said: "", Ok: true);
            var folder = Path.Combine(boards, found.Board);
            var to = BoardStore.MoveToDoneWhenFree(Files, folder, cardId, FlowDoneWithin);
            return (Said: $"moved {cardId} to {(to == Core.Boards.Board.Completed ? "Completed" : BoardStore.Load(Files, folder).Columns.Last().Name)}", Ok: true);
        }).ContinueWith(t => Ui.Post(() =>
        {
            var (said, ok) = t.IsFaulted
                ? ($"{cardId} couldn't be moved to done: {t.Exception!.GetBaseException().Message}", false)
                : t.Result;
            if (said.Length > 0) last?.AddNote($"{flow.Name} passed{(ok ? ": " : ", but ")}{said}.", !ok);
            if (!ok) run.Status = $"{flow.Name}: passed, but {said}";
            run.Finishing = false;
            Board.ReloadAll();
            Queues?.AgentChanged(cardId); // the queue looks again, from boards read after the move
        }), TaskScheduler.Default);
    }

    /// <summary>How long a Full sweep's move to done keeps trying while a file it writes is held.</summary>
    internal static TimeSpan FlowDoneWithin = TimeSpan.FromSeconds(10);

    /// <summary>Where a card's agent starts: the repo the card names ("repo:Workspace" label, "Repo: Workspace"
    /// line), else the project's first repo. The other repos are given to it either way.</summary>
    string CardFolder(Card card) =>Config.RepoFor(card.Labels, card.Description) ?? Config.WorkingFolder(home: Services.Home);

    static bool SameFolder(string a, string b) =>
        string.Equals(Path.GetFullPath(a).TrimEnd('\\', '/'), Path.GetFullPath(b).TrimEnd('\\', '/'), StringComparison.OrdinalIgnoreCase);

    // coming back to a tab on Home: the README or commits may have changed meanwhile
    partial void OnIsActiveChanged(bool value) { if (value && OnHome) _ = Home.Load(); if (value) Board?.SeeAttention(); }

    partial void OnSectionChanged(Section value)
    {
        if (value == Section.Board) Board?.SeeAttention(); // WOR-0264: the boards showing are seen
        if (value == Section.Home) _ = Home.Load();
        if (value == Section.Terminal) { TerminalStarted = true; Consoles?.EnsureOne(); }
        if (value == Section.Code) _ = Code?.Load();
        if (value == Section.GitHub) _ = Hub?.Load();
        if (value == Section.Artifacts) _ = Artifacts?.Refresh();
        if (value == Section.Mistakes) Mistakes?.Reload();
        foreach (var p in Plugins) p.Showing = value == Section.Plugin && p == ShownPlugin;
        if (value == Section.Context) Context.Reload();
        if (value == Section.Design) Design?.Reload();
        if (value == Section.Reports) Reports?.Reload();
        if (value == Section.Preview) _ = Preview?.Open();
        if (value == Section.Sync) SyncPanel.Reload();
    }

    /// <summary>Show a plugin's page.</summary>
    [RelayCommand]
    public void OpenPlugin(PluginSection plugin)
    {
        if (!Plugins.Contains(plugin)) return;
        ShownPlugin = plugin;
        if (Section == Section.Plugin) foreach (var p in Plugins) p.Showing = p == plugin;
        else Section = Section.Plugin;
    }

    /// <summary>Show a section, if this project has it (an unticked feature's section never opens).</summary>
    [RelayCommand]
    void Open(string section)
    {
        var s = Enum.Parse<Section>(section);
        if (Has(s)) Section = s;
    }

    /// <summary>Whether this project has a section (its feature ticked and what it needs set up).</summary>
    public bool Has(Section s) => s switch
    {
        Section.Home => true, Section.Context => true, Section.Board => Board is not null, Section.Notes => Notes is not null, Section.Docs => Docs is not null, Section.Design => Design is not null, Section.Agents => Agents is not null, Section.Flows => Agents is not null, Section.Artifacts => Artifacts is not null, Section.Mistakes => Mistakes is not null, Section.Plugin => ShownPlugin is not null, Section.Reports => Reports is not null,
        Section.Code => Code is not null, Section.GitHub => Hub is not null, Section.Preview => Preview is not null, Section.Sync => true, _ => Consoles is not null,
    };

    /// <summary>The project is leaving the app (removed or changed in Setup): stop its agents and its watcher.</summary>
    public void Close() => Dispose();
    public void Dispose()
    {
        _worktreeClear?.Cancel();
        _worktreeClear?.Dispose();
        Home.Stop();
        Queues?.Close();
        Agents?.Close();
        Board?.Dispose();
        Notes?.Dispose();
        Docs?.Dispose();
        Artifacts?.Dispose();
        Mistakes?.Dispose();
        Reports?.Dispose();
        Preview?.Close();
        Hub?.Close();
    }
}
