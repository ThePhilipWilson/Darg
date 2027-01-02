using System.Collections.ObjectModel;
using System.Text.Json;
using Avalonia.Media;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using Darg.Core;

namespace Darg.Desktop.ViewModels;

public partial class SetupViewModel : ObservableObject
{
    public static readonly IReadOnlyList<string> Palette = ["#e0a84a", "#6aa5e8", "#a784e0", "#5fbf7f", "#e06464", "#e07ab8", "#4fc1c1", "#c9c9c9"];
    readonly MainViewModel _main;
    internal DesktopSeams Services => _main.Services;

    public ObservableCollection<ProjectSetup> Projects { get; } = [];
    [ObservableProperty] public partial ProjectSetup? Selected { get; set; }
    [ObservableProperty] public partial string InstanceName { get; set; }
    [ObservableProperty] public partial string Error { get; set; } = "";
    public string InstanceFile => InstanceConfig.FilePath(folder: Services.InstanceFolder);
    public Func<string, string?, Task<string?>>? PickFolder { get; set; }
    public static TimeSpan CloneWait { get; set; } = TimeSpan.FromMinutes(30);
    readonly HashSet<string> _had;
    readonly HashSet<string> _everywhere = new(StringComparer.OrdinalIgnoreCase);

    internal MainViewModel Main => _main;

    public SetupViewModel(MainViewModel main, InstanceConfig config)
    {
        _main = main;
        _had = config.Projects.Select(p => p.Id).ToHashSet(StringComparer.OrdinalIgnoreCase);
        InstanceName = config.Name;
        foreach (var p in config.Projects) Projects.Add(new ProjectSetup(this, p));
        Selected = Projects.FirstOrDefault();
        foreach (var w in Projects.Select(p => p.Worktrees).OfType<WorktreeTending>().Where(w => w.Size is null)) _ = w.MeasureNow();
        RefreshOtherMachine();
    }

    public ObservableCollection<OtherProjectRow> OtherMachine { get; } = [];
    public bool HasOtherMachine => OtherMachine.Count > 0;

    internal void RefreshOtherMachine()
    {
        var listed = SyncedProjects.Read(Services.InstanceFolder, Services.Files) is { } list
            ? SyncedProjects.For(list, new InstanceConfig { Projects = Projects.Select(p => p.ToConfig()).ToList() }, Services.Files).Missing : [];
        if (listed.Select(l => l.Id).SequenceEqual(OtherMachine.Select(r => r.Listed.Id))) return;
        foreach (var gone in OtherMachine.Where(r => !listed.Any(l => l.Id == r.Listed.Id)).ToList()) OtherMachine.Remove(gone);
        foreach (var l in listed.Where(l => !OtherMachine.Any(r => r.Listed.Id == l.Id))) OtherMachine.Add(new OtherProjectRow(this, l));
        OnPropertyChanged(nameof(HasOtherMachine));
    }

    internal async Task<string?> CloneParent(IEnumerable<string> repos, string remote, string what)
    {
        if (CloneLocation.Beside(repos, _main.Files) is { } beside) return beside;
        if (CloneLocation.Root(_main.Files, Services.InstanceFolder) is { } root) return root;
        if (PickFolder is not { } pick) return null;
        var start = CloneLocation.Suggest(InstanceConfig.Load(folder: Services.InstanceFolder, files: Services.Files), GitHub.ParseRemote(remote)?.Owner, _main.Files);
        if (await pick($"Pick the folder to clone {what} into (kept as this machine's clone folder)", start is not null && _main.Files.DirectoryExists(start) ? start : null) is not { Length: > 0 } picked) return null;
        CloneLocation.SaveRoot(picked, _main.Files, Services.InstanceFolder);
        return picked;
    }

    internal async Task CloneProject(OtherProjectRow row)
    {
        var listed = row.Listed;
        var todo = listed.Repos.Where(r => r.Remote is { Length: > 0 }).ToList();
        if (todo.Count == 0) { row.Error = "No remote is known for any of its repos: clone one yourself, then add it with + Add a project folder."; return; }
        row.Error = "";
        var tried = listed.Account is { Length: > 0 } ? listed.Account : "gh's active account";
        row.Status = "Choosing where to clone…";
        var parent = await CloneParent([], todo[0].Remote!, listed.Name);
        if (parent is null) { row.Status = ""; return; }
        var cloned = new List<string>();
        string? failed = null;
        foreach (var (repo, i) in todo.Select((r, i) => (r, i)))
        {
            var target = CloneLocation.Target(parent, repo.Name);
            row.Status = $"Cloning {repo.Name} into {target.Replace('\\', '/')}… ({i + 1} of {todo.Count})";
            var error = await Task.Run(() => GitHub.Clone(repo.Remote!, target, listed.Account, CloneWait, _main.Files, Services.Hub));
            if (error is not null) { failed = $"Couldn't clone {repo.Name} as {tried}: {error}"; break; }
            cloned.Add(target.Replace('\\', '/'));
        }
        row.Status = "";
        if (cloned.Count == 0) { row.Error = failed!; return; }
        try
        {
            var config = InstanceConfig.Load(folder: Services.InstanceFolder, files: Services.Files);
            if (!config.Projects.Any(c => c.Id.Equals(listed.Id, StringComparison.OrdinalIgnoreCase)))
                config.Projects.Add(new ProjectConfig { Id = listed.Id, Name = listed.Name, Color = listed.Color ?? Palette[config.Projects.Count % Palette.Count], GitHub = listed.Account, Repos = cloned });
            config.Save(folder: Services.InstanceFolder, files: Services.Files);
            _ = SyncedProjects.WriteLater(config, Services.InstanceFolder, Services.Files, Services.Machine.Name);
            _main.Apply(config, closeSetup: false);
            var added = config.Projects.First(c => c.Id.Equals(listed.Id, StringComparison.OrdinalIgnoreCase));
            _had.Add(added.Id);
            var setup = new ProjectSetup(this, added);
            Projects.Add(setup);
            Selected = setup;
            RefreshOtherMachine();
            if (_main.Projects.FirstOrDefault(p => p.Config.Id.Equals(added.Id, StringComparison.OrdinalIgnoreCase)) is { } tab) _main.Selected = tab;
            Error = failed ?? "";
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException or JsonException)
        {
            row.Error = $"Cloned {string.Join(", ", cloned)} but couldn't save the project: {e.Message}";
        }
    }

    [RelayCommand]
    void Add()
    {
        var p = new ProjectSetup(this, new ProjectConfig { Name = "New project", Color = Palette[Projects.Count % Palette.Count] });
        Projects.Add(p);
        Selected = p;
    }

    public void AddFolder(string folder)
    {
        var existing = Projects.Select(p => p.ToConfig()).ToList();
        var already = existing.FindIndex(c => c.Repos.Any(r => Path.GetFullPath(r).TrimEnd('\\', '/')
            .Equals(Path.GetFullPath(folder).TrimEnd('\\', '/'), StringComparison.OrdinalIgnoreCase)));
        if (already >= 0)
        {
            Selected = Projects[already];
            Error = $"{existing[already].Name} already has that folder.";
            return;
        }
        try
        {
            var detected = ProjectDetect.FromFolder(Services.Files, folder, existing, GitHub.Accounts(Services.Hub), InstanceConfig.Folder(Services.Environment, Services.Files), Services.Hub);
            if (detected.Existing is { } same)
            {
                Selected = Projects[existing.IndexOf(same)];
                Error = string.Join(Environment.NewLine, detected.Found);
                return;
            }
            var (config, found) = detected;
            var p = new ProjectSetup(this, config) { Found = string.Join(Environment.NewLine, found) };
            Projects.Add(p);
            Selected = p;
            Error = "";
        }
        catch (Exception e) { Error = $"Couldn't read that folder: {e.Message}"; }
    }

    internal void Remove(ProjectSetup p, bool everywhere = false)
    {
        if (everywhere && p.Id.Length > 0) _everywhere.Add(p.Id);
        var i = Projects.IndexOf(p);
        Projects.Remove(p);
        RefreshOtherMachine();
        Selected = Projects.Count == 0 ? null : Projects[Math.Min(i, Projects.Count - 1)];
    }

    [RelayCommand]
    void Save()
    {
        var configs = Projects.Select(p => p.ToConfig()).ToList();
        if (configs.FirstOrDefault(c => c.Name.Trim().Length == 0) is not null) { Error = "Every project needs a name."; return; }
        var used = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        foreach (var c in configs)
        {
            var id = c.Id.Length > 0 ? c.Id : Slug(c.Name);
            var n = 2;
            var baseId = id;
            while (!used.Add(id)) id = $"{baseId}-{n++}";
            c.Id = id;
        }
        foreach (var (setup, c) in Projects.Zip(configs))
            if (setup.Opened.Id.Length > 0) SharedSettings.TakeUnchanged(c, setup.Opened, instanceFolder: Services.InstanceFolder, files: Services.Files);
        var config = new InstanceConfig { Name = InstanceName.Trim().Length > 0 ? InstanceName.Trim() : "home", Projects = configs };
        try { config.Save(folder: Services.InstanceFolder, files: Services.Files); }
        catch (Exception e) { Error = $"Couldn't save: {e.Message}"; return; }
        var ids = configs.Select(c => c.Id).ToHashSet(StringComparer.OrdinalIgnoreCase);
        SyncedProjects.WriteLater(config, Services.InstanceFolder, Services.Files, Services.Machine.Name, _everywhere.Where(id => !ids.Contains(id)), ids.Where(id => !_had.Contains(id)));
        _main.Apply(config);
    }

    [RelayCommand] void Close() => _main.CloseSetup();

    internal (bool Saved, string? Error) Cloned(ProjectSetup p, List<string> repos)
    {
        if (p.Id.Length == 0) return (false, null);
        try
        {
            var config = InstanceConfig.Load(folder: Services.InstanceFolder, files: Services.Files);
            if (config.Projects.FirstOrDefault(c => string.Equals(c.Id, p.Id, StringComparison.OrdinalIgnoreCase)) is not { } saved) return (false, null);
            saved.Repos = repos;
            config.Save(folder: Services.InstanceFolder, files: Services.Files);
            SyncedProjects.WriteLater(config, Services.InstanceFolder, Services.Files, Services.Machine.Name);
            _main.Apply(config, closeSetup: false);
            return (true, null);
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException or JsonException) { return (false, e.Message); }
    }

    static string Slug(string name)
    {
        var s = new string(name.ToLowerInvariant().Select(ch => char.IsLetterOrDigit(ch) ? ch : '-').ToArray()).Trim('-');
        while (s.Contains("--")) s = s.Replace("--", "-");
        return s.Length > 0 ? s : "project";
    }

    public static bool Same(ProjectConfig a, ProjectConfig b) => SharedSettings.Same(a, b);

    public static bool SameButCap(ProjectConfig a, ProjectConfig b)
    {
        var (cap, full, sync, flow, auto, commits, sonnet) = (b.MaxAgents, b.FullPictures, b.Sync, b.DefaultFlow, b.AutoContinue, b.Commits, b.FavourSonnet);
        (b.MaxAgents, b.FullPictures, b.Sync, b.DefaultFlow, b.AutoContinue, b.Commits, b.FavourSonnet) = (a.MaxAgents, a.FullPictures, a.Sync, a.DefaultFlow, a.AutoContinue, a.Commits, a.FavourSonnet);
        try { return Same(a, b); }
        finally { (b.MaxAgents, b.FullPictures, b.Sync, b.DefaultFlow, b.AutoContinue, b.Commits, b.FavourSonnet) = (cap, full, sync, flow, auto, commits, sonnet); }
    }

    public bool HasEditsTo(string id) =>
        Projects.FirstOrDefault(p => string.Equals(p.Id, id, StringComparison.OrdinalIgnoreCase)) is not { } p || p.Edited;

    public void Reloaded(ProjectConfig c)
    {
        var i = Projects.ToList().FindIndex(p => string.Equals(p.Id, c.Id, StringComparison.OrdinalIgnoreCase));
        if (i < 0 || Projects[i].Edited) return;
        var shown = Selected == Projects[i];
        Projects[i] = new ProjectSetup(this, c);
        if (shown) Selected = Projects[i];
    }
}

public partial class ProjectSetup : ObservableObject
{
    readonly SetupViewModel _setup;
    readonly string _id;
    readonly ProjectConfig _keep;
    readonly ProjectFile? _file;
    readonly SyncedProject? _listed;
    public string Id => _id;
    [ObservableProperty] public partial string Name { get; set; }
    [ObservableProperty] [NotifyPropertyChangedFor(nameof(Brush))] public partial string Color { get; set; }
    [ObservableProperty] public partial string Boards { get; set; }
    [ObservableProperty] public partial string Notes { get; set; }
    [ObservableProperty] public partial string Docs { get; set; }
    [ObservableProperty] [NotifyPropertyChangedFor(nameof(Place))] public partial string ReposText { get; set; }
    [ObservableProperty] public partial string GitHubAccount { get; set; }
    [ObservableProperty] public partial string CommandsText { get; set; }
    [ObservableProperty] public partial string CommitsText { get; set; }
    [ObservableProperty] public partial bool FavourSonnet { get; set; }
    [ObservableProperty] public partial string PluginsText { get; set; }
    [ObservableProperty] public partial string MaxAgentsText { get; set; }
    [ObservableProperty] public partial bool AutoContinue { get; set; }
    [ObservableProperty] public partial bool FullPictures { get; set; }
    [ObservableProperty] public partial bool Sync { get; set; }
    [ObservableProperty] public partial string DefaultFlowText { get; set; }
    public string Found { get; init; } = "";
    public bool HasFound => Found.Length > 0;
    public ObservableCollection<MissingRepoRow> Missing { get; } = [];
    public bool HasMissing => Missing.Count > 0;
    [ObservableProperty] [NotifyPropertyChangedFor(nameof(HasCloneNote))] public partial string CloneNote { get; set; } = "";
    public bool HasCloneNote => CloneNote.Length > 0;
    public string AccountsHint { get; }
    string HintFor(IHubCli hub) => GitHub.Accounts(hub) is { Count: > 0 } a ? "Logged in to gh: " + string.Join(", ", a) : "gh isn't logged in to any account.";
    public ObservableCollection<FeatureTick> Features { get; } = [];
    public IReadOnlyList<SwatchChoice> Swatches { get; }
    public IBrush Brush => Avalonia.Media.Color.TryParse(Color, out var c) ? new SolidColorBrush(c) : Brushes.Gray;
    public IRelayCommand RemoveCommand { get; }
    public ProjectConfig Opened => _keep;
    public SettingsPlace Place => SharedSettings.Place(new ProjectConfig
    {
        Id = _id, Repos = ReposText.Split('\n', StringSplitOptions.TrimEntries | StringSplitOptions.RemoveEmptyEntries).ToList(),
    }, _setup.Services.Files);
    public string PreviewLine => SharedSettings.PreviewLine(_keep.Preview);
    public IRelayCommand OpenProjectFileCommand { get; }
    public IRelayCommand RemoveEverywhereCommand { get; }
    public WorktreeTending? Worktrees => _setup.Main.Projects.FirstOrDefault(p => p.Config.Id == _id)?.Agents?.Worktrees;
    public bool HasWorktrees => Worktrees is not null;

    public ProjectSetup(SetupViewModel setup, ProjectConfig p)
    {
        _setup = setup;
        AccountsHint = HintFor(setup.Services.Hub);
        _id = p.Id;
        Name = p.Name; Color = p.Color; Boards = p.Boards ?? ""; Notes = p.Notes ?? ""; Docs = p.Docs ?? "";
        ReposText = string.Join(Environment.NewLine, p.Repos);
        GitHubAccount = p.GitHub ?? "";
        CommandsText = SavedCommand.Render(p.Commands);
        CommitsText = Core.Projects.Commits.Render(p.Commits);
        FavourSonnet = p.FavourSonnet == true;
        PluginsText = string.Join(Environment.NewLine, p.Plugins ?? []);
        MaxAgentsText = AgentCap.Render(p.MaxAgents);
        AutoContinue = p.AutoContinue == true;
        FullPictures = p.FullPictures == true;
        Sync = p.Syncs;
        DefaultFlowText = p.DefaultFlow ?? "";
        _keep = p;
        _file = MissingRepos.FileOf(p, _setup.Services.Files);
        _listed = p.Id.Length > 0 ? SyncedProjects.Read(_setup.Services.InstanceFolder, _setup.Services.Files)?.Projects.FirstOrDefault(l => l.Id.Equals(p.Id, StringComparison.OrdinalIgnoreCase)) : null;
        FindMissing();
        foreach (var f in Core.Projects.Features.All) Features.Add(new FeatureTick(f, p.Uses(f)));
        Swatches = SetupViewModel.Palette.Select(c => new SwatchChoice(new SolidColorBrush(Avalonia.Media.Color.Parse(c)), new RelayCommand(() => Color = c))).ToList();
        RemoveCommand = new RelayCommand(() => _setup.Remove(this));
        OpenProjectFileCommand = new RelayCommand(() => { if (Place.File is { } f) _setup.Main.Shell.Open(f); });
        RemoveEverywhereCommand = new RelayCommand(() => _setup.Remove(this, everywhere: true));
        _opened = JsonSerializer.Serialize(ToConfig());
    }

    partial void OnReposTextChanged(string value)
    {
        if (_keep is not null) FindMissing();
    }

    void FindMissing()
    {
        var here = new ProjectConfig { Id = _id, Repos = RepoLines() };
        var now = MissingRepos.Of(here, _setup.Main.Files, _file);
        if (_id.Length > 0 && _listed is { } listed)
            foreach (var m in SyncedProjects.For(new ProjectList { Projects = [listed] }, new InstanceConfig { Projects = [here] }, _setup.Services.Files).ReposMissing)
                if (!now.Any(n => n.Folder.Equals(m.Repo.Name, StringComparison.OrdinalIgnoreCase)))
                    now.Add(new MissingRepo(m.Repo.Name, m.Repo.Remote is { Length: > 0 } r ? r : null));
        if (now.SequenceEqual(Missing.Select(m => m.Repo))) return;
        Missing.Clear();
        foreach (var m in now) Missing.Add(new MissingRepoRow(this, m));
        OnPropertyChanged(nameof(HasMissing));
    }

    List<string> RepoLines() => ReposText.Split('\n', StringSplitOptions.TrimEntries | StringSplitOptions.RemoveEmptyEntries).ToList();

    internal async Task Clone(MissingRepoRow row)
    {
        if (row.Repo.Remote is not { } url) return;
        row.Error = "";
        if (await _setup.CloneParent(RepoLines(), url, row.Repo.Folder) is not { Length: > 0 } picked) return;
        var target = MissingRepos.Target(picked, row.Repo);
        var shown = target.Replace('\\', '/');
        var account = GitHubAccount.Trim().Length > 0 ? GitHubAccount.Trim() : null;
        CloneNote = $"Cloning {row.Repo.Folder} into {shown}…";
        var error = await Task.Run(() => GitHub.Clone(url, target, account, SetupViewModel.CloneWait, _setup.Main.Files, _setup.Services.Hub));
        if (error is not null)
        {
            CloneNote = "";
            row.Error = $"Couldn't clone {row.Repo.Folder} as {account ?? "gh's active account"}: {error}";
            return;
        }
        var repos = MissingRepos.Placed(new ProjectConfig { Repos = RepoLines() }, _file, row.Repo, target);
        ReposText = string.Join(Environment.NewLine, repos);
        var (saved, why) = _setup.Cloned(this, repos);
        CloneNote = why is not null ? $"Cloned {row.Repo.Folder} into {shown}, but couldn't save it: {why} Save to keep it."
            : saved ? $"Cloned {row.Repo.Folder} into {shown} and added it to the project's repos."
            : $"Cloned {row.Repo.Folder} into {shown}. Save to add the project with it.";
    }

    readonly string _opened;

    public bool Edited => JsonSerializer.Serialize(ToConfig()) != _opened;

    public ProjectConfig ToConfig()
    {
        var on = Features.Where(f => f.On).Select(f => f.Name).ToList();
        return new ProjectConfig
        {
            Id = _id, Name = Name.Trim(), Color = Color.Trim(),
            Boards = Boards.Trim().Length > 0 ? Boards.Trim() : null,
            Notes = Notes.Trim().Length > 0 ? Notes.Trim() : null,
            Docs = Docs.Trim().Length > 0 ? Docs.Trim() : null,
            Repos = RepoLines(),
            GitHub = GitHubAccount.Trim().Length > 0 ? GitHubAccount.Trim() : null,
            Commands = SavedCommand.Parse(CommandsText).Select(c => { c.Cwd = _keep.Commands.FirstOrDefault(o => o.Name == c.Name && o.Command == c.Command)?.Cwd; return c; }).ToList(),
            Commits = Core.Projects.Commits.ParseText(CommitsText),
            FavourSonnet = FavourSonnet ? true : null,
            Preview = _keep.Preview,
            Mcp = _keep.Mcp,
            MaxAgents = AgentCap.Parse(MaxAgentsText),
            AutoContinue = AutoContinue ? true : null,
            FullPictures = FullPictures ? true : null,
            Sync = Sync ? null : false,
            DefaultFlow = DefaultFlowText.Trim().Length > 0 && !DefaultFlowText.Trim().Equals(FlowStore.FullSweepName, StringComparison.OrdinalIgnoreCase) ? DefaultFlowText.Trim() : null,
            Plugins = PluginsText.Split('\n', StringSplitOptions.TrimEntries | StringSplitOptions.RemoveEmptyEntries) is { Length: > 0 } plugins ? plugins.ToList() : null,
            Features = on.Count == Core.Projects.Features.All.Length ? [] : on,
        };
    }
}

public partial class MissingRepoRow(ProjectSetup project, MissingRepo repo) : ObservableObject
{
    public MissingRepo Repo { get; } = repo;
    public string Folder => Repo.Folder;
    public string Remote => Repo.Remote ?? "no remote known: clone it yourself and add its folder to Repos";
    public bool CanClone => Repo.Remote is { Length: > 0 };
    [ObservableProperty] [NotifyPropertyChangedFor(nameof(HasError))] public partial string Error { get; set; } = "";
    public bool HasError => Error.Length > 0;

    [RelayCommand] Task Clone() => project.Clone(this);
}

public partial class OtherProjectRow(SetupViewModel setup, SyncedProject listed) : ObservableObject
{
    public SyncedProject Listed { get; } = listed;
    public string Name => Listed.Name.Length > 0 ? Listed.Name : Listed.Id;
    public IBrush Brush => Avalonia.Media.Color.TryParse(Listed.Color, out var c) ? new SolidColorBrush(c) : Brushes.Gray;
    public string Detail => (Listed.Repos.Count == 0 ? "no repos listed" : string.Join(", ", Listed.Repos.Select(r => r.Name)))
        + (Listed.Account is { Length: > 0 } a ? $" · as {a}" : "");
    public bool CanClone => Listed.Repos.Any(r => r.Remote is { Length: > 0 });
    [ObservableProperty] [NotifyPropertyChangedFor(nameof(HasError))] public partial string Error { get; set; } = "";
    public bool HasError => Error.Length > 0;
    [ObservableProperty] [NotifyPropertyChangedFor(nameof(Idle))] [NotifyPropertyChangedFor(nameof(HasStatus))] public partial string Status { get; set; } = "";
    public bool HasStatus => Status.Length > 0;
    public bool Idle => Status.Length == 0;

    [RelayCommand] Task Clone() => setup.CloneProject(this);
}

public partial class FeatureTick(string name, bool on) : ObservableObject
{
    public string Name { get; } = name;
    public string Label { get; } = name == Core.Projects.Features.GitHub ? "GitHub / GitLab" : char.ToUpperInvariant(name[0]) + name[1..];
    [ObservableProperty] public partial bool On { get; set; } = on;
}

public sealed record SwatchChoice(IBrush Brush, IRelayCommand Command);
