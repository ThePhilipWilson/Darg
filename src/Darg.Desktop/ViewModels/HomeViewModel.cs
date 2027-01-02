using System.Collections.ObjectModel;
using System.Diagnostics;
using Avalonia.Threading;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using Darg.Core;

namespace Darg.Desktop.ViewModels;

public partial class HomeViewModel : ObservableObject
{
    readonly ProjectViewModel _project;
    readonly IUiTimer _tick;
    int _loading;

    public string Name => _project.Name;
    public Avalonia.Media.IBrush Brush => _project.Brush;
    public string Where { get; }

    [ObservableProperty] [NotifyPropertyChangedFor(nameof(HasReadme), nameof(NoReadme), nameof(ReadmeName))] public partial string? ReadmePath { get; set; }
    [ObservableProperty] public partial string ReadmeText { get; set; } = "";
    public bool HasReadme => ReadmePath is not null;
    public bool NoReadme => ReadmePath is null && !Loading;
    public string ReadmeName => ReadmePath is null ? "" : $"{Path.GetFileName(Path.GetDirectoryName(ReadmePath))}/{Path.GetFileName(ReadmePath)}";
    public string? ReadmeFolder => ReadmePath is null ? null : Path.GetDirectoryName(ReadmePath);
    [ObservableProperty] [NotifyPropertyChangedFor(nameof(NoReadme))] public partial bool Loading { get; set; } = true;
    public bool CanDraft => _project.Agents is not null && _project.Config.ExistingRepos(_project.Services.Files).Count > 0;

    public bool ShowsCards => _project.Board is not null && _project.Config.Boards is not null;
    public ObservableCollection<HomeCard> Cards { get; } = [];
    [ObservableProperty] public partial string CardsTitle { get; set; } = "In progress";
    [ObservableProperty] public partial string CardsEmpty { get; set; } = "";

    public bool ShowsAgents => _project.Agents is not null;
    public ObservableCollection<AgentViewModel> Agents { get; } = [];
    [ObservableProperty] public partial string AgentsTitle { get; set; } = "Agents";
    [ObservableProperty] public partial string AgentsEmpty { get; set; } = "";

    public bool ShowsArtifacts => _project.Artifacts is not null;
    public ObservableCollection<HomeArtifact> Artifacts { get; } = [];
    [ObservableProperty] public partial string ArtifactsEmpty { get; set; } = "";

    public const int CommitsPerRepo = 3;
    public bool ShowsCommits => _project.Config.ExistingRepos(_project.Services.Files).Any(Repo.IsGit);
    public ObservableCollection<HomeCommit> Commits { get; } = [];
    [ObservableProperty] public partial string CommitsEmpty { get; set; } = "";

    [ObservableProperty] public partial string Status { get; set; } = "";

    public HomeViewModel(ProjectViewModel project)
    {
        _project = project;
        var repos = project.Config.ExistingRepos(_project.Services.Files);
        Where = repos.Count > 0 ? string.Join(" · ", repos) : project.Config.WorkingFolder(project.Services.Home, project.Services.Files);
        if (project.Board is not null) project.Board.Reloaded += () => { if (Shown) Glance(); };
        if (project.Agents is { } own) own.PropertyChanged += (_, e) => { if (e.PropertyName == nameof(AgentsViewModel.NeedingYou) && Shown) Glance(); };
        _tick = project.Services.Timers.Create(TimeSpan.FromSeconds(3), () => { if (Shown) Glance(); });
        _tick.Start();
    }

    bool Shown => _project.IsActive && _project.OnHome;

    public void Stop() => _tick.Stop();

    [RelayCommand]
    public async Task Load()
    {
        var mine = ++_loading;
        Glance();
        var config = _project.Config;
        var (readme, text, commits) = await Task.Run(() =>
        {
            var path = ProjectHome.Readme(config, _project.Files);
            string body = "";
            if (path is not null)
            {
                var (read, why) = Repo.Read(path);
                body = read ?? $"Couldn't show {Path.GetFileName(path)}: {why}";
            }
            var repos = config.ExistingRepos(_project.Services.Files).Where(Repo.IsGit).ToList();
            var log = repos.SelectMany(r => Repo.Log(r, GitRunner.Default.Git, CommitsPerRepo).Select(c => (Repo: ProjectConfig.RepoName(r), Commit: c)))
                .OrderByDescending(x => x.Commit.When).ToList();
            return (path, body, log);
        });
        if (mine != _loading) return;
        ReadmePath = readme;
        ReadmeText = text;
        OnPropertyChanged(nameof(ReadmeFolder));
        Loading = false;
        var now = _project.Services.Clock.GetLocalNow();
        var several = config.ExistingRepos(_project.Services.Files).Count(Repo.IsGit) > 1;
        Commits.Clear();
        foreach (var (repo, c) in commits)
            Commits.Add(new HomeCommit(c.Subject, $"{c.Hash} · {ProjectHome.Ago(c.When, now)} · {c.Author}", several ? repo : ""));
        CommitsEmpty = commits.Count == 0 ? "No commits yet." : "";
        Status = readme is null ? "" : $"README: {readme}";
    }

    void Glance()
    {
        using var timing = StallWatch.Shared.Section("Home.Glance");
        if (_project.Board is { } board)
        {
            var cards = board.InProgress();
            var columns = cards.Select(c => c.Column).Distinct().ToList();
            Sync(Cards, cards.Select(c => new HomeCard(c.Card.Id, c.Card.Title, columns.Count > 1 ? c.Column : "")).ToList());
            CardsTitle = columns.Count == 1 ? columns[0] : "In progress";
            CardsEmpty = cards.Count == 0 ? (board.SelectedBoard is null ? "No board yet." : "Nothing in progress.") : "";
        }
        if (_project.Agents is { } agents)
        {
            var live = agents.Agents.Where(a => a.NeedsYou || a.Working).OrderBy(a => a.NeedsYou ? 0 : 1).ToList();
            Sync(Agents, live);
            var needs = live.Count(a => a.NeedsYou) + (agents.Mascot?.AskingCount(_project.Config.Id) ?? 0);
            var running = agents.Agents.Count(a => a.Working);
            AgentsTitle = "Agents" + (running > 0 ? $" · {running} running" : "") + (needs > 0 ? $" · {needs} need{(needs == 1 ? "s" : "")} you" : "");
            var rest = agents.Agents.Count - live.Count;
            AgentsEmpty = live.Count > 0 ? "" : rest == 0 ? "No agents yet." : $"None at work. {rest} finished or saved in Agents.";
        }
        if (_project.Artifacts is { } artifacts)
        {
            var now = _project.Services.Clock.GetLocalNow().DateTime;
            var list = artifacts.All.Take(5)
                .Select(a => new HomeArtifact(a.Path, a.Title, ProjectHome.Ago(a.Modified, now))).ToList();
            Sync(Artifacts, list);
            ArtifactsEmpty = list.Count == 0 ? "No artifacts yet." : "";
        }
    }

    static void Sync<T>(ObservableCollection<T> shown, IReadOnlyList<T> items)
    {
        if (shown.SequenceEqual(items)) return;
        shown.Clear();
        foreach (var i in items) shown.Add(i);
    }

    [RelayCommand]
    void OpenCard(HomeCard card)
    {
        if (_project.Board?.OpenById(card.Id) == true) _project.OpenCommand.Execute(nameof(Section.Board));
    }

    [RelayCommand]
    void OpenAgent(AgentViewModel agent)
    {
        if (_project.Agents is null) return;
        _project.Agents.Selected = agent;
        _project.OpenCommand.Execute(nameof(Section.Agents));
    }

    [RelayCommand]
    async Task OpenArtifact(HomeArtifact artifact)
    {
        if (_project.Artifacts is { } artifacts && await artifacts.Show(artifact.Path)) _project.OpenCommand.Execute(nameof(Section.Artifacts));
    }

    [RelayCommand]
    void EditReadme()
    {
        if (ReadmePath is null) return;
        if (_project.Docs?.Show(ReadmePath) == true)
        {
            _project.OpenCommand.Execute(nameof(Section.Docs));
            _project.Docs.EditCommand.Execute(null);
            return;
        }
        Shell(ReadmePath);
    }

    [RelayCommand]
    async Task DraftReadme()
    {
        if (_project.Agents is null || _project.Config.ExistingRepos(_project.Services.Files).FirstOrDefault() is not { } repo) return;
        var others = _project.Config.ExistingRepos(_project.Services.Files).Skip(1).ToList();
        var prompt = $"Write a README.md for the {Name} project at the top of {repo}." +
                     (others.Count > 0 ? $" The project also has {string.Join(", ", others)}; say what each is for." : "") +
                     " Read the code and any CLAUDE.md first. Say what the project is in a sentence or two, then how to build and run it and how it is laid out." +
                     " If the repo already has a screenshot or logo, show it near the top with a relative path. Keep it short and plain." +
                     " It is shown as the project's Home page in Darg.";
        if (_project.Board is null || !await _project.Board.StartNewCard($"README for {Name}", prompt, repo))
            _project.Agents.Start(prompt, repo, name: $"README for {Name}");
        _project.OpenCommand.Execute(nameof(Section.Agents));
    }

    public void OpenLink(string link)
    {
        if (link.StartsWith("wiki:", StringComparison.Ordinal)) link = link[5..] + ".md";
        if (link.Contains("://", StringComparison.Ordinal) || link.StartsWith("mailto:", StringComparison.OrdinalIgnoreCase)) { Shell(link); return; }
        if (link.StartsWith('#')) return;
        string full;
        try { full = Path.GetFullPath(Path.Combine(ReadmeFolder ?? _project.Config.WorkingFolder(_project.Services.Home, _project.Services.Files), Uri.UnescapeDataString(link.Split('#')[0]).TrimStart('/', '\\'))); }
        catch (Exception e) when (e is ArgumentException or NotSupportedException) { Status = $"Can't open {link}"; return; }
        if (!_project.Services.Files.Exists(full) && !_project.Services.Files.DirectoryExists(full)) { Status = $"Nothing at {full}"; return; }
        if (full.EndsWith(".md", StringComparison.OrdinalIgnoreCase) && _project.Docs?.Show(full) == true)
        {
            _project.OpenCommand.Execute(nameof(Section.Docs));
            return;
        }
        Shell(full);
    }

    void Shell(string target)
    {
        if (!_project.Shell.Open(target)) Status = $"Couldn't open {target}";
    }
}

public sealed record HomeCard(string Id, string Title, string Column);
public sealed record HomeArtifact(string Path, string Title, string When);
public sealed record HomeCommit(string Subject, string Meta, string Repo = "");
