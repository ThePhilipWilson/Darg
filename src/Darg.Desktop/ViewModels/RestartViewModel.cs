using Avalonia.Controls.ApplicationLifetimes;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using Darg.Core;

namespace Darg.Desktop.ViewModels;

public partial class RestartViewModel : ObservableObject
{
    readonly Func<IReadOnlyList<string>> _busyAgents;
    readonly IProcessStarter _processes;
    readonly Action _saveAll;

    public Func<Task>? PushFirst { get; set; }

    public Action<string>? NoteExit { get; set; }
    readonly string _install;
    readonly DesktopSeams _services;
    string FailedFile => Path.Combine(_services.InstanceFolder, "update-failed.txt");
    string HelperFile => Path.Combine(_services.InstanceFolder, "restart.ps1");

    public string? Source { get; }
    public bool CanUpdate => Source is not null && Live is null;
    public LiveCopy? Live { get; }
    public bool IsLive => Live is not null;

    public string CopyName => Live is not null ? "live" : Source is not null ? "installed" : "debug";
    public string HeaderTip => Live is { } live
        ? $"The live copy, running under dotnet watch from {live.Tree}: Pull in takes {live.Branch}'s new commits while it runs."
        : Source is { } repo
        ? $"The installed copy, from {_install}. It doesn't hot reload: what lands in {repo} reaches it only through Update, which restarts it "
          + "(work agents on cards carry on by themselves afterwards). tools/live.ps1 runs the live copy, which takes changes while it runs."
          + (Built ? " An update is built: restart into it when you're ready." : HasChanges == true ? $" {repo} has changes this copy doesn't." : "")
        : $"A debug copy, from {_install}: it doesn't hot reload or update itself; it can only restart into the same build.";
    [ObservableProperty] [NotifyPropertyChangedFor(nameof(SourceNote), nameof(PullInLabel), nameof(CanPullIn), nameof(HeaderLabel))] public partial int? Behind { get; set; }
    public bool CanPullIn => Behind > 0;
    public string PullInLabel => Behind is not > 0 || Live is null ? "Up to date"
        : Armed ? "Pull in anyway" : $"Pull in {(Behind == 1 ? "1 commit" : $"{Behind} commits")} from {Live.Branch}";
    [ObservableProperty] [NotifyPropertyChangedFor(nameof(SourceNote), nameof(UpdateLabel), nameof(HeaderLabel), nameof(HeaderTip))] public partial bool? HasChanges { get; set; }
    public string SourceNote => Live is { } live
        ? $"A live copy, running under dotnet watch from {live.Tree}. " + (Behind switch
        {
            0 => $"It has everything on {live.Branch}.",
            null => $"git couldn't say whether {live.Branch} has moved on.",
            _ => $"{live.Branch} has moved on: Pull in applies it while Darg runs.",
        }) + " An edit hot reload can't take makes dotnet watch close and reopen Darg, which stops agents mid-turn."
        : Source is not { } repo
        ? "This copy wasn't installed by tools/publish.ps1, so it can restart but not update itself."
        : "The installed copy: it doesn't hot reload, so changes reach it only through Update. " + (Built ? (StaleBuild
            ? $"{repo} has changed since the update was built. Rebuild to take those changes in too, or restart into the build you have."
            : $"The update is built from {repo} as it is now.")
        : HasChanges switch
        {
            false => $"Nothing to update: {repo} hasn't changed since this copy was built.",
            true => $"{repo} has changes this copy doesn't. Update builds it as it is on disk now (uncommitted changes too), while you carry on. Restarting into it closes and reopens Darg.",
            _ => $"Update builds {repo} as it is on disk now (uncommitted changes too), while you carry on. Restarting into it closes and reopens Darg. (This copy predates update checking, so it can't say whether anything changed.)",
        });

    [ObservableProperty] [NotifyPropertyChangedFor(nameof(UpdateLabel), nameof(HeaderLabel))] public partial bool Building { get; set; }
    [ObservableProperty] [NotifyPropertyChangedFor(nameof(UpdateLabel), nameof(HeaderLabel), nameof(SourceNote), nameof(CanUseBuilt), nameof(HeaderTip))] public partial bool Built { get; set; }
    [ObservableProperty] [NotifyPropertyChangedFor(nameof(UpdateLabel), nameof(HeaderLabel), nameof(SourceNote), nameof(CanUseBuilt))] public partial bool StaleBuild { get; set; }
    public bool CanUseBuilt => Built && StaleBuild;
    [ObservableProperty] public partial string Status { get; set; } = "";
    [ObservableProperty] [NotifyPropertyChangedFor(nameof(HasFailure), nameof(HeaderLabel))] public partial string Failure { get; set; } = "";
    public bool HasFailure => Failure.Length > 0;
    [ObservableProperty] [NotifyPropertyChangedFor(nameof(HasWarning))] public partial string Warning { get; set; } = "";
    public bool HasWarning => Warning.Length > 0;
    [ObservableProperty] [NotifyPropertyChangedFor(nameof(RestartLabel), nameof(UpdateLabel), nameof(UseBuiltLabel), nameof(PullInLabel))] public partial bool Armed { get; set; }

    public string RestartLabel => Armed ? "Restart anyway" : "Restart";
    public string UpdateLabel => Building ? "Building…"
        : Built ? (StaleBuild ? "Rebuild" : Armed ? "Restart into it anyway" : "Restart into the new build")
        : (HasChanges == false ? "Rebuild and restart anyway" : "Update and restart");
    public string UseBuiltLabel => Armed ? "Use it anyway" : "Use last build";
    public string HeaderLabel => Live is not null ? (HasFailure ? "⟳ live !" : Behind > 0 ? "⟳ live •" : "⟳ live")
        : Source is null ? "⟳ debug"
        : Building ? "⟳ installed · building…" : Built ? (StaleBuild ? "⟳ installed · update ready •" : "⟳ installed · update ready")
        : HasFailure ? "⟳ installed !" : HasChanges == true ? "⟳ installed •" : "⟳ installed";

    readonly IUiThread _ui;
    public RestartViewModel(DesktopSeams services, Func<IReadOnlyList<string>> busyAgents, Action saveAll, IProcessStarter processes, string? install = null, LiveCopy? live = null,
        RebuildSetup? rebuild = null, IUiThread? ui = null)
    {
        _ui = ui ?? UiThreads.Real;
        _services = services;
        _started = services.Clock.GetLocalNow().DateTime;
        _processes = processes;
        _busyAgents = busyAgents;
        _saveAll = saveAll;
        _install = install ?? Updater.InstallFolder;
        Source = Updater.SourceRepo(services.Files, _install);
        Live = install is null ? LiveCopy.FromEnvironment(services.Environment) : live;
        if (Live is { } l) Behind = l.Behind();
        else if (Source is { } repo) HasChanges = Updater.HasChanges(services.Files, repo, _install);
        try { if (services.Files.Exists(FailedFile)) Failure = services.Files.ReadAllText(FailedFile).Trim(); }
        catch (IOException) { }
        if (install is null && Live is null && Source is not null)
        {
            var timer = new Avalonia.Threading.DispatcherTimer { Interval = TimeSpan.FromMinutes(1) };
            timer.Tick += async (_, _) => await CheckSource();
            timer.Start();
        }
        _rebuild = rebuild ?? (install is null && Live is not null
            ? new RebuildSetup(() => InstalledCopy.Folder(services.Installed), InstalledRebuild.LogFile(services.InstanceFolder), AppSettings.Load(services.InstanceFolder, services.Files).InstalledRebuildMinutes) : null);
        if (_rebuild is not null)
        {
            var looks = InstalledRebuild.Read(services.Files, _rebuild.Log);
            LastLook = looks.LastOrDefault();
            LastRebuilt = looks.LastOrDefault(r => r.Outcome == InstalledRebuild.Outcome.Rebuilt);
            if (rebuild is null)
            {
                var timer = new Avalonia.Threading.DispatcherTimer { Interval = TimeSpan.FromMinutes(1) };
                timer.Tick += async (_, _) => await RebuildTick(services.Clock.GetLocalNow().DateTime);
                timer.Start();
            }
        }
    }

    public sealed record RebuildSetup(Func<string?> Install, string Log, int Minutes, Func<string, bool>? InUse = null,
        Func<string, string, Action<string>?, CancellationToken, Task<string?>>? Build = null);

    readonly RebuildSetup? _rebuild;
    readonly DateTime _started;
    public bool RebuildsInstalled => _rebuild is not null;
    [ObservableProperty] [NotifyPropertyChangedFor(nameof(RebuildNote))] public partial InstalledRebuild.Result? LastLook { get; set; }
    [ObservableProperty] [NotifyPropertyChangedFor(nameof(RebuildNote))] public partial InstalledRebuild.Result? LastRebuilt { get; set; }
    [ObservableProperty] [NotifyPropertyChangedFor(nameof(RebuildNote), nameof(RebuildNowLabel))] public partial bool Rebuilding { get; set; }
    public string RebuildNowLabel => Rebuilding ? "Rebuilding installed…" : "Rebuild installed now";

    public DateTime? RebuildDue => _rebuild is { } r ? InstalledRebuild.Due(LastLook, _started, r.Minutes) : null;

    public string RebuildNote
    {
        get
        {
            if (_rebuild is not { } r) return "";
            var text = r.Minutes <= 0
                ? "Rebuilding the installed copy on a schedule is off (installedRebuildMinutes in settings.json)."
                : $"The installed copy is rebuilt from its repo every {Every(r.Minutes)} while this live copy runs, when the repo has changed "
                  + "and the installed copy isn't open.";
            if (Rebuilding) return text + " Rebuilding it now…";
            if (LastLook is { } last)
            {
                text += $" Last look {When(last.At)}: {last.Said}";
                if (last.Outcome == InstalledRebuild.Outcome.Failed) text += $" ({Cut(last.Text, 240)})";
                text += ".";
                if (last.Outcome != InstalledRebuild.Outcome.Rebuilt)
                    text += LastRebuilt is { } built ? $" Last rebuilt {When(built.At)}." : " Not rebuilt yet.";
            }
            if (RebuildDue is { } due) text += $" Next look {When(due)}.";
            return text + " Each look is a line in installed-rebuild.log beside instance.json.";
        }
    }

    static string Every(int minutes) => minutes % 60 == 0 ? (minutes == 60 ? "hour" : $"{minutes / 60} hours") : $"{minutes} min";
    static string When(DateTime at) => at.Date == DateTime.Today ? $"at {at:HH:mm}" : $"on {at:d MMM} at {at:HH:mm}";
    static string Cut(string s, int max) => s.Length <= max ? s : s[..max] + "…";

    public async Task RebuildTick(DateTime now)
    {
        if (_rebuild is null || Rebuilding || RebuildDue is not { } due || now < due) return;
        await RebuildNow();
    }

    [RelayCommand]
    public async Task RebuildNow()
    {
        if (_rebuild is not { } r || Rebuilding) return;
        Rebuilding = true;
        try
        {
            var result = await Task.Run(() => InstalledRebuild.Run(r.Install(), _services.Files, _services.Environment, _services.Clock, r.Log, r.InUse, r.Build, processes: _processes));
            LastLook = result;
            if (result.Outcome == InstalledRebuild.Outcome.Rebuilt) LastRebuilt = result;
        }
        finally { Rebuilding = false; }
    }

    public async Task CheckSource()
    {
        if (Live is not null || Source is not { } repo || Building || Built) return;
        var changed = await Task.Run(() => Updater.HasChanges(_services.Files, repo, _install));
        if (!Building && !Built) HasChanges = changed;
    }

    public void Refresh()
    {
        Armed = false;
        if (Live is { } live) Behind = live.Behind();
        else if (!Building && Source is { } repo)
        {
            if (Built) StaleBuild = Updater.StagedBuildIsStale(_services.Files, repo, _install);
            else HasChanges = Updater.HasChanges(_services.Files, repo, _install);
        }
        var busy = _busyAgents();
        Warning = busy.Count == 0 ? "" :
            $"{Plural(busy.Count, "agent is", "agents are")} mid-turn: {string.Join(", ", busy)}. Restarting stops {(busy.Count == 1 ? "it" : "them")}. " +
            RestartNote;
    }

    public const string RestartNote = "Work agents on cards carry on by themselves once Darg is back; chats come back saved, to carry on with a message; "
        + "a QA or Improve run ends and needs starting again.";

    static string Plural(int n, string one, string many) => n == 1 ? $"1 {one}" : $"{n} {many}";

    [RelayCommand]
    Task Restart() => Go(staging: null);

    [RelayCommand]
    async Task Update()
    {
        if (Building || Source is null) return;
        if (Built && !StaleBuild) { await Go(Updater.StagingFolder(_install)); return; }
        Built = false; StaleBuild = false;
        Building = true; Failure = ""; Status = $"Building from {Source}…";
        Forget();
        string? error;
        try
        {
            error = await Updater.Build(_processes, _services.Environment, _services.Files, Source, _install,
                line => _ui.Post(() => { if (Building) Status = line; }));
        }
        catch (Exception e) { error = e.Message; }
        Building = false;
        if (error is not null) { Failure = error; Status = ""; return; }
        Built = true;
        Status = "Built. Restart into it when you're ready; nothing has changed until then.";
        Refresh();
    }

    [RelayCommand]
    async Task PullIn()
    {
        if (Live is not { } live || Building) return;
        if (!Armed) { Refresh(); if (HasWarning && Behind > 0) { Armed = true; return; } }
        Armed = false; Building = true; Failure = ""; Status = $"Pulling in {live.Branch}…";
        string? error;
        try { error = await Task.Run(live.PullIn); }
        catch (Exception e) { error = e.Message; }
        Building = false;
        if (error is not null) { Failure = error; Status = ""; return; }
        Status = "Pulled in. dotnet watch applies it in a moment (its window says what it did); views show a change when they next draw.";
        Behind = live.Behind();
    }

    [RelayCommand]
    async Task UseBuilt() { if (Built && !Building) await Go(Updater.StagingFolder(_install)); }

    [RelayCommand]
    void Dismiss() { Failure = ""; Forget(); }

    void Forget() { try { _services.Files.Delete(FailedFile); } catch (Exception e) when (e is IOException or UnauthorizedAccessException) { } }

    async Task Go(string? staging)
    {
        if (!Armed) { Refresh(); if (HasWarning) { Armed = true; return; } }
        var exe = _services.Environment.ProcessPath ?? Path.Combine(_install, Updater.ExeName);
        var args = Environment.GetCommandLineArgs().Skip(1).ToList();
        try
        {
            var script = Live is { } live ? live.HelperScript(_services.Environment.ProcessId)
                : Updater.HelperScript(_services.Environment.ProcessId, exe, args, staging, _install, FailedFile);
            Updater.StartHelper(_processes, _services.Files, script, HelperFile);
        }
        catch (Exception e)
        {
            Failure = $"Couldn't start the restart helper, so Darg stays open: {e.Message}";
            Armed = false;
            return;
        }
        _saveAll();
        if (PushFirst is { } push)
        {
            Status = "Pushing…";
            try { await push(); }
            catch (Exception e) when (e is IOException or InvalidOperationException) { }
            _saveAll();
        }
        NoteExit?.Invoke(staging is null ? "restart asked from the ⟳ menu" : "update asked from the ⟳ menu: the new build goes in as Darg restarts");
        if (Avalonia.Application.Current?.ApplicationLifetime is IClassicDesktopStyleApplicationLifetime desktop) desktop.Shutdown();
    }
}
