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
            foreach (var agent in a.Agents) agent.Launcher = _agentLauncher;
        }
        if (p.Board is { } b) b.Launcher = _agentLauncher;
        if (p.Notes is { } n) n.Launcher = _agentLauncher;
        if (p.Queues is { } q) q.Launcher = _agentLauncher;
        if (p.Consoles is { } c) c.Launcher = _agentLauncher;
    }
    public ProjectViewModel? Selected
    {
        get => _selected;
        set { if (SetProperty(ref _selected, value)) OnSelectedChanged(value); }
    }
    ProjectViewModel? _selected;
    public string InstanceFile { get; }
    public double WorktreeWarnGb { get; set; }
    public bool Empty => Projects.Count == 0;
    public MascotViewModel Mascot { get; }
    static readonly IBrush FettleLightDefault = new SolidColorBrush(Color.Parse("#f5c56b"));
    static readonly IBrush FettleDarkDefault = new SolidColorBrush(Color.Parse("#d08a2e"));
    static readonly IBrush FettleShavingDefault = new SolidColorBrush(Color.Parse("#b8741f"));
    public Color FettleLight => (Selected?.LightBrush ?? FettleLightDefault) is SolidColorBrush b ? b.Color : Colors.Orange;
    public Color FettleDark => (Selected?.DarkBrush ?? FettleDarkDefault) is SolidColorBrush b ? b.Color : Colors.Orange;
    public IBrush FettleShaving => Selected?.ShavingBrush ?? FettleShavingDefault;
    public IBrush FettleEdge => Selected?.Brush ?? Brushes.Orange;
    const string MascotId = "~bench";
    bool _movedShown;

    public MainViewModel(DesktopSeams seams) : this(MigrateSettings(seams), seams) { }


    internal DesktopSeams Services { get; }

    public IUiThread Ui { get; }

    public IShellOpen Shell { get; }
    public IFileStore Files { get; }
    public IProcessStarter Processes { get; }
    public IEnvironment Env { get; }
    DateTime LocalNow => Services.Clock.GetLocalNow().DateTime;
    readonly IMachineReadings _readings;
    readonly IToasts _toasts;
    readonly Lazy<IReadOnlyList<ShellInfo>> _shells;
    IReadOnlyList<ShellInfo> DetectShells() => Shells.Detect(Processes, Services.Files, Services.Environment);
    void WriteExit(string what) => ExitLog.Write(Services.InstanceFolder, what, Env, Services.Files, Services.Clock);

    static string MigrateSettings(DesktopSeams services)
    {
        try { return SyncedFolder.TakeMigrated(services.Files, services.InstanceFolder); }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException) { return ""; }
    }

    MainViewModel(string settingsMoved, DesktopSeams seams)
    {
        Services = seams; SyncStatus = new SyncLineViewModel(seams.Clock, seams.Timers);
        Usage = new UsageViewModel(seams);
        RemoteHost.Services = seams;
        ArtifactHost.Start(seams.InstanceFolder, seams.Files);
        Ui = seams.Ui;
        Files = seams.Files;
        Shell = seams.Shell; Processes = seams.Processes; _toasts = seams.Toasts;
        Env = seams.Environment; _readings = seams.Readings;
        Sync = new(seams.Files, AutoSync.Timings.FromEnvironment(Env));
        _shells = new(DetectShells);
        var settings = "";
        try { settings = ProjectData.MoveSettings(Services.Files, instanceFolder: Services.InstanceFolder); } catch (Exception e) when (e is IOException or UnauthorizedAccessException) { }
        try { Moved = ProjectData.Migrate(instanceFolder: Services.InstanceFolder, home: Services.Home, files: Services.Files, probe: Services.StoreProbe); } catch (Exception e) when (e is IOException or UnauthorizedAccessException) { }
        Moved = string.Join(" ", new[] { settings, Moved, settingsMoved }.Where(s => s.Length > 0));
        RunningAgents.Start(instanceFolder: Services.InstanceFolder, Services.Files);
        var config = InstanceConfig.Load(folder: Services.InstanceFolder, files: Services.Files);
        try { if (SyncedProjects.DropRemoved(config, Services.InstanceFolder, Services.Files) is { Length: > 0 } dropped) Moved = string.Join(" ", new[] { Moved, dropped }.Where(s => s.Length > 0)); }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException) { }
        SyncedProjects.WriteLater(config, Services.InstanceFolder, Services.Files, Services.Machine.Name);
        InstanceFile = InstanceConfig.FilePath(folder: Services.InstanceFolder);
        WorktreeWarnGb = config.WorktreeWarnGb ?? AgentWorktrees.DefaultWarnGb;
        foreach (var p in config.Projects) Projects.Add(Make(p, opening: true));
        Mascot = new MascotViewModel(config.Projects, Shell, Files, seams) { Context = Where };
        Mascot.Restore();
        Usage.OptimiseChanged = on => { if (!_optimiseFromDisk) SetOptimiseTokens(on); };
        Usage.Breakdown.OpenAgent = OpenSpender;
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
        var startPull = PullSettingsFirst();
        OpenWhereLast();
        if (ArtifactHost.Server is { } artifacts)
        {
            artifacts.Runs = new PluginRunner(Processes, Services.Files, Services.Clock);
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
        StartPush(NtfySettings.Load(Files, instanceFolder: Services.InstanceFolder));
        StartSync();
        WatchSynced();
        ApplyStartPull(startPull);
        WatchSettings();
        _renumbered = (scope, r) => Ui.Post(() => Renumbered(scope, r));
        CardRenumber.Renumbered += _renumbered;
        DevHooks();
    }

    readonly Action<RenumberScope, CardRenumbered> _renumbered;

    readonly Action<Notifier.Notification> _opened;
    readonly Action<string> _openArtifact;
    readonly Action<ArtifactReply>? _reply;

    public void Unhook() => Dispose();
    public void Dispose()
    {
        _toasts.Opened -= _opened;
        ArtifactHost.OpenRequested -= _openArtifact;
        CardRenumber.Renumbered -= _renumbered;
        if (ArtifactHost.Server is { } artifacts)
        {
            artifacts.Runs = new PluginRunner(new NoProcessStarter(), Services.Files, Services.Clock);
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
        foreach (var p in Projects) p.Agents?.Worktrees.Dispose();
        foreach (var p in Projects) p.Hub?.Close();
        LastOpen?.Dispose();
    }

    public RestartViewModel Restart { get; }

    public UsageViewModel Usage { get; }

    public string? SetOptimiseTokens(bool on)
    {
        Interlocked.Increment(ref _optimiseSaves);
        var why = TokenSaver.Set(on, instanceFolder: Services.InstanceFolder, files: Services.Files);
        if (Usage.OptimiseTokens != on) Usage.OptimiseTokens = on;
        SwitchAgentsToTokenSaver();
        return why;
    }

    public string? SetIdleClose(int minutes)
    {
        var why = IdleClose.Set(minutes, instanceFolder: Services.InstanceFolder, files: Services.Files);
        IdleLimitChanged();
        return why;
    }

    public string? SetMemoryHold(int percent)
    {
        var why = MemoryCharge.Set(percent, instanceFolder: Services.InstanceFolder, files: Services.Files);
        MemoryHoldChanged();
        return why;
    }

    public string? SetInstanceMax(int max)
    {
        var why = AgentCap.SetInstance(max, instanceFolder: Services.InstanceFolder, files: Services.Files);
        MemoryHoldChanged();
        return why;
    }

    void MemoryHoldChanged()
    {
        foreach (var p in Projects.ToList()) p.Agents?.CapChanged();
    }

    void IdleLimitChanged()
    {
        foreach (var a in Projects.SelectMany(p => p.Agents?.Agents ?? []).Concat(Mascot.Live()).Distinct().ToList()) a.IdleLimitChanged();
    }

    void SwitchAgentsToTokenSaver()
    {
        foreach (var a in Projects.SelectMany(p => p.Agents?.Agents ?? []).Concat(Mascot.Live()).Distinct().ToList()) a.ApplyTokenSaver();
        Mascot.RefreshSpare();
    }

    IReadOnlyList<string> BusyAgents()
    {
        static bool Busy(AgentViewModel a) => a.State is AgentState.Starting or AgentState.Working or AgentState.NeedsYou;
        return Projects.SelectMany(p => p.Agents?.Agents ?? []).Where(Busy).Select(a => $"\"{a.Name}\"")
            .Concat(Mascot.Live().Where(Busy).Select(a => $"Fettle's \"{a.Name}\""))
            .Distinct().ToList();
    }

    PluginInfo? FindPlugin(string project, string plugin)
    {
        try
        {
            return Projects.ToArray().FirstOrDefault(p => p.Config.Id == project)?.Plugins
                .FirstOrDefault(x => x.Info.Id.Equals(plugin, StringComparison.OrdinalIgnoreCase))?.Info;
        }
        catch (Exception e) when (e is InvalidOperationException or ArgumentException) { return null; }
    }

    void FromArtifact(ArtifactReply r)
    {
        var project = Projects.FirstOrDefault(p => string.Equals(p.Config.Id, r.Project, StringComparison.OrdinalIgnoreCase));
        var file = Path.Combine(ArtifactStore.Folder(r.Project, instanceFolder: Services.InstanceFolder), r.Agent, r.File);
        var title = Files.Exists(file) ? ArtifactStore.Title(file, Files) : r.File;
        if (project?.Agents?.Find(r.Agent) is not { } agent)
        {
            project?.Artifacts?.Tell($"\"{title}\" sent something, but the agent that made it is no longer listed, so it went nowhere.");
            return;
        }
        if (agent.RunningOn is { } on) { project.Artifacts?.Tell(ArtifactRefusal(title, agent, on)); return; }
        agent.Say($"From artifact \"{title}\":\n{r.Text}", $"From artifact \"{title}\" ({file}):\n{r.Text}");
        project.Artifacts?.Tell($"Sent to {agent.Name}.");
    }

    string? RefuseArtifact(ArtifactReply r)
    {
        var project = Projects.FirstOrDefault(p => string.Equals(p.Config.Id, r.Project, StringComparison.OrdinalIgnoreCase));
        if (project?.Agents?.Find(r.Agent) is not { RunningOn: { } on } agent) return null;
        var file = Path.Combine(ArtifactStore.Folder(r.Project, instanceFolder: Services.InstanceFolder), r.Agent, r.File);
        var why = ArtifactRefusal(Files.Exists(file) ? ArtifactStore.Title(file, Files) : r.File, agent, on);
        project.Artifacts?.Tell(why);
        return why;
    }

    static string ArtifactRefusal(string title, AgentViewModel agent, string on) =>
        $"\"{title}\" sent something, but {agent.Name} is {char.ToLowerInvariant(on[0])}{on[1..]}, so it wasn't sent. Send again once that turn ends, or take it over in Agents.";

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

    internal static string? ProfileJson(AgentViewModel a) => a.Profile.Length > 0 ? a.Profile : null;

    internal static System.Text.Json.Nodes.JsonObject? RunningOnJson(AgentViewModel? a) => a?.RunningMark?.ToJson();

    string CloseAgents(IReadOnlyList<string> ids)
    {
        var all = Projects.SelectMany(p => p.Agents?.Agents ?? []).ToList();
        return string.Join(Environment.NewLine, ids.Select(id => all.FirstOrDefault(a => a.Id == id) is not { } a ? $"{id}: no such agent"
            : a.CloseSession("Fettle") ? $"{id} ({a.Name}): closed" : $"{id} ({a.Name}): wasn't open"));
    }

    void OpenArtifact(string file)
    {
        if (ArtifactStore.Owner(file, Services.InstanceFolder, Files) is not { } owner) return;
        var project = Projects.FirstOrDefault(p => string.Equals(p.Config.Id, owner.Project, StringComparison.OrdinalIgnoreCase));
        if (project?.Artifacts is null) return;
        Selected = project;
        project.OpenCommand.Execute(nameof(Section.Artifacts));
        _ = project.Artifacts.Show(file);
    }

    ProjectViewModel Make(ProjectConfig p, ConsolesViewModel? consoles = null, bool opening = false)
    {
        var vm = new ProjectViewModel(Ui, p, Shell, Processes, _shells, Files, _readings, Services, consoles, opening);
        GiveLauncher(vm);
        vm.CardMaking.Before = () => Sync.BeforeCard(vm.Config.Id);
        vm.CardMaking.After = () => Sync.AfterCard(vm.Config.Id);
        if (vm.Board is { } board) board.OnScreen = () => WindowActive && vm == Selected && vm.OnBoard;
        vm.PropertyChanged += (_, e) => { if (e.PropertyName == nameof(ProjectViewModel.StatusLine) && vm == Selected) OnPropertyChanged(nameof(FooterLine)); };
        if (vm.Agents is { } diskWatch) diskWatch.PropertyChanged += (_, e) => { if (e.PropertyName == nameof(AgentsViewModel.DiskLine) && vm == Selected) OnPropertyChanged(nameof(FooterLine)); };
        if (vm.Agents is { } agents)
        {
            agents.Worktrees.WarnGb = () => WorktreeWarnGb;
            agents.Worktrees.Start();
            agents.Notify += (agent, what, detail) => Tell(vm, agent, what, detail);
            agents.AsksSettled += agent => Settle(vm.Config.Id, agent.Id);
            vm.CardNotify += (card, title, decision) => TellCard(vm, card, title, decision);
            vm.CardSettled += card => { Settle(vm.Config.Id, CardPrefix + card); PushSettled(vm, card); };
            agents.Mascot = Mascot;
        }
        if (vm.Notes is { } notes) notes.Organise = (shown, text) => Mascot?.Ask(shown, text) ?? false;
        if (vm.Docs is { } docs) docs.OpenElsewhere = full => ShowDocElsewhere(vm, full);
        vm.SyncRoundNow = () => Sync.Poke(vm.Config.Id, AutoSync.Trigger.Asked);
        vm.SyncNowAsked = () => SyncNowFor(vm);
        WatchNav(vm);
        return vm;
    }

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
        if (FindLinkedFile(path) is { } found && ShowReportFile(found)) return true;
        var order = Projects.Where(p => p == Selected).Concat(Projects.Where(p => p != Selected)).Where(p => p.Docs is not null).ToList();
        if (order.Count == 0) return false;
        string? full = null;
        if (IsAbsolute(path)) full = Path.GetFullPath(path);
        else
        {
            foreach (var p in order)
            {
                var bases = p.Config.ExistingRepos(Services.Files).Append(p.Docs!.Folder).Append(Path.GetDirectoryName(Path.GetFullPath(p.Docs.Folder)) ?? "");
                full = bases.Where(b => b.Length > 0).Select(b => Path.GetFullPath(Path.Combine(b, path.TrimStart('/')))).FirstOrDefault(Files.Exists);
                if (full is not null) break;
            }
            full ??= Path.GetFullPath(Path.Combine(order[0].Config.ExistingRepos(Services.Files).FirstOrDefault() ?? order[0].Docs!.Folder, path.TrimStart('/')));
        }
        Setup = null; ToolsPage = null; SettingsPage = null;
        var owner = order.Select(p => (p, rel: Path.GetRelativePath(Path.GetFullPath(p.Docs!.Folder), full)))
            .Where(x => x.rel != ".." && !x.rel.StartsWith(".." + Path.DirectorySeparatorChar, StringComparison.Ordinal) && !x.rel.StartsWith("../", StringComparison.Ordinal) && !Path.IsPathRooted(x.rel))
            .OrderByDescending(x => x.p.Docs!.Folder.Length).Select(x => x.p).FirstOrDefault() ?? order[0];
        Selected = owner;
        owner.OpenCommand.Execute(nameof(Section.Docs));
        owner.Docs!.Show(full);
        return true;
    }

    static bool IsAbsolute(string path) => Path.IsPathRooted(path) && path.Length > 1 && (path[1] == ':' || path[0] == '/');

    public string? FindLinkedFile(string path)
    {
        path = path.Trim().Trim('<', '>').Replace('\\', '/');
        if (path.Length == 0 || path.StartsWith("//", StringComparison.Ordinal)) return null;
        try
        {
            if (IsAbsolute(path)) return Files.Exists(path) ? Path.GetFullPath(path) : null;
            var rel = path.TrimStart('/');
            foreach (var p in Projects.Where(p => p == Selected).Concat(Projects.Where(p => p != Selected)))
            {
                var bases = p.Config.ExistingRepos(Services.Files).ToList();
                if (p.Reports is { } r) { bases.Add(Path.GetDirectoryName(Path.GetFullPath(r.Folder)) ?? ""); bases.Add(r.Folder); }
                if (p.Docs is { } d) { bases.Add(d.Folder); bases.Add(Path.GetDirectoryName(Path.GetFullPath(d.Folder)) ?? ""); }
                if (bases.Where(b => b.Length > 0).Select(b => Path.GetFullPath(Path.Combine(b, rel))).FirstOrDefault(Files.Exists) is { } full) return full;
            }
        }
        catch (Exception e) when (e is ArgumentException or NotSupportedException or IOException or UnauthorizedAccessException) { }
        return null;
    }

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
                s.Append(CultureInfo.InvariantCulture, $", agent \"{a.Name}\" (id {a.Id}{(a.CardId is { } c ? $", on card {c}" : "")}, {a.StateText}), its folder {a.Cwd}");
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
                s.Append(CultureInfo.InvariantCulture, $", context page (CLAUDE.md files and memory for {p.Config.WorkingFolder(home: Services.Home, files: Services.Files)})");
                break;
            case Section.GitHub:
                s.Append(CultureInfo.InvariantCulture, $", repos {string.Join(", ", p.Config.Repos)}");
                break;
            case Section.Preview when p.Preview is not null:
                s.Append(CultureInfo.InvariantCulture, $", showing {p.Preview.Address}");
                break;
            case Section.Terminal:
                s.Append(CultureInfo.InvariantCulture, $", consoles in {p.Config.WorkingFolder(home: Services.Home, files: Services.Files)}");
                break;
            case Section.TestRunner:
                s.Append(CultureInfo.InvariantCulture, $", test runner page: {p.TestRunner.Describe()}");
                break;
            case Section.Sync:
                s.Append($", sync of {p.SyncPanel.Folder}" + (p.LastSync is { } st ? $", {st.Text}" : "") + $" (conflicts listed in {SyncConflicts.FileIn(p.SyncPanel.Folder)})");
                break;
        }
        return s.ToString();
    }

    public void SaveAll()
    {
        RunningAgents.For(Services.InstanceFolder, Services.Files).Freeze();
        LastOpen?.Flush();
        foreach (var p in Projects) p.Agents?.SaveAll();
        Mascot.SaveAll();
        AgentStore.Flush();
        UsageMeter.Shared.Flush();
    }

    [ObservableProperty] public partial SetupViewModel? Setup { get; set; }
    [RelayCommand] void OpenSetup() => Setup = new SetupViewModel(this, InstanceConfig.Load(folder: Services.InstanceFolder, files: Services.Files));
    public void CloseSetup() => Setup = null;

    [ObservableProperty] public partial ToolsViewModel? ToolsPage { get; set; }
    [RelayCommand] void OpenTools() => ToolsPage = new ToolsViewModel(this, InstanceConfig.Load(folder: Services.InstanceFolder, files: Services.Files).ToolsOrDefaults(Services.Environment, Services.Files));
    public void CloseTools() => ToolsPage = null;

    [ObservableProperty] public partial SettingsViewModel? SettingsPage { get; set; }
    [RelayCommand] void OpenSettings() => SettingsPage = new SettingsViewModel(this);
    public void CloseSettings() => SettingsPage = null;

    public string Mark => ThemeManager.Current.Mark + " Darg";

    public string? SetTheme(Theme theme)
    {
        ThemeManager.Apply(theme);
        OnPropertyChanged(nameof(Mark));
        var settings = AppSettings.Load(instanceFolder: Services.InstanceFolder, files: Services.Files);
        settings.Theme = theme.Id;
        return settings.Save(instanceFolder: Services.InstanceFolder, files: Services.Files) is { } why ? $"Showing {theme.Name}, but couldn't save it: {why}" : null;
    }

    public string? SetMaxAgents(ProjectViewModel p, int? max)
    {
        p.Config.MaxAgents = AgentCap.Of(max);
        p.Agents?.CapChanged();
        try
        {
            var config = InstanceConfig.Load(folder: Services.InstanceFolder, files: Services.Files);
            if (config.Projects.FirstOrDefault(c => string.Equals(c.Id, p.Config.Id, StringComparison.OrdinalIgnoreCase)) is { } saved)
            {
                saved.MaxAgents = p.Config.MaxAgents;
                config.Save(folder: Services.InstanceFolder, files: Services.Files);
            }
            return null;
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException or System.Text.Json.JsonException)
        {
            return $"Couldn't save it: {e.Message}";
        }
    }

    public void MoveProject(int from, int to)
    {
        Projects.Move(from, to);
        var config = InstanceConfig.Load(folder: Services.InstanceFolder, files: Services.Files);
        var order = Projects.Select((p, i) => (p.Config.Id, i)).ToDictionary(x => x.Id, x => x.i, StringComparer.OrdinalIgnoreCase);
        config.Projects = config.Projects.OrderBy(c => order.GetValueOrDefault(c.Id, int.MaxValue)).ToList();
        try { config.Save(folder: Services.InstanceFolder, files: Services.Files); } catch (IOException) { }
        Mascot.Projects = config.Projects;
    }

    public void Apply(InstanceConfig config, bool closeSetup = true)
    {
        Swap(config.Projects);
        if (closeSetup) Setup = null;
    }

    void Swap(List<ProjectConfig> configs)
    {
        var old = Projects.ToDictionary(p => p.Config.Id, StringComparer.OrdinalIgnoreCase);
        var keep = new List<ProjectViewModel>();
        foreach (var c in configs)
        {
            if (!old.TryGetValue(c.Id, out var vm) || !SetupViewModel.SameButCap(vm.Config, c)) { keep.Add(Make(c)); continue; }
            if (vm.Config.MaxAgents != c.MaxAgents) { vm.Config.MaxAgents = c.MaxAgents; vm.Agents?.CapChanged(); }
            vm.Config.DefaultFlow = c.DefaultFlow;
            vm.Config.Sync = c.Sync;
            if (vm.Config.AutoContinue != c.AutoContinue) { vm.Config.AutoContinue = c.AutoContinue; vm.Agents?.AutoContinueChanged(); }
            vm.Config.Commits = c.Commits;
            vm.Config.FavourSonnet = c.FavourSonnet;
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

    void DevHooks()
    {
        if (Env.Variable("DARG_ADD_FOLDER") is { Length: > 0 } add)
        {
            OpenSetupCommand.Execute(null);
            Setup?.AddFolder(add);
        }
        var section = Env.Variable("DARG_SECTION");
        var prompt = Env.Variable("DARG_AGENT");
        if (!string.IsNullOrWhiteSpace(section) || !string.IsNullOrWhiteSpace(prompt)) Selected = Projects.FirstOrDefault();
        if (Selected is null) return;
        if (Enum.TryParse<Section>(section, true, out var s)) Selected.OpenCommand.Execute(s.ToString());
        if (string.IsNullOrWhiteSpace(prompt) || Selected.Agents is null) return;
        var cwd = Env.Variable("DARG_AGENT_CWD");
        if (Env.Variable("DARG_FLOW") is { Length: > 0 } flowName)
        {
            if (Selected.Agents.Flows.FirstOrDefault(f => f.Name.Equals(flowName, StringComparison.OrdinalIgnoreCase)) is { } flow)
                Selected.Agents.RunFlow(flow, prompt, ChatTitle.Guess(prompt), cwd);
            return;
        }
        Selected.Agents.Start(prompt, cwd);
    }

    public bool WindowActive
    {
        get;
        set
        {
            if (field == value) return;
            field = value;
            if (!value) { _inactiveSince = _lastLeft = LocalNow; return; }
            ShowRecap();
            _inactiveSince = null;
            SyncOnFocus();
            Selected?.Board?.SeeAttention();
        }
    }
    public event Action? BringToFront;

    public System.Collections.ObjectModel.ObservableCollection<NotificationEntry> Notifications { get; } = [];
    [ObservableProperty] public partial bool ShowNotifications { get; set; }
    [RelayCommand] void ShowChatTab() => ShowNotifications = false;
    [RelayCommand] void ShowNotificationsTab() => ShowNotifications = true;
    [RelayCommand] void ClearNotifications() { Notifications.Clear(); ShowNotifications = false; }
    [RelayCommand] void OpenNotification(NotificationEntry? n) { if (n is not null) OpenAgent(n.ProjectId, n.AgentId, n.CardId); }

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
            Notifications.Insert(0, new NotificationEntry(projectId, agentId, project, agent, what, detail, LocalNow, cardId));
            while (Notifications.Count > 100) Notifications.RemoveAt(Notifications.Count - 1);
        }
        if (Ui.CheckAccess()) Add(); else Ui.Post(Add);
    }

    DateTime? _inactiveSince;
    readonly AwayRecap _recap = new();
    readonly List<AwayRecap.Item> _heldForPush = [];
    bool _pushBatchOpen;
    public static TimeSpan PushBatch { get; set; } = TimeSpan.FromMinutes(2);

    bool Away => _inactiveSince is { } since && LocalNow - since >= AwayRecap.AwayAfter;

    bool NoteAway(string projectId, string project, string agent, string what)
    {
        if (!Away) return false;
        var item = new AwayRecap.Item(projectId, project, AwayRecap.KindOf(what), agent, LocalNow);
        _recap.Add(item);
        if (AwayRecap.IsRoutine(what)) HoldForPush(item);
        return true;
    }

    void HoldForPush(AwayRecap.Item item)
    {
        lock (_heldForPush) { _heldForPush.Add(item); if (_pushBatchOpen) return; _pushBatchOpen = true; }
        _ = Task.Delay(PushBatch, Services.Clock).ContinueWith(_ => Ui.Post(FlushPush), TaskScheduler.Default);
    }

    void FlushPush()
    {
        AwayRecap.Item[] held;
        lock (_heldForPush) { held = _heldForPush.ToArray(); _heldForPush.Clear(); _pushBatchOpen = false; }
        foreach (var (_, project, counts, _) in AwayRecap.Lines(held)) PushTell($"{project}: while you were away", "finished", counts);
    }

    void ShowRecap()
    {
        lock (_heldForPush) _heldForPush.Clear();
        if (!Away) { _recap.Take(); return; }
        var lines = AwayRecap.Lines(_recap.Take());
        foreach (var (projectId, project, counts, _) in lines)
            Log(projectId, RecapAgent, project, "", AwayRecap.Heading, counts);
        if (lines.Count > 0) { Mascot.Open = true; ShowNotifications = true; }
    }

    public const string RecapAgent = "recap";
    void Tell(ProjectViewModel project, AgentViewModel agent, string what, string detail)
    {
        var card = agent.HasCard ? agent.CardId : null;
        Log(project.Config.Id, agent.Id, project.Name, agent.Name, what, detail, card);
        var looking = WindowActive && Selected == project && project.OnAgents && project.Agents?.Shown == agent;
        using var timing = StallWatch.Shared.Section("Notifier.Show");
        if (looking) return;
        if (NoteAway(project.Config.Id, project.Name, agent.Name, what) && AwayRecap.IsRoutine(what)) return;
        if (!NotificationEntry.Pings(what)) return;
        _toasts.Show(project.Config.Id, agent.Id, NotificationEntry.HeaderFor(project.Name, agent.Name, what), project.Name, detail, NotificationEntry.Asks(what), card);
        PushTell($"{project.Name}: " + NotificationEntry.HeaderFor(project.Name, agent.Name, what), what, detail);
    }

    public const string CardPrefix = "card:";

    void TellCard(ProjectViewModel project, string card, string title, CardDecision decision)
    {
        var question = decision.Question;
        Log(project.Config.Id, CardPrefix + card, project.Name, $"{card} {title}", NotificationEntry.DecisionWaits, question);
        var looking = WindowActive && Selected == project && project.OnBoard && project.Board?.Editor?.CardId == card;
        if (looking) return;
        NoteAway(project.Config.Id, project.Name, card, NotificationEntry.DecisionWaits);
        _toasts.Show(project.Config.Id, CardPrefix + card, NotificationEntry.HeaderFor(project.Name, $"{card} {title}", NotificationEntry.DecisionWaits), project.Name, question, needsYou: true);
        PushDecision(project, card, title, decision);
    }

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

    async Task OpenReportOrCard(ProjectViewModel project, string card)
    {
        if (project.Reports is { } reports)
        {
            try { await reports.ReloadAsync(); }
            catch (Exception e) when (e is IOException or UnauthorizedAccessException) { }
            if (Selected != project) return;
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

    [ObservableProperty] public partial string Moved { get; set; } = "";

    public string FooterLine => SettingsNote.Length > 0 ? SettingsNote : LeavingNote.Length > 0 ? LeavingNote : Moved.Length > 0 ? Moved : Selected?.Agents?.DiskLine is { Length: > 0 } disk ? disk : Selected?.StatusLine ?? "";

    partial void OnMovedChanged(string value) => OnPropertyChanged(nameof(FooterLine));

    void OnSelectedChanged(ProjectViewModel? value)
    {
        if (_movedShown) Moved = "";
        SettingsNote = "";
        _movedShown = true;
        OnPropertyChanged(nameof(FooterLine));
        OnPropertyChanged(nameof(SyncLine));
        if (_confirmFor is not null && !string.Equals(_confirmFor, value?.Config.Id, StringComparison.OrdinalIgnoreCase)) CancelSync();
        foreach (var p in Projects) p.IsActive = p == value;
        OnPropertyChanged(nameof(FettleLight)); OnPropertyChanged(nameof(FettleDark));
        OnPropertyChanged(nameof(FettleShaving)); OnPropertyChanged(nameof(FettleEdge));
        Mascot?.ShowProject(value?.Config.Id);
        NoteLastOpen();
        SyncOnSwitch(value);
        SyncStatus.Project = value;
        NavMoved();
    }
}

public record NotificationEntry(string ProjectId, string AgentId, string Project, string Agent, string What, string Detail, DateTime At, string? CardId = null)
{
    public static string HeaderFor(string project, string agent, string what) =>
        string.IsNullOrWhiteSpace(agent) ? $"{project}: {what}" : $"{agent}: {what}";
    public bool IsAsk => Asks(What);
    public static bool Asks(string what) => what == "has a question" || what == DecisionWaits || what.StartsWith("wants to use ", StringComparison.Ordinal);
    public const string Finished = "finished";
    public const string Failed = "stopped with an error";
    public const string Stalled = "has gone quiet";
    public static bool Pings(string what) => Asks(what) || what == Failed || what == Stalled;
    public const string DecisionWaits = "needs your decision";
    public string Title => HeaderFor(Project, Agent, What);
    public string Sub => $"{Project} · {At:HH:mm}";
}

public enum Section { Home, Board, Notes, Docs, Design, Agents, Flows, Reports, Artifacts, Mistakes, Plugin, Context, Code, GitHub, Preview, Terminal, Sync, TestRunner }

public partial class ProjectViewModel : ObservableObject, IDisposable
{
    internal readonly IUiThread Ui;
    internal DesktopSeams Services { get; }
    DateTime LocalNow => Services.Clock.GetLocalNow().DateTime;
    public ProjectConfig Config { get; }
    public string Name => Config.Name;
    public IBrush Brush { get; }
    public IBrush LightBrush { get; }
    public IBrush DarkBrush { get; }
    public IBrush ShavingBrush { get; }
    public BoardViewModel? Board { get; }
    public NotesViewModel? Notes { get; }
    public DocsViewModel? Docs { get; }
    public DesignViewModel? Design { get; }
    public CodeViewModel? Code { get; }
    public GitHubViewModel? Hub { get; }
    public PreviewViewModel? Preview { get; }
    public AgentsViewModel? Agents { get; }
    public ConsolesViewModel? Consoles { get; }
    public ArtifactsViewModel? Artifacts { get; }
    public MistakesViewModel? Mistakes { get; }
    public IReadOnlyList<PluginSection> Plugins { get; }
    public IReadOnlyList<string> PluginProblems { get; }
    [ObservableProperty] public partial PluginSection? ShownPlugin { get; set; }
    public ContextViewModel Context { get; }
    public HomeViewModel Home { get; }
    public QueuesViewModel? Queues { get; }
    public ReportsViewModel? Reports { get; }
    public bool UsesTerminal => Consoles is not null;
    public event Action<string, string, CardDecision>? CardNotify;
    public event Action<string>? CardSettled;

    [ObservableProperty] [NotifyPropertyChangedFor(nameof(OnHome), nameof(OnBoard), nameof(OnNotes), nameof(OnDocs), nameof(OnDesign), nameof(OnAgents), nameof(OnFlows), nameof(OnReports), nameof(OnArtifacts), nameof(OnMistakes), nameof(OnPlugin), nameof(OnContext), nameof(OnCode), nameof(OnHub), nameof(OnPreview), nameof(OnTerminal), nameof(OnSync), nameof(OnTestRunner), nameof(ShowsSyncRail))]
    public partial Section Section { get; set; }
    [ObservableProperty] public partial bool TerminalStarted { get; set; }
    [ObservableProperty] public partial bool IsActive { get; set; }
    [ObservableProperty] public partial string WorktreeLine { get; set; } = "";
    CancellationTokenSource? _worktreeClear;
    partial void OnWorktreeLineChanged(string value) => OnPropertyChanged(nameof(StatusLine));
    [ObservableProperty] [NotifyPropertyChangedFor(nameof(StatusLine))] public partial string QaNote { get; set; } = "";

    public string StatusLine => WorktreeLine.Length > 0 ? WorktreeLine : $"{Name} · {Config.WorkingFolder(home: Services.Home, files: Services.Files)}" + (Board switch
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
    public bool OnPlugin => Section == Section.Plugin;
    public bool OnContext => Section == Section.Context;
    public bool OnReports => Section == Section.Reports;
    public bool OnTerminal => Section == Section.Terminal;
    public bool OnTestRunner => Section == Section.TestRunner;
    public TestRunnerViewModel TestRunner { get; }

    static Color Mix(Color a, Color b, double t) => Color.FromRgb(
        (byte)(a.R + (b.R - a.R) * t), (byte)(a.G + (b.G - a.G) * t), (byte)(a.B + (b.B - a.B) * t));

    public CardMaking CardMaking { get; }

    public IShellOpen Shell { get; }
    public IFileStore Files { get; }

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
            Board.PropertyChanged += (_, e) =>
            {
                if (e.PropertyName is nameof(BoardViewModel.SelectedBoard) or nameof(BoardViewModel.ShowingAll)) OnPropertyChanged(nameof(StatusLine));
            };
        }
        if (config.Uses(Features.Agents))
        {
            Agents = new AgentsViewModel(config, shell, fileStore, readings, services);
            Agents.ShowAgents = () => Section = Section.Agents;
            Agents.WatchDisk();
            Agents.Worktrees.Changed += () => OnPropertyChanged(nameof(StatusLine));
            Artifacts = new ArtifactsViewModel(config.Id, id => Agents.Find(id)?.Name, shell, services, ui: ui);
            Mistakes = new MistakesViewModel(MistakeLog.PathFor(config.Id, instanceFolder: Services.InstanceFolder), config.Name, shell, fileStore, ui: ui);
            if (Board is not null)
            {
                Mistakes.CardsNow = () => CardIndex.Read(fileStore, config.Boards);
                Mistakes.MakeGateCard = async gate =>
                {
                    if (Board.InboxFolder is not { } inbox) return;
                    var card = await CardMaking.Create(inbox, gate.Title, gate.Description, gate.Labels);
                    ui.Post(() => { Board.PlaceLater(inbox, card.Id); Board.ReloadAll(); });
                };
            }
            Reports = new ReportsViewModel(ReportStore.FolderFor(config.Id, instanceFolder: Services.InstanceFolder), shell, fileStore, Services.Hub, ui: ui);
            Reports.Loaded += Agents.Reported;
            Agents.Reported(ReportStore.List(Reports.Folder, fileStore));
        }
        TestRunner = new TestRunnerViewModel(config.Id, config.WorkingFolder(home: services.Home, files: services.Files), processes, services.Files, services.Clock, services.InstanceFolder, ui);
        if (Agents is not null) Agents.TestRuns = () => TestRunner.Runner;
        if (config.Uses(Features.Terminal)) Consoles = consoles ?? new ConsolesViewModel(config, shells, services, ui);
        var (plugins, problems) = PluginStore.For(config, Services.Files);
        Plugins = plugins.Select(p => new PluginSection(config.Id, p, shell, services.Clock)).ToList();
        PluginProblems = problems;
        if (config.Uses(Features.Docs) && config.Docs is { Length: > 0 } docs) Docs = new DocsViewModel(docs, shell, fileStore, ui: ui);
        if (PlanStore.FolderFor(config) is { } plans)
            Design = new DesignViewModel(config, plans, shell, fileStore, ui, Services.Environment, Services.Clock)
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
                TicketBoard = () => Board?.InboxFolder,
                Ticketed = (board, id, retitled) => Board?.PlaceLater(board, id, retitled),
                OpenTicket = id => { if (Board?.OpenById(id) == true) Section = Section.Board; },
            };
        if (config.Uses(Features.Code) && config.Repos.Count > 0) Code = new CodeViewModel(config, fileStore, Services.Clock);
        if (config.Uses(Features.GitHub) && config.Repos.Count > 0) Hub = new GitHubViewModel(config, () => Board?.Folder, shell, fileStore, Services.Hub, ui, Services.Clock) { CardMaking = CardMaking };
        if (config.Uses(Features.Preview) && Core.Projects.Preview.For(config, home: Services.Home, Services.Files) is { } preview) Preview = new PreviewViewModel(preview, shell, processes, Services.Network, Services.Environment, ui, Services.Clock);
        Home = new HomeViewModel(this);
        _ = Home.Load();
        if (Board is not null && Agents is not null)
        {
            Board.AgentFor = Agents.ForCard;
            Board.CardAgents = id => Agents.Agents.Where(a => a.CardId == id).ToList();
            Board.QaRunning = Agents.QaRunningFor;
            Agents.CardAgentChanged += a => { Board.StatesChanged(); Board.CardAgentChanged(a.CardId!); };
            Agents.DoneCardIds = Board.DoneCardIds;
            Agents.CardBoards = Board.CardBoards;
            Agents.CardFromLastRead = Board.CardFromLastRead;
            Agents.BoardsRead = () => Board.BoardsRead;
            Board.Reloaded += Agents.RefreshCards;
            Board.Reloaded += () => { if (OnDesign) Design?.Reload(); };
            Reports!.StoryMap = Board.CardBoards;
            Reports.Reload();
            Reports!.OpenCard = id => { if (!Board.OpenById(id)) return false; Section = Section.Board; return true; };
            Agents.OpenCard = Reports.OpenCard;
            Agents.CardStillWorked = Board.StillWorked;
            Agents.RefreshCards();
            string? AtWork(Card card) => Agents.Agents.Where(a => a.CardId == card.Id && a.State is AgentState.Starting or AgentState.Working)
                .Select(a => a.Purpose ?? "").OrderBy(p => p == AgentPurposes.Qa).Cast<string?>().FirstOrDefault();
            Task InBackground(Action write) => Task.Run(() => { try { write(); } catch (Exception e) when (e is IOException or UnauthorizedAccessException) { } });
            Board.NeedsAttention = (card, file) =>
            {
                var folder = Reports!.Folder; var repo = CardFolder(card);
                InBackground(() => ReportFlow.EnteredAttention(Files, folder, card, file, repo, LocalNow));
                DecisionOnLanding(card, file);
            };
            void DecisionOnLanding(Card card, string file)
            {
                var mover = Agents.Agents.Where(a => a.CardId == card.Id).MaxBy(a => a.Created);
                if (mover is not null) Agents.Hold(mover);
                AfterTurn(mover, () => Check(nudged: false));
                void Check(bool nudged)
                {
                    var asking = false;
                    try { asking = Ask(nudged); }
                    finally { if (!asking) Agents.Release(mover); }
                }
                bool Ask(bool nudged)
                {
                    if (!Board.CardInAttention(card.Id)) return false;
                    var column = AttentionColumn.Find(Board.Columns) ?? BoardStore.AttentionName;
                    string text;
                    try { text = Files.ReadAllText(file); } catch (Exception e) when (e is IOException or UnauthorizedAccessException) { return false; }
                    if (CardDecision.Read(text) is { Valid: true } d) { DecisionWaits(card, d); return false; }
                    if (!nudged && mover is not null && Agents.Find(mover.Id) is not null && mover.SessionId is not null)
                    {
                        mover.Say($"Darg: {card.Id} landed in {column} with no decision. Asked for one.", CardDecision.Nudge(card, file, column));
                        AfterTurn(mover, () => Check(nudged: true));
                        return true;
                    }
                    _ = Task.Run(async () =>
                    {
                        var draft = await CardDecision.Draft(card, text, column, launcher: Agents?.Launcher, time: Services.Clock);
                        if (draft is null) return;
                        Ui.Post(() =>
                        {
                            try
                            {
                                if (!Board.CardInAttention(card.Id) || CardDecision.Read(Files.ReadAllText(file)) is { Valid: true }) return;
                                draft.WriteTo(Files, file);
                            }
                            catch (Exception e) when (e is IOException or UnauthorizedAccessException) { return; }
                            DecisionWaits(card, draft);
                        });
                    });
                    return false;
                }
            }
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
            Board.DecisionToAgent = (card, file, decision, answer, notes) =>
            {
                var asker = Agents.AskerOf(card.Id, decision.AgentId);
                if (asker is not null && asker.SessionId is not null)
                {
                    var message = CardDecision.AnswerMessage(card, decision, answer, notes);
                    AfterTurn(asker, () => asker.Say(message, message));
                    return;
                }
                var id = AgentsViewModel.NewId();
                var prompt = CardDecision.AnswerPreface(decision, answer, notes) + Environment.NewLine + Environment.NewLine + CardPrompt(card, file, [], id);
                Watch(Agents.Start(prompt, CardFolder(card), cardId: card.Id, name: $"{card.Id} {card.Title} (answered)", job: CardJob(card), id: id, purpose: AgentPurposes.Work));
            };
            Board.DecisionRefusal = (card, decision) => Agents.AskerOf(card.Id, decision.AgentId)?.RunningOn is { } on
                ? $"Not answered: the agent that asked is {char.ToLowerInvariant(on[0])}{on[1..]}. Answer once that turn ends, or take it over in Agents." : null;
            Board.DecisionRun = (card, file, label) =>
            {
                string text;
                try { text = Files.ReadAllText(file); }
                catch (Exception e) when (e is IOException or UnauthorizedAccessException) { return $"Couldn't read {card.Id}'s card: {e.Message}"; }
                if (WorktreeDecisions.PathIn(text) is null) return $"{card.Id} names no worktree for Darg to act on.";
                var busy = Agents.BusyCards();
                if (WorktreeDecisions.Refusal(Files, text, label, busy.Contains) is { } no) return no;
                _ = Task.Run(() =>
                {
                    (bool Ok, string Text) ran;
                    try { ran = WorktreeDecisions.Answer(Files, text, label, Agents.BusyCards().Contains); }
                    catch (Exception e) { ran = (false, e.Message); }
                    Ui.Post(() =>
                    {
                        Board.Status = ran.Ok ? $"{card.Id}: {ran.Text}" : $"{card.Id}: {label} didn't run: {ran.Text} Darg asks again once it has sat idle.";
                        Agents.Worktrees.Note = Board.Status;
                    });
                });
                return null;
            };
            Agents.Worktrees.Ask = async works =>
            {
                if (Board?.InboxFolder is not { } inbox || Config.Boards is not { } boards) return;
                var board = Path.GetFileName(inbox.TrimEnd('\\', '/'));
                var made = await CardMaking.Run(() => WorktreeDecisions.Make(Files, boards, board, works, Services.Clock.GetLocalNow().DateTime));
                if (made.Count > 0) Ui.Post(() => Board.ReloadAll());
            };
            Board.DecisionSettled = (card, decision, notes) =>
            {
                Reports!.SettledFromBoard(card, decision, notes);
                CardSettled?.Invoke(card);
                var how = decision == DecisionReport.Approved ? "approved, moved to done" : decision == DecisionReport.SentBack ? "sent back" : "answered";
                foreach (var a in Agents.Agents) a.CloseDecision(card, $"Settled on the card: {how}");
            };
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
                InBackground(() => ReportFlow.EnteredQa(Files, folder, card, file, repo, LocalNow, agent));
            };
            Board.EnteredDone = (card, file) =>
            {
                var folder = Reports!.Folder; var repo = CardFolder(card); var agent = AtWork(card); var docs = Config.Docs;
                InBackground(() => ReportFlow.EnteredDone(Files, folder, card, file, repo, LocalNow, agent, docs))
                    .ContinueWith(_ => Ui.Post(() => Agents.CardFinished(card.Id)), TaskScheduler.Default);
            };
            Board.ReportFor = id => Reports!.LatestFor(id);
            Board.OpenReport = file => { _ = Reports!.Show(file); Section = Section.Reports; };
            Reports!.ApproveCard = Board.Approve;
            Reports.CleanUpDone = () =>
            {
                var (archived, written) = DecisionReport.CleanUp(Files, Reports.Folder, Board.DoneCards(), CardFolder, LocalNow, Config.Docs);
                var forgotten = Agents.ClearDoneCards(Board.DoneCards(completedToo: true).Select(d => d.Card.Id));
                return archived == 0 && written == 0 && forgotten == 0 ? "Nothing to clean up: no done card has a QA report left in the list, a missing done report or an agent."
                    : $"Cleaned up: {archived} QA {(archived == 1 ? "report" : "reports")} archived, {written} done {(written == 1 ? "report" : "reports")} written, " +
                      $"{forgotten} {(forgotten == 1 ? "agent" : "agents")} on done cards forgotten.";
            };
            Board.Approved = Reports.ApprovedFromBoard;
            Reports.SendCardBack = Board.SendBackById;
            Agents.WorktreeNote = note =>
            {
                WorktreeLine = note;
                _worktreeClear?.Cancel();
                _worktreeClear?.Dispose();
                var clear = _worktreeClear = new CancellationTokenSource();
                _ = Task.Delay(TimeSpan.FromSeconds(45), Services.Clock, clear.Token).ContinueWith(_ => Ui.Post(() => { if (WorktreeLine == note) WorktreeLine = ""; }),
                    CancellationToken.None, TaskContinuationOptions.OnlyOnRanToCompletion, TaskScheduler.Default);
            };
            Agents.Forgotten += a => { if (a.CardId is { } card) Board.AgentGone(card); };
            Agents.QaWorktreesKept += note => { QaNote = note; };
            Board.OpenAgent = a => { Agents.Selected = a; Section = Section.Agents; };
            Board.StartAgent = (prompt, cwd, name, dirs) => { Agents.Start(prompt, cwd, name: name, dirs: dirs); Section = Section.Agents; };
            string CardPrompt(Card card, string file, IReadOnlyList<string> alongside, string? agentId = null, string? finishWith = null)
            {
                using var timing = StallWatch.Shared.Section("CardPrompt");
                var folder = CardFolder(card);
                var busy = Agents.Agents
                    .Where(x => x.State is AgentState.Starting or AgentState.Working or AgentState.NeedsYou && SameFolder(x.Cwd, folder))
                    .Select(x => x.CardId ?? $"\"{x.Name}\"");
                var others = alongside.Concat(busy).Where(x => x != card.Id).Distinct().ToList();
                var repo = Files.DirectoryExists(Path.Combine(folder, ".git")) || Files.Exists(Path.Combine(folder, ".git")) ? folder : null;
                var commits = Core.Projects.Commits.For(Config, folder) is { } rule ? Core.Projects.Commits.Describe(rule, folder) : null;
                var finish = finishWith ?? ReportStore.Rules(Reports!.Folder, card, BoardColumns.Qa(Board.Columns), agentId, AttentionColumn.Find(Board.Columns));
                var reports = Reports.Folder;
                IReadOnlyList<string> blockers;
                using (StallWatch.Shared.Section("CardPrompt.Blockers"))
                    blockers = !card.HasBlockers ? [] : BlockedStart.PromptLines(
                        Blockers.Of(card, Board.BlockIndex()),
                        id => CardIndex.ReportsFor(Files, reports, id).FirstOrDefault()?.File is { } f ? Path.GetFullPath(f).Replace('\\', '/') : null);
                IReadOnlyList<string>? plan;
                using (StallWatch.Shared.Section("CardPrompt.Plan"))
                    plan = PlanStore.FolderFor(Config) is { } pf && PlanRules.PlanOf(PlanStore.ListKept(pf, Files), card.Id) is { } pd ? PlanRules.Prompt(pd.File, card.Id, Files) : null;
                return AgentsViewModel.CardPrompt(Name, card, file, others, repo, commits, finish, blockers, plan, Config.Id);
            }
            static AgentJob CardJob(Card card) => new(JobKinds.Card, $"{card.Title}\n\n{card.Description}".Trim(), card.Type, card.Labels);
            void Watch(AgentViewModel a) =>
                a.PropertyChanged += (_, e) => { if (e.PropertyName == nameof(AgentViewModel.State) && a.State == AgentState.Exited) Board.ReloadAll(); };
            Board.WorkOn = (card, file, alongside, show, profile) =>
            {
                using var timing = StallWatch.Shared.Section("Board.WorkOn");
                var id = AgentsViewModel.NewId();
                var inQa = Board.InQa(card);
                var purpose = inQa ? AgentPurposes.Qa : Board.InRework(card) ? AgentPurposes.Rework : AgentPurposes.Work;
                Watch(Agents.Start(inQa ? ReportStore.CheckPrompt(Name, card, file, QaWorktrees.FolderFor(CardFolder(card), id), Config.Id, VerifySkillsFor(card)) : CardPrompt(card, file, alongside, id), CardFolder(card), cardId: card.Id, name: $"{card.Id} {card.Title}", job: CardJob(card) with { Profile = profile }, id: id, purpose: purpose));
                if (show) Section = Section.Agents;
            };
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
            Board.RunQa = (card, file) =>
            {
                if (Agents.QaRunningFor(card.Id)) return;
                var id = AgentsViewModel.NewId();
                var repo = CardFolder(card);
                var weakening = TestWeakening.Section(TestWeakening.Read(GitRunner.Default, repo, card.Id, CardBranch.Of(card)));
                Watch(Agents.Start(ReportStore.QaRunPrompt(Name, card, file, Board.Columns.LastOrDefault()?.Name, AttentionColumn.Find(Board.Columns), BoardColumns.Rework(Board.Columns), QaWorktrees.FolderFor(repo, id), Config.Id, VerifySkillsFor(card), weakening), repo, cardId: card.Id, name: $"{card.Id} {card.Title} (QA)", job: CardJob(card), id: id, purpose: AgentPurposes.Qa));
                if (Agents.Find(id) is { } qa) ReloadWhenBusyFlips(qa);
                Board.ReloadAll();
            };
            void QaAfterRework(Card card, string file)
            {
                var last = Agents.Agents.Where(a => a.CardId == card.Id).MaxBy(a => a.Created);
                if (last is not { Purpose: AgentPurposes.Rework }) return;
                static bool Busy(AgentViewModel a) => a.State is AgentState.Starting or AgentState.Working or AgentState.NeedsYou;
                void Go() { if (Board.CardInQa(card.Id) && Board.QaRefusal(card.Id) is null) Board.RunQa?.Invoke(card, file); }
                if (!Busy(last)) { Go(); return; }
                System.ComponentModel.PropertyChangedEventHandler? ended = null;
                ended = (_, e) =>
                {
                    if (e.PropertyName != nameof(AgentViewModel.State) || Busy(last)) return;
                    last.PropertyChanged -= ended;
                    Ui.Post(Go);
                };
                last.PropertyChanged += ended;
            }
            Board.Rework = (card, file, notes) =>
            {
                var id = AgentsViewModel.NewId();
                var failed = 1;
                try { failed = QaNotes.Count(Files.ReadAllText(file)); } catch (IOException) { failed = 1; }
                var prompt = ReportStore.ReworkPreface(notes, failed) +Environment.NewLine + Environment.NewLine + CardPrompt(card, file, [], id);
                Watch(Agents.Start(prompt, CardFolder(card), cardId: card.Id, name: $"{card.Id} {card.Title} (sent back)", job: CardJob(card), id: id, purpose: AgentPurposes.Rework));
            };
            Board.Improve = (card, file) =>
            {
                var folder = Path.GetDirectoryName(file)!;
                var commits = Core.Projects.Commits.For(Config, folder) is { } rule ? Core.Projects.Commits.Describe(rule, folder) : null;
                var prompt = CardImprover.Prompt(Name, card, file, CardImprover.NoteFile(Config.NotesFolder(), card.Description, Files), commits);
                var improver = Agents.Start(prompt, CardFolder(card), cardId: card.Id, name: $"Improve {card.Id} {card.Title}", job: CardJob(card), purpose: AgentPurposes.Improve);
                ReloadWhenBusyFlips(improver);
                Board.ReloadAll();
            };
            Queues = new QueuesViewModel(config, Agents, fileStore, opening: opening)
            {
                Start = id => Board.StartQueued(id), StartWith = Board.StartQueued, Categorise = Board.PlaceQueued, Changed = Board.ReloadAll,
                TileFor = Board.LaneTile, OpenCard = id => Board.OpenById(id),
            };
            Board.Queues = Queues;
            Agents.QueueOf = Queues.QueueOf;
            Queues.Showing = () => Board.ShowingAll ? null : Board.Rows.Select(r => r.SelectedBoard).OfType<string>().ToList();
            Queues.ShowingChanged();
            Board.Reloaded += Queues.Look;
            Agents.CardAgentChanged += a => Queues.AgentChanged(a.CardId);
            Agents.Forgotten += a => Queues.AgentChanged(a.CardId);
            Board.Flows = () => Agents.Flows;
            Board.RunFlow = (card, file, flow, show) =>
            {
                Agents.ReloadFlows();
                var current = Agents.Flows.FirstOrDefault(f => f.Name == flow.Name) ?? flow;
                var finish = current.DoneOnPass ? FlowStore.CardFinish(current) : null;
                var run = Agents.RunFlow(current, CardPrompt(card, file, [], finishWith: finish), $"{card.Id} {card.Title}", cwd: CardFolder(card), cardId: card.Id, job: CardJob(card), branch: CardBranch.Of(card));
                run.PropertyChanged += (_, e) => { if (e.PropertyName == nameof(FlowRun.Status)) Board.ReloadAll(); };
                run.Finished += (last, _, ok) =>
                {
                    if (run.Inconclusive is { } report) FlowInconclusive(card.Id, current, run, last, report);
                    else if (current.DoneOnPass && ok) FlowDone(card, current, run, last);
                };
                if (show) Section = Section.Agents;
            };
            Board.ReloadAll();
        }
    }

    void FlowDone(Card card, Flow flow, FlowRun run, AgentViewModel? last)
    {
        var cardId = card.Id;
        var boards = Config.Boards;
        var reports = Reports?.Folder; var repo = CardFolder(card); var now = LocalNow;
        var qaMessage = flow.Stages.Count > 0 && flow.Stages[^1].Checks ? last?.LastReply() : null;
        var qaAgent = last?.Name ?? "";
        run.Finishing = true;
        Task.Run(() =>
        {
            if (boards is null || CardIndex.Find(Files, boards, cardId) is not { } found) return (Said: $"no board has {cardId} now to move to done", Ok: false);
            if (found.Done) return (Said: "", Ok: true);
            if (reports is not null && qaMessage is not null)
            {
                try { DecisionReport.WriteFlowQa(Files, reports, card, repo, now, qaAgent, qaMessage); }
                catch (Exception e) when (e is IOException or UnauthorizedAccessException) { }
            }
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
            Board?.ReloadAll();
            Queues?.AgentChanged(cardId);
        }), TaskScheduler.Default);
    }

    void FlowInconclusive(string cardId, Flow flow, FlowRun run, AgentViewModel? last, string report)
    {
        var boards = Config.Boards;
        var checker = flow.Stages.LastOrDefault(s => s.Checks)?.Role ?? "checker";
        var when = Services.Clock.GetLocalNow().DateTime;
        run.Finishing = true;
        Task.Run(() =>
        {
            if (boards is null || CardIndex.Find(Files, boards, cardId) is not { } found) return $"no board has {cardId} now to move to For Human Attention";
            if (found.Done || found.InAttention) return "";
            if (CardDecision.Read(Files.ReadAllText(found.File)) is not { Valid: true })
                CardDecision.ForInconclusive(checker, report, when).WriteTo(Files, found.File);
            return null;
        }).ContinueWith(t => Ui.Post(() =>
        {
            string? problem = t.IsFaulted ? $"{cardId}'s decision couldn't be written: {t.Exception!.GetBaseException().Message}" : t.Result;
            if (problem is null) problem = Board!.ToAttentionById(cardId);
            if (problem is { Length: > 0 })
            {
                last?.AddNote($"{flow.Name}: the {checker} couldn't check it, but {problem}", true);
                run.Status = $"{flow.Name}: the {checker} couldn't check it, but {problem}";
            }
            else if (problem is null) last?.AddNote($"{flow.Name}: the {checker} couldn't check it (INCONCLUSIVE); {cardId} is in For Human Attention with a decision for you.");
            run.Finishing = false;
            Board?.ReloadAll();
            Queues?.AgentChanged(cardId);
        }), TaskScheduler.Default);
    }

    internal static TimeSpan FlowDoneWithin = TimeSpan.FromSeconds(10);

    IReadOnlyList<string> VerifySkillsFor(Card card) => VerifySkills.Find(Services.Files, Config.Repos.Append(CardFolder(card)));

    string CardFolder(Card card) =>Config.RepoFor(card.Labels, card.Description, Services.Files) ?? Config.WorkingFolder(home: Services.Home, files: Services.Files);

    static bool SameFolder(string a, string b) =>
        string.Equals(Path.GetFullPath(a).TrimEnd('\\', '/'), Path.GetFullPath(b).TrimEnd('\\', '/'), StringComparison.OrdinalIgnoreCase);

    partial void OnIsActiveChanged(bool value) { if (value && OnHome) _ = Home.Load(); if (value) Board?.SeeAttention(); }

    partial void OnSectionChanged(Section value)
    {
        if (value == Section.Board) Board?.SeeAttention();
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
        if (value == Section.TestRunner) TestRunner.Show();
    }

    [RelayCommand]
    public void OpenPlugin(PluginSection plugin)
    {
        if (!Plugins.Contains(plugin)) return;
        ShownPlugin = plugin;
        if (Section == Section.Plugin) foreach (var p in Plugins) p.Showing = p == plugin;
        else Section = Section.Plugin;
    }

    [RelayCommand]
    void Open(string section)
    {
        var s = Enum.Parse<Section>(section);
        if (Has(s)) Section = s;
    }

    public bool Has(Section s) => s switch
    {
        Section.Home => true, Section.Context => true, Section.Board => Board is not null, Section.Notes => Notes is not null, Section.Docs => Docs is not null, Section.Design => Design is not null, Section.Agents => Agents is not null, Section.Flows => Agents is not null, Section.Artifacts => Artifacts is not null, Section.Mistakes => Mistakes is not null, Section.Plugin => ShownPlugin is not null, Section.Reports => Reports is not null,
        Section.Code => Code is not null, Section.GitHub => Hub is not null, Section.Preview => Preview is not null, Section.Sync => true, Section.TestRunner => true, _ => Consoles is not null,
    };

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
        TestRunner.Dispose();
        Reports?.Dispose();
        Preview?.Close();
        Hub?.Close();
    }
}
