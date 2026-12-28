using System.Collections.ObjectModel;
using Avalonia;
using Avalonia.Threading;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using Darg.Core;

namespace Darg.Mobile.ViewModels;

public abstract partial class PageViewModel : ObservableObject
{
    public abstract string Title { get; }

    public virtual bool HandleBack() => false;
}

public sealed partial class ShellViewModel : ObservableObject
{
    readonly Stack<PageViewModel> _stack = new();
    readonly Func<Connection, DargClient> _clientFor;

    public ConnectionStore Store { get; }

    public IPhoneNetwork Network { get; }

    public string DeviceName { get; }
    public DargClient? Client { get; private set; }

    public PhoneData Data { get; }

    public IReadOnlyList<Theme> Themes => Darg.Core.Platform.Themes.All;

    public Theme Theme
    {
        get => _theme;
        set
        {
            if (value is null || !SetProperty(ref _theme, value)) return;
            Data.SaveTheme(value);
            if (Application.Current is { } app) App.ApplyTheme(app, value);
        }
    }
    Theme _theme;

    [ObservableProperty] bool _offline;
    [ObservableProperty] string _offlineText = "";
    [ObservableProperty] [NotifyCanExecuteChangedFor(nameof(TryAgainCommand))] bool _trying;

    [ObservableProperty] PageViewModel? _page;
    [ObservableProperty] bool _canGoBack;
    [ObservableProperty] string _title = "Darg";

    [ObservableProperty] bool _canOpenSettings;

    public ShellViewModel(ConnectionStore store, Func<Connection, DargClient>? clientFor = null, IPhoneNetwork? network = null, string? deviceName = null)
    {
        Store = store;
        Network = network ?? new Adapters.HttpPhoneNetwork();
        DeviceName = deviceName ?? App.DeviceName;
        Data = PhoneData.Beside(store);
        _theme = Data.LoadTheme();
        _clientFor = clientFor ?? (c => new DargClient(c, Network));
        var saved = store.Load();
        if (saved is { IsComplete: true })
        {
            Watch(ClientFor(saved));
            Show(new NeedsYouViewModel(this));
        }
        else Show(new ConnectViewModel(this, saved));
    }

    internal void Connected(Connection c, DargClient client, IReadOnlyList<ProjectInfo> projects)
    {
        Store.Save(c);
        if (!ReferenceEquals(Client, client)) { Unwatch(Client); Client?.Dispose(); }
        Watch(client);
        _stack.Clear();
        Show(new NeedsYouViewModel(this, projects));
    }

    internal DargClient ClientFor(Connection c)
    {
        var client = _clientFor(c);
        client.Cache ??= Data.Answers;
        return client;
    }

    void Watch(DargClient client)
    {
        Client = client;
        client.OfflineChanged += OnOfflineChanged;
        SyncOffline();
    }

    void Unwatch(DargClient? client)
    {
        if (client is not null) client.OfflineChanged -= OnOfflineChanged;
    }

    void OnOfflineChanged()
    {
        if (Dispatcher.UIThread.CheckAccess()) SyncOffline();
        else Dispatcher.UIThread.Post(SyncOffline);
    }

    void SyncOffline()
    {
        var was = Offline;
        Offline = Client?.Offline == true;
        OfflineText = Client is not { Offline: true } c ? ""
            : c.ShowingFrom is { } at ? $"Offline: the PC isn't answering. What shows is from {PhoneData.When(at, DateTimeOffset.Now)}; nothing can be sent."
            : "Offline: the PC isn't answering, and this phone has nothing kept to show here.";
        if (was && !Offline) _ = RefreshShowing();
    }

    bool CanTryAgain() => !Trying;

    [RelayCommand(CanExecute = nameof(CanTryAgain))]
    async Task TryAgain()
    {
        if (Client is not { } client) return;
        Trying = true;
        try { await client.TryAgain(); }
        finally { Trying = false; SyncOffline(); }
    }

    internal Task RefreshShowing() => Page switch
    {
        ProjectsViewModel p => p.Refresh(),
        NeedsYouViewModel n => n.Refresh(),
        ReadPageViewModel r => r.Refresh(),
        AgentPageViewModel a => a.Refresh(),
        ProjectPageViewModel pp => pp.RefreshShowing(),
        _ => Task.CompletedTask,
    };

    public void Show(PageViewModel page)
    {
        _stack.Push(page);
        Sync();
    }

    [RelayCommand]
    void GoBack() => Back();

    public bool Back()
    {
        if (Page?.HandleBack() == true) return true;
        if (_stack.Count <= 1) return false;
        _stack.Pop();
        Sync();
        return true;
    }

    public Task PairWith(string link)
    {
        if (Page is not ConnectViewModel connect)
        {
            connect = new ConnectViewModel(this, Store.Load() ?? Client?.Connection);
            Show(connect);
        }
        connect.PairText = link;
        return connect.Pair();
    }

    internal void Forget()
    {
        Store.Clear();
        Data.Answers.Clear();
        Unwatch(Client);
        Client?.Dispose();
        Client = null;
        SyncOffline();
        _stack.Clear();
        Show(new ConnectViewModel(this, null));
    }

    internal void Retitle(PageViewModel page)
    {
        if (ReferenceEquals(Page, page)) Title = page.Title;
    }

    [RelayCommand]
    void OpenSettings() => OpenSettingsPage();

    internal void OpenSettingsPage()
    {
        if (Page is ConnectViewModel) return;
        Show(new ConnectViewModel(this, Store.Load() ?? Client?.Connection));
    }

    void Sync()
    {
        Page = _stack.Peek();
        Title = Page.Title;
        CanGoBack = _stack.Count > 1;
        CanOpenSettings = Page is not ConnectViewModel;
    }
}

public sealed partial class ConnectViewModel : PageViewModel
{
    readonly ShellViewModel _shell;

    public override string Title => HasConnection ? "Settings" : "Connect to Darg";

    [ObservableProperty] string _address;
    [ObservableProperty] string _token;
    [ObservableProperty] string _pairText = "";
    [ObservableProperty] string _status = "";
    [ObservableProperty] bool _bad;
    [ObservableProperty] [NotifyCanExecuteChangedFor(nameof(ConnectCommand), nameof(PairCommand))] bool _busy;

    public string Current { get; }

    public bool HasConnection => Current.Length > 0;

    public IReadOnlyList<Theme> Themes => _shell.Themes;

    public Theme Theme
    {
        get => _shell.Theme;
        set { _shell.Theme = value; OnPropertyChanged(); }
    }

    public bool CanScan => App.Scanner is not null;

    public string PairHelp =>
        "On the PC: Settings → Phone → Pair a phone shows a QR. Scan it here (or with the camera, which opens this app), " +
        "or paste the darg://pair link. The phone then trusts that PC's certificate and no other.";

    public string Help =>
        "Over USB: run pwsh -File tools/android.ps1 -NoBuild on the PC; it forwards the port and fills both boxes in. " +
        "Otherwise paste the address Darg gives for its API (http://<pc>:47817/api/<token>), which carries the token too.";

    public ConnectViewModel(ShellViewModel shell, Connection? current)
    {
        _shell = shell;
        _address = current?.Address is { Length: > 0 } a ? a : Connection.DefaultAddress;
        _token = current?.Token ?? "";
        Current = current is { IsComplete: true } ? current.Route : "";
    }

    [RelayCommand]
    async Task Scan()
    {
        if (App.Scanner is not { } scan) return;
        try
        {
            var text = await scan();
            if (string.IsNullOrWhiteSpace(text)) return;
            PairText = text;
            await Pair();
        }
        catch (Exception e) when (e is not OperationCanceledException) { Fail($"The scanner didn't work: {e.Message}. Paste the link instead."); }
    }

    [RelayCommand]
    void Forget() => _shell.Forget();

    bool CanPair() => !Busy;

    [RelayCommand(CanExecute = nameof(CanPair))]
    public async Task Pair()
    {
        if (PairingLink.Parse(PairText) is not { } link)
        {
            Fail("That isn't a Darg pairing link: it starts darg://pair and comes from the QR in Darg's Settings → Phone.");
            return;
        }
        Busy = true; Bad = false; Status = $"Pairing with {link.Name}…";
        DargClient? client = null;
        try
        {
            var c = await Pairer.Pair(link, _shell.DeviceName, _shell.Network);
            client = _shell.ClientFor(c);
            var projects = await client.Projects();
            PairText = "";
            Status = $"Paired with {c.Name}: {projects.Count} project{(projects.Count == 1 ? "" : "s")}.";
            _shell.Connected(c, client, projects);
        }
        catch (DargClientException e) { client?.Dispose(); Fail(e.Message); }
        finally { Busy = false; }
    }

    partial void OnAddressChanged(string value)
    {
        if (Connection.ParseAddress(value) is { Token: { Length: >= 32 } token } parsed)
        {
            Token = token;
            Address = parsed.Address;
        }
    }

    bool CanConnect() => !Busy;

    [RelayCommand(CanExecute = nameof(CanConnect))]
    public async Task Connect()
    {
        if (Connection.ParseAddress(Address) is not { } parsed) { Fail("That isn't an address: try http://localhost:47817."); return; }
        var c = new Connection(parsed.Address, (parsed.Token ?? Token).Trim());
        if (c.Token.Length == 0) { Fail("The token is missing: it's in the address Darg gives for its API, after /api/."); return; }
        Busy = true; Bad = false; Status = $"Connecting to {c.Address}…";
        var client = _shell.ClientFor(c);
        try
        {
            var projects = await client.Projects();
            Status = $"Connected: {projects.Count} project{(projects.Count == 1 ? "" : "s")}.";
            _shell.Connected(c, client, projects);
        }
        catch (DargClientException e) { client.Dispose(); Fail(e.Message); }
        finally { Busy = false; }
    }

    void Fail(string message) { Bad = true; Status = message; }
}

public sealed partial class ProjectsViewModel(ShellViewModel shell) : PageViewModel
{
    public override string Title => "Projects";

    public ObservableCollection<ProjectInfo> Projects { get; } = [];

    [ObservableProperty] string _status = "";
    [ObservableProperty] bool _bad;
    [ObservableProperty] bool _busy;

    public string Where => shell.Client?.Connection.Route ?? "";

    [ObservableProperty] bool _unpaired;

    [RelayCommand]
    void PairAgain() => shell.OpenSettingsPage();

    internal void Fill(IReadOnlyList<ProjectInfo> projects)
    {
        Projects.Clear();
        foreach (var p in projects) Projects.Add(p);
        Bad = false;
        Status = projects.Count == 0 ? "Darg has no projects yet." : "";
    }

    [RelayCommand]
    public async Task Refresh()
    {
        if (shell.Client is not { } client || Busy) return;
        Busy = true; Status = "Loading…"; Bad = false;
        try { Fill(await client.Projects()); Unpaired = false; }
        catch (DargClientException e) { Bad = true; Status = e.Message; Unpaired = e.Unpaired; }
        finally { Busy = false; }
    }

    [RelayCommand]
    void Open(ProjectInfo project) => shell.Show(new ProjectPageViewModel(project, shell));
}

public sealed record PhoneSection(string Name, string Glyph, string Card, string What);

public sealed partial class ProjectPageViewModel : PageViewModel
{
    public static readonly IReadOnlyList<PhoneSection> All =
    [
        new("Home", "⌂", "AND-0008", "what's going on in this project"),
        new("Board", "▦", "AND-0004", "this project's boards, one list at a time"),
        new("Agents", "◉", "AND-0005", "this project's agents and their transcripts"),
        new("Notes", "✎", "AND-0008", "the notes wall"),
        new("Docs", "▤", "AND-0008", "this project's docs"),
        new("Reports", "✓", "AND-0008", "finished agents' reports"),
    ];

    static readonly HashSet<string> Always = ["Home", "Agents", "Reports"];

    public ProjectInfo Project { get; }
    public IReadOnlyList<SectionTab> Tabs { get; }
    public override string Title => Project.Name;

    [ObservableProperty] [NotifyPropertyChangedFor(nameof(Placeholder))] PhoneSection _section;

    public string Placeholder => $"Coming with {Section.Card}: {Section.What}.";

    readonly ShellViewModel? _shell;
    FettleChatViewModel? _fettle;
    AgentsListViewModel? _agents;

    [ObservableProperty] string? _openCard;
    [ObservableProperty] string? _openDoc;

    public PhoneView Showing => new(Section.Name, OpenCard, OpenDoc);

    public bool CanTalkToFettle => _shell?.Client is not null;

    readonly Dictionary<string, ReadSection> _read = [];

    [ObservableProperty] [NotifyPropertyChangedFor(nameof(HasContent))] [NotifyPropertyChangedFor(nameof(ShowsPlaceholder))] object? _content;
    public bool HasContent => Content is not null;

    public bool ShowsPlaceholder => !HasContent && !ShowsBoard;

    public bool FettleShows => CanTalkToFettle && !(ShowsBoard && Board!.SheetUp);

    public BoardSectionViewModel? Board { get; }

    public bool ShowsBoard => Section.Name == "Board" && Board is not null;

    public ProjectPageViewModel(ProjectInfo project, ShellViewModel? shell = null)
    {
        Project = project;
        _shell = shell;
        if (shell?.Client is { } client && project.Sections.Contains("Board", StringComparer.OrdinalIgnoreCase))
        {
            Board = new BoardSectionViewModel((command, args) => client.Call(command, args), project.Id);
            Board.PropertyChanged += (_, e) =>
            {
                if (e.PropertyName == nameof(BoardSectionViewModel.Open) && ShowsBoard) OpenCard = Board.Open?.Card.Id;
                if (e.PropertyName == nameof(BoardSectionViewModel.SheetUp)) OnPropertyChanged(nameof(FettleShows));
            };
        }
        Tabs = All.Where(s => Always.Contains(s.Name) || project.Sections.Contains(s.Name, StringComparer.OrdinalIgnoreCase))
                  .Select(s => new SectionTab(s)).ToList();
        _section = Tabs[0].Section;
        Tabs[0].On = true;
        _content = ContentFor(_section);
        if (ShowsBoard) _ = Board!.Refresh();
    }

    public override bool HandleBack() => ShowsBoard && Board!.HandleBack();

    internal Task RefreshShowing() =>
        ShowsBoard ? Board!.Refresh()
        : Content switch { ReadSection r => r.Refresh(), AgentsListViewModel a => a.Refresh(), _ => Task.CompletedTask };

    partial void OnSectionChanged(PhoneSection value)
    {
        foreach (var t in Tabs) t.On = t.Section == value;
        OnPropertyChanged(nameof(ShowsBoard));
        OnPropertyChanged(nameof(FettleShows));
        OnPropertyChanged(nameof(ShowsPlaceholder));
        if (Board is not null) OpenCard = ShowsBoard ? Board.Open?.Card.Id : null;
        if (ShowsBoard) _ = Board!.Refresh();
        Content = ContentFor(value);
    }

    object? ContentFor(PhoneSection section)
    {
        if (_shell is null) return null;
        if (section.Name == "Agents") return _agents ??= new AgentsListViewModel(_shell, Project.Id);
        if (!_read.TryGetValue(section.Name, out var read))
        {
            read = section.Name switch
            {
                "Home" => new HomeViewModel(_shell, Project.Id),
                "Notes" => new NotesViewModel(_shell, Project.Id),
                "Docs" => new DocsViewModel(_shell, Project.Id),
                "Reports" => new ReportsViewModel(_shell, Project.Id),
                _ => null!,
            };
            if (read is null) return null;
            read.AskFettle = FettleFrom;
            _read[section.Name] = read;
        }
        read.EnsureLoaded();
        return read;
    }

    [RelayCommand]
    void Pick(SectionTab tab) => Section = tab.Section;

    [RelayCommand]
    public void Fettle()
    {
        OpenDoc = null;
        ShowFettle();
    }

    internal void FettleFrom(ReadPageViewModel page)
    {
        OpenDoc = page.DocPath;
        ShowFettle();
    }

    void ShowFettle()
    {
        if (_shell?.Client is not { } client) return;
        _fettle ??= FettleChatViewModel.For(client, Project, () => Showing);
        _shell.Show(_fettle);
    }
}

public sealed partial class SectionTab(PhoneSection section) : ObservableObject
{
    public PhoneSection Section { get; } = section;
    [ObservableProperty] bool _on;
}
