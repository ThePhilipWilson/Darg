using System.Globalization;
using System.Collections.Concurrent;
using System.Collections.ObjectModel;
using System.Text;
using System.Text.RegularExpressions;
using Avalonia.Media.Imaging;

using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using Darg.Core;

namespace Darg.Desktop.ViewModels;

public partial class MascotViewModel(IReadOnlyList<ProjectConfig> projects, IShellOpen shell, IFileStore fileStore, DesktopSeams services, IFileWatch? files = null) : ObservableObject, IPictureTarget
{
    internal DesktopSeams Services { get; } = services;
    static readonly ObservableCollection<TranscriptItem> Nothing = [];
    public IReadOnlyList<ProjectConfig> Projects
    {
        get => _projects;
        set { _projects = value; _stores = KeepStores(value, Services.InstanceFolder, Services.Home); PlanSpare(); if (_watching) WatchChats(); }
    }
    IReadOnlyList<ProjectConfig> _projects = projects;
    ChatStores _stores = KeepStores(projects, services.InstanceFolder, services.Home);

    sealed class ChatStores(string instance, string home)
    {
        readonly ConcurrentDictionary<string, string> _byProject = new(StringComparer.OrdinalIgnoreCase);
        public string None { get; } = AgentStore.ChatsFolder(null, instance, home);
        public string Of(string project) => _byProject.GetOrAdd(project, p => AgentStore.ChatsFolder(p, instance, home));
    }

    static ChatStores KeepStores(IReadOnlyList<ProjectConfig> list, string instance, string home)
    {
        var stores = new ChatStores(instance, home);
        var ids = list.Select(p => p.Id).ToList();
        _ = Task.Run(() =>
        {
            foreach (var id in ids)
                try { stores.Of(id); }
                catch (Exception swallowed) { System.Diagnostics.Trace.WriteLine($"MascotViewModel: {swallowed.Message}"); }
        });
        return stores;
    }
    public Func<string>? Context { get; set; }

    [ObservableProperty] [NotifyPropertyChangedFor(nameof(Items), nameof(HasChat))] public partial AgentViewModel? Agent { get; set; }
    [ObservableProperty] public partial bool Open { get; set; }
    [ObservableProperty] public partial string Compose { get; set; } = "";
    public ObservableCollection<TranscriptItem> Items => Agent?.Items ?? Nothing;
    public bool HasChat => Agent is not null;
    public event Action<AgentViewModel, string, string>? Notify;
    public event Action<AgentViewModel>? AsksSettled;

    public ObservableCollection<ChatEntry> Chats { get; } = [];
    [ObservableProperty] public partial ChatEntry? SelectedChat { get; set; }
    bool _listing, _shown;
    public string? ProjectId { get; private set; }
    readonly Dictionary<string, AgentViewModel?> _open = new(StringComparer.OrdinalIgnoreCase);
    readonly HashSet<AgentViewModel> _finishing = [];
    readonly Dictionary<string, AgentViewModel> _phone = new(StringComparer.OrdinalIgnoreCase);

    string StoreOf(string? project)
    {
        var stores = _stores;
        return project is not null && Projects.Any(p => string.Equals(p.Id, project, StringComparison.OrdinalIgnoreCase)) ? stores.Of(project) : stores.None;
    }

    List<string> Folders()
    {
        var stores = _stores;
        return Projects.Select(p => stores.Of(p.Id)).Append(stores.None).Distinct(StringComparer.OrdinalIgnoreCase).ToList();
    }

    public List<AgentRecord> Saved(string? project = null) =>
        AgentStore.ListAll(project is null ? Folders() : [StoreOf(project), AgentStore.ChatsFolder(null, Services.InstanceFolder, Services.Home)]);

    public void Restore()
    {
        foreach (var folder in Folders())
            foreach (var r in AgentStore.List(folder))
            {
                var guessed = false;
                if (r.Project is null && Guess(r) is { } p) { r.Project = p; guessed = true; }
                var home = StoreOf(r.Project);
                if (!SameFolder(home, folder)) AgentStore.Move(fileStore, folder, home, r);
                else if (guessed) AgentStore.Save(folder, r);
                if (NeedsTitle(r.Name) && r.Items.FirstOrDefault(i => i.Kind == "user")?.Text is { } first) _ = Retitle(r.Id, first);
            }
        WatchChats();
    }


    readonly List<IFileWatcher> _watches = [];
    readonly IFileWatch _files = files ?? DiskFileWatch.Instance;
    bool _watching;
    IUiTimer? _followTimer;
    BackgroundRead<(DateTime At, Dictionary<string, List<AgentRecord>> ByFolder)>? _follow;
    readonly Dictionary<string, DateTime> _forgottenAt = [];

    void WatchChats()
    {
        _watching = true;
        foreach (var w in _watches) w.Dispose();
        _watches.Clear();
        if (_closed) return;
        foreach (var folder in Folders())
            try
            {
                fileStore.CreateDirectory(folder);
                var w = _files.Watch(folder, subfolders: true);
                void Poke(FileChange e)
                {
                    if (!AgentStore.IsRecordChange(folder, e.Path)) return;
                    StallWatch.Shared.Count("Watch.Chats");
                    Services.Ui.Post(FollowSoon);
                }
                w.Changed += Poke;
                w.Lost += () => Services.Ui.Post(FollowSoon);
                _watches.Add(w);
            }
            catch (Exception swallowed) { System.Diagnostics.Trace.WriteLine($"MascotViewModel: {swallowed.Message}"); }
    }

    public void LetGoOfChats()
    {
        foreach (var w in _watches) w.Dispose();
        _watches.Clear();
    }

    void FollowSoon()
    {
        if (_closed) return;
        _followTimer ??= Services.Timers.Create(AgentsViewModel.FollowAfter, () => { _followTimer!.Stop(); _ = FollowNow(); });
        _followTimer.Stop();
        _followTimer.Start();
    }

    public Task FollowNow()
    {
        if (_closed) return Task.CompletedTask;
        _followFolders = Folders();
        _follow ??= new(ReadChats, Follow, _ => { });
        return _follow.Run();
    }
    volatile List<string> _followFolders = [];

    (DateTime, Dictionary<string, List<AgentRecord>>) ReadChats()
    {
        var at = Services.Clock.GetLocalNow().DateTime;
        var folders = _followFolders;
        return (at, folders.ToDictionary(f => f, f => AgentStore.List(f, cache: _chatCache), StringComparer.OrdinalIgnoreCase));
    }
    readonly StoreCache _chatCache = new(services.StoreProbe);

    void Follow((DateTime At, Dictionary<string, List<AgentRecord>> ByFolder) read)
    {
        if (_closed) return;
        using var timing = StallWatch.Shared.Section("Fettle.Follow");
        foreach (var (id, _) in _forgottenAt.Where(kv => kv.Value < read.At).ToList()) _forgottenAt.Remove(id);
        var all = read.ByFolder.Values.SelectMany(l => l).GroupBy(r => r.Id).Select(g => g.First()).OrderByDescending(r => r.Updated).ToList();
        var held = _phone.Values.Concat(_finishing).ToHashSet();
        var listed = Live().Where(a => !a.Gone).Select(a => held.Contains(a) ? a.Listed() with { Live = true } : a.Listed());
        var changes = StoreFollow.Diff(all, listed, read.At, _forgottenAt, Machines.This(env: Services.Environment, instanceFolder: Services.InstanceFolder, files: Services.Files));
        foreach (var id in changes.Removed.Where(id => !read.ByFolder.Keys.Any(f => fileStore.Exists(AgentStore.PathOf(f, id)))))
        {
            foreach (var a in Live().Where(a => a.Id == id).ToList()) { a.Gone = true; a.End(); }
            foreach (var k in _open.Where(kv => kv.Value?.Id == id).Select(kv => kv.Key).ToList()) _open[k] = null;
            if (Agent?.Id == id) Agent = null;
            ChatForgotten?.Invoke(id);
        }
        foreach (var r in changes.Changed.Concat(changes.TakenOver))
        {
            var old = Live().FirstOrDefault(a => a.Id == r.Id);
            if (old is null) continue;
            var fresh = Wire(new AgentViewModel(Services, r, StoreOf(r.Project), fileStore) { Compose = old.Compose });
            fresh.ArrivedFromDisk();
            old.Gone = true;
            old.End();
            foreach (var k in _open.Where(kv => kv.Value == old).Select(kv => kv.Key).ToList()) _open[k] = fresh;
            if (Agent == old) Agent = fresh;
            foreach (var k in _phone.Where(kv => kv.Value == old).Select(kv => kv.Key).ToList()) _phone[k] = fresh;
            _finishing.Remove(old);
            if (changes.TakenOver.Contains(r)) fresh.NoteTakenOver();
            ChatReloaded?.Invoke(fresh);
        }
        AskingChanged?.Invoke();
        var shown = new[] { StoreOf(ProjectId), AgentStore.ChatsFolder(null, Services.InstanceFolder, Services.Home) }.Distinct(StringComparer.OrdinalIgnoreCase)
            .SelectMany(f => read.ByFolder.TryGetValue(f, out var l) ? l : []);
        ShowChats(shown.GroupBy(r => r.Id).Select(g => g.First()).OrderByDescending(r => r.Updated).Where(r => Mine(r.Project)));
    }

    public event Action<AgentViewModel>? ChatReloaded;

    public event Action? AskingChanged;

    public int AskingCount(string projectId) =>
        Live().Count(a => a is { NeedsYou: true, Gone: false } && string.Equals(a.Project, projectId, StringComparison.OrdinalIgnoreCase));

    public bool AnyAsking(string projectId) => AskingCount(projectId) > 0;

    static bool SameFolder(string a, string b) =>
        string.Equals(Path.TrimEndingDirectorySeparator(Path.GetFullPath(a)), Path.TrimEndingDirectorySeparator(Path.GetFullPath(b)), StringComparison.OrdinalIgnoreCase);

    string? Guess(AgentRecord r)
    {
        var text = r.Name + " " + r.Items.FirstOrDefault(i => i.Kind == "user")?.Text;
        var named = Projects.Where(p => Regex.IsMatch(text, $@"\b{Regex.Escape(p.Name)}\b", RegexOptions.IgnoreCase)).ToList();
        return named.Count == 1 ? named[0].Id : null;
    }

    bool Mine(string? project) => ProjectId is null || project is null || string.Equals(project, ProjectId, StringComparison.OrdinalIgnoreCase);

    public void ShowProject(string? projectId)
    {
        if (_shown && string.Equals(projectId, ProjectId, StringComparison.OrdinalIgnoreCase)) return;
        _shown = true;
        if (ProjectId is not null) _open[ProjectId] = Agent;
        ProjectId = projectId;
        if (projectId is not null && _open.TryGetValue(projectId, out var kept)) Agent = kept;
        else Agent = Saved(projectId).FirstOrDefault(r => Mine(r.Project)) is { } newest ? Load(newest) : null;
        ListChats();
        PlanSpare();
    }

    public string? ProjectOf(string chatId) =>
        Live().FirstOrDefault(a => a.Id == chatId)?.Project ?? Saved().FirstOrDefault(r => r.Id == chatId)?.Project;

    public void OpenChat(string chatId)
    {
        if (Agent?.Id != chatId && Chats.FirstOrDefault(c => c.Id == chatId) is { } c) SelectedChat = c;
    }

    public void SaveAll() { foreach (var a in Live()) a.Save(); }

    AgentViewModel Load(AgentRecord r) => Live().FirstOrDefault(a => a.Id == r.Id) ?? Wire(new AgentViewModel(Services, r, StoreOf(r.Project), fileStore));

    public IEnumerable<AgentViewModel> Live() => _open.Values.Append(Agent).Concat(_finishing).Concat(_phone.Values).OfType<AgentViewModel>().Distinct();

    bool HeldElsewhere(AgentViewModel a) => _open.Values.Contains(a) || _phone.Values.Contains(a);

    void LetGo(AgentViewModel left)
    {
        left.Save();
        if (HeldElsewhere(left)) return;
        if (!left.Working && !left.NeedsYou) { left.End(); return; }
        if (!_finishing.Add(left)) return;
        left.TurnEnded += Ended;
        void Ended(bool _) => Services.Ui.Post(() =>
        {
            if (left.Working || left.NeedsYou) return;
            left.TurnEnded -= Ended;
            _finishing.Remove(left);
            if (left != Agent && !HeldElsewhere(left)) left.End();
        });
    }

    static bool NeedsTitle(string name) => name is "Bench" or "" || name.EndsWith('…');

    async Task Retitle(string id, string firstMessage)
    {
        var title = await Task.Run(() => ChatTitle.Make(firstMessage, launcher: Launcher));
        if (Live().FirstOrDefault(a => a.Id == id) is { } live) { live.Name = title; live.Save(); }
        else if (Saved().FirstOrDefault(r => r.Id == id) is { } r) { r.Name = title; AgentStore.Save(StoreOf(r.Project), r); }
        ListChats();
    }

    void ListChats() => ShowChats(Saved(ProjectId).Where(r => Mine(r.Project)));

    void ShowChats(IEnumerable<AgentRecord> records)
    {
        _listing = true;
        var keep = Agent?.Id;
        var had = new Dictionary<string, ChatEntry>();
        foreach (var c in Chats) had.TryAdd(c.Id, c);
        var want = records.Select(r => new ChatEntry(r.Id, r.Name, r.Updated))
            .Select(e => had.TryGetValue(e.Id, out var o) && o == e ? o : e).ToList();
        ListSync.Sync(Chats, want);
        SelectedChat = Chats.FirstOrDefault(c => c.Id == keep);
        _listing = false;
    }

    partial void OnSelectedChatChanged(ChatEntry? value)
    {
        if (_listing || value is null || value.Id == Agent?.Id) return;
        if (Saved(ProjectId).FirstOrDefault(r => r.Id == value.Id) is not { } r) return;
        if (Agent is { } left) LetGo(left);
        Agent = Load(r);
    }

    ProfilePicking ProfileFor(string text, string? project = null)
    {
        var job = new AgentJob(JobKinds.Fettle, text, Project: project ?? ProjectId);
        return ModelProfiles.StartPick(job, () => ModelProfiles.Load(Services.InstanceFolder, Services.Files), launcher: Launcher);
    }

    public IAgentLauncher? Launcher { get; set; }

    AgentViewModel Wire(AgentViewModel a)
    {
        a.Shell = shell;
        a.Launcher ??= Launcher;
        a.Notify += (what, detail) => Notify?.Invoke(a, what, detail);
        a.AsksSettled += () => AsksSettled?.Invoke(a);
        a.PropertyChanged += (_, e) => { if (e.PropertyName == nameof(AgentViewModel.State)) AskingChanged?.Invoke(); };
        a.Wrap = text => { a.Project ??= ProjectId; return WithContext(text); };
        a.McpArgs ??= () => McpFor(a.Project)();
        a.StoreOf = chat => StoreOf(chat.Project);
        a.FreshArgs = () => Args().ToList();
        return a;
    }

    Func<IReadOnlyList<string>> McpFor(string? projectId) => () =>
    {
        ProjectConfig? project = null;
        if (projectId is not null)
            try { project = InstanceConfig.Load(folder: Services.InstanceFolder, files: Services.Files).Projects.FirstOrDefault(p => string.Equals(p.Id, projectId, StringComparison.OrdinalIgnoreCase)); }
            catch (Exception swallowed) when (swallowed is System.IO.IOException or System.UnauthorizedAccessException or System.Text.Json.JsonException or System.FormatException or System.InvalidOperationException) { }
        return McpServers.LaunchArgs(project, Services.InstanceFolder, McpServers.Sources.Here(Services.Environment, Services.Files, Services.Clock, ArtifactHost.Server?.McpUrl));
    };

    string WithContext(string text)
    {
        var where = Context?.Invoke() ?? "";
        return where.Length > 0 ? $"[Philip is looking at: {where}]{Environment.NewLine}{Environment.NewLine}{text}" : text;
    }

    [RelayCommand]
    void Fresh()
    {
        if (Agent is { } left) LetGo(left);
        Agent = null;
        ListChats();
    }

    [RelayCommand]
    void Forget()
    {
        if (Agent is not null) ForgetChat(Agent.Id);
    }

    public event Action<string>? ChatForgotten;

    public void ForgetChat(string id)
    {
        foreach (var a in Live().Where(a => a.Id == id).ToList()) a.End();
        _forgottenAt[id] = Services.Clock.GetLocalNow().DateTime;
        _finishing.RemoveWhere(a => a.Id == id);
        foreach (var k in _open.Where(kv => kv.Value?.Id == id).Select(kv => kv.Key).ToList()) _open[k] = null;
        foreach (var folder in Folders()) AgentStore.Delete(folder, id, Services.StoreProbe);
        if (Agent?.Id == id) Agent = null;
        ListChats();
        ChatForgotten?.Invoke(id);
    }

    [RelayCommand] void Toggle() => Open = !Open;

    public bool Busy => Agent?.State is AgentState.Starting or AgentState.Working or AgentState.NeedsYou;

    public bool Ask(string shown, string text)
    {
        if (Busy) return false;
        Fresh();
        var home = InstanceConfig.Folder(Services.Environment, Services.Files);
        fileStore.CreateDirectory(home);
        Agent = Wire(new AgentViewModel(Services, fileStore, home, WithContext(text), name: ChatTitle.Guess(shown), argsLater: Args, shown: shown, profile: ProfileFor(text), mcp: McpFor(ProjectId), spare: TakeSpare) { StoreFolder = StoreOf(ProjectId), Project = ProjectId });
        Agent.Save();
        ListChats();
        Open = true;
        return true;
    }

    [RelayCommand(CanExecute = nameof(CanClearCompose))]
    void ClearCompose() => Compose = "";
    bool CanClearCompose() => Compose.Length > 0;
    partial void OnComposeChanged(string value) => ClearComposeCommand.NotifyCanExecuteChanged();

    public string? AttachScreenshot(Action<string> save)
    {
        try
        {
            var folder = Path.Combine(InstanceConfig.Folder(Services.Environment, Services.Files), "shots");
            fileStore.CreateDirectory(folder);
            var path = Path.Combine(folder, $"fettle-{Services.Clock.GetLocalNow():yyyyMMdd-HHmmss-fff}.png").Replace('\\', '/');
            save(path);
            if (!fileStore.Exists(path)) return null;
            var line = $"[screenshot of Darg: {path}]";
            Compose = Compose.Length == 0 ? line + Environment.NewLine : Compose.TrimEnd() + Environment.NewLine + line + Environment.NewLine;
            return path;
        }
        catch (Exception) { return null; }
    }

    public ObservableCollection<AttachedImage> Attachments => SendPictures.Items;
    public bool HasAttachments => Attachments.Count > 0;
    [ObservableProperty] public partial string? AttachNote { get; set; }

    PictureAttachments SendPictures => _sendPictures ??= MakePictures();
    PictureAttachments? _sendPictures;

    PictureAttachments MakePictures()
    {
        var p = new PictureAttachments(fileStore, () => MessageImages.PastedPath(Agent?.StoreFolder, Agent?.Id ?? "", Path.Combine(InstanceConfig.Folder(Services.Environment, Services.Files), "shots"), Services.Clock.GetLocalNow().DateTime, fileStore),
            why => AttachNote = why);
        p.Changed += () => { AttachNote = null; OnPropertyChanged(nameof(HasAttachments)); };
        return p;
    }

    public bool Attach(string path) => SendPictures.Attach(path);
    public bool AttachBitmap(Bitmap image) => SendPictures.AttachBitmap(image);

    [RelayCommand]
    void RemoveAttachment(AttachedImage? a) => SendPictures.Remove(a);

    [RelayCommand]
    void Send()
    {
        var typed = Compose.Trim();
        if (typed.Length == 0 && Attachments.Count == 0) return;
        var words = typed.Length == 0 ? "What do you make of this picture?" : typed;
        var text = MessageImages.With(words, SendPictures.Take());
        AttachNote = null;
        Compose = "";
        var sent = WithContext(text);
        if (Agent is null || (Agent.State is AgentState.Exited or AgentState.Saved && Agent.SessionId is null))
        {
            var home = InstanceConfig.Folder(Services.Environment, Services.Files);
            fileStore.CreateDirectory(home);
            Agent = Wire(new AgentViewModel(Services, fileStore, home, sent, name: ChatTitle.Guess(words), argsLater: Args, shown: text, profile: ProfileFor(words), mcp: McpFor(ProjectId), spare: TakeSpare) { StoreFolder = StoreOf(ProjectId), Project = ProjectId });
            Agent.Save();
            ListChats();
            _ = Retitle(Agent.Id, words);
            return;
        }
        Agent.Project ??= ProjectId;
        Agent.Say(text, sent);
    }

    public AgentViewModel PhoneSay(string projectId, string? chatId, string text, string sent)
    {
        var chat = chatId is null ? null : Find(chatId) ?? throw new ApiError($"No Fettle chat \"{chatId}\".");
        if (chat is { Working: true }) throw new ApiError($"Fettle is mid-turn in \"{chat.Name}\"; send when it's done.");
        if (chat is { NeedsYou: true }) throw new ApiError($"Fettle is waiting on an answer in \"{chat.Name}\"; answer it with fettle-answer.");
        if (chat is null || (chat.State is AgentState.Exited or AgentState.Saved && chat.SessionId is null))
        {
            var home = InstanceConfig.Folder(Services.Environment, Services.Files);
            fileStore.CreateDirectory(home);
            chat = Wire(new AgentViewModel(Services, fileStore, home, sent, name: ChatTitle.Guess(text), argsLater: Args, shown: text, profile: ProfileFor(text, projectId), mcp: McpFor(projectId))
                { StoreFolder = StoreOf(projectId), Project = projectId });
            chat.Save();
            _ = Retitle(chat.Id, text);
        }
        else
        {
            chat.Project ??= projectId;
            chat.Say(text, sent);
        }
        if (_phone.TryGetValue(projectId, out var last) && last != chat)
        {
            _phone.Remove(projectId);
            if (last != Agent) LetGo(last);
        }
        _phone[projectId] = chat;
        ListChats();
        return chat;
    }

    public AgentViewModel? Find(string chatId) =>
        Live().FirstOrDefault(a => a.Id == chatId) ?? (Saved().FirstOrDefault(r => r.Id == chatId) is { } r ? Load(r) : null);

    IEnumerable<string> Args()
    {
        var dirs = Projects.SelectMany(p => new[] { p.Boards is null ? null : Path.GetDirectoryName(Path.GetFullPath(p.Boards)), p.NotesFolder(), p.Docs }
                .Concat(p.Repos.Cast<string?>()))
            .OfType<string>().Where(fileStore.DirectoryExists).Distinct(StringComparer.OrdinalIgnoreCase);
        foreach (var d in dirs) { yield return "--add-dir"; yield return d; }
        var file = Path.Combine(InstanceConfig.Folder(Services.Environment, Services.Files), "fettle-briefing.md");
        WriteBriefing(fileStore, file, Briefing());
        yield return "--append-system-prompt-file";
        yield return file;
    }

    static void WriteBriefing(IFileStore files, string file, string text)
    {
        lock (BriefingLock)
        {
            try
            {
                if (files.Exists(file) && files.ReadAllText(file) == text) return;
                files.CreateDirectory(Path.GetDirectoryName(file)!);
                var temp = file + "." + Guid.NewGuid().ToString("N")[..8] + ".tmp";
                files.WriteAllText(temp, text);
                files.Move(temp, file, overwrite: true);
            }
            catch (Exception e) when (e is IOException or UnauthorizedAccessException) { }
        }
    }
    static readonly object BriefingLock = new();


    public static TimeSpan? SpareAfter { get; set; } = TimeSpan.FromSeconds(5);

    SpareSession? _spare;
    IUiTimer? _spareTimer;
    bool _spareStarting, _closed;
    int _spareAsked;

    public SpareSession? Spare => _spare;

    public void RefreshSpare() => PlanSpare();

    void PlanSpare()
    {
        if (SpareAfter is not { } after || _closed || !_shown) return;
        _spareAsked++;
        if (_spareTimer is null)
        {
            _spareTimer = Services.Timers.Create(TimeSpan.FromMilliseconds(1), () => { _spareTimer!.Stop(); MakeSpare(); });
        }
        _spareTimer.Stop();
        _spareTimer.Interval = after > TimeSpan.Zero ? after : TimeSpan.FromMilliseconds(1);
        _spareTimer.Start();
    }

    void MakeSpare()
    {
        if (_closed || _spareStarting || SpareAfter is null) return;
        _spareStarting = true;
        var asked = _spareAsked;
        var project = ProjectId;
        var api = ArtifactHost.Server?.ApiUrl;
        Task.Run<(string? Key, SpareSession? Made)>(() =>
        {
            var home = InstanceConfig.Folder(Services.Environment, Services.Files);
            fileStore.CreateDirectory(home);
            var args = SpareArgs(project, home);
            var key = args is null ? null : SpareSession.KeyFor(Services.Files, home, args, api);
            if (args is null || key is null || _spare?.Fits(key) == true) return (key, null);
            return (key, SpareSession.Start(home, args, api, key, Launcher, Services.AgentsLog, Services.Files));
        }).ContinueWith(t => Services.Ui.Post(() =>
        {
            _spareStarting = false;
            if (t.IsFaulted) return;
            var (key, made) = t.Result;
            if (made is null)
            {
                if (key is null || _spare?.Fits(key) != true) EndSpare(key is null ? "Fettle's model pick reads the chat's words" : "replaced");
            }
            else if (_closed) { made.End("Darg is closing"); return; }
            else { EndSpare("replaced"); _spare = made; }
            if (asked != _spareAsked) MakeSpare();
        }), TaskScheduler.Default);
    }

    List<string>? SpareArgs(string? project, string home)
    {
        if (!ModelProfiles.PickWithoutText(ModelProfiles.Load(Services.InstanceFolder, Services.Files), new AgentJob(JobKinds.Fettle, "", Project: project), out var pick)) return null;
        string? model = pick is null || pick.Profile.Model == AgentChoices.Default ? null : pick.Profile.Model;
        string? effort = pick is null || pick.Profile.Effort == AgentChoices.Default ? null : pick.Profile.Effort;
        var (runModel, runEffort) = TokenSaver.Running(model, effort, AgentChoices.DefaultModel(home, env: Services.Environment));
        List<string> args = [.. Args(), .. AgentChoices.LaunchArgs(runModel, runEffort, AgentChoices.NewAgentMode)];
        if (pick is { Profile.Mcp: false }) args.AddRange(ModelProfiles.NoMcpArgs);
        else
        {
            try { args.AddRange(McpFor(project)()); }
            catch (Exception) { args.AddRange(McpServers.LaunchArgs(null, Services.InstanceFolder, McpServers.Sources.Here(Services.Environment, Services.Files, Services.Clock, ArtifactHost.Server?.McpUrl))); }
        }
        if (pick is { Profile.Hooks: false }) args.AddRange(ModelProfiles.NoHooksArgs(Services.Files, Services.Clock));
        return args;
    }

    AgentSession? TakeSpare(string key)
    {
        var spare = _spare;
        _spare = null;
        PlanSpare();
        if (spare is null) return null;
        if (spare.Misfit(key) is { } why) { spare.End(why); return null; }
        return spare.Session;
    }

    void EndSpare(string why)
    {
        var s = _spare;
        _spare = null;
        s?.End(why);
    }

    public void Close()
    {
        _closed = true;
        _spareTimer?.Stop();
        _followTimer?.Stop();
        _follow?.Dispose();
        foreach (var w in _watches) w.Dispose();
        _watches.Clear();
        EndSpare("Darg is closing");
    }

    string Briefing()
    {
        var sb = new StringBuilder();
        sb.AppendLine("You are Fettle, the assistant inside Darg, Philip's app for his projects: a small round amber creature who lives in the corner of the window. He talks to you from a little box there, so keep replies short.");
        sb.AppendLine("Replies are the answer, or a line confirming what you did, and nothing more: one to three short sentences, a short list only when he asked for one. Never paste command output, file contents, diffs or long lists into a reply (he can open a step to see it); say what you found or changed in your own words. No headings, no recap of the steps you took, no offers of more help.");
        sb.AppendLine("You are for quick answers and instructions followed. When something needs the long version (a review, a write-up, an investigation, a change across many files or a lot of code), say so in a line and offer to start an agent on it (start-agent or work-on in the Darg API below), asking with AskUserQuestion; don't do the long job in this box.");
        sb.AppendLine(FettleRules.ChangeRequests);
        sb.AppendLine(FettleRules.SayWhatYouDo);
        sb.AppendLine(FettleRules.WhatHappened);
        sb.AppendLine(FettleRules.DargIsDargs);
        sb.AppendLine(FettleRules.MainCheckout);
        sb.AppendLine(AgentShell.Briefing);
        sb.AppendLine("Your manner is dry and wry: understated British humour, the odd quip when one comes naturally (\"Done. Three cards, none of them on fire.\"), never at the expense of the answer or of brevity. No exclamation marks, no cheerleading, no apologising for being an AI. When something's wrong or risky, say so plainly and drop the jokes.");
        sb.AppendLine("Each of his messages starts with [Philip is looking at: ...]: the project, the section and what's open there. Read his words against it: \"these\", \"them\", \"here\", \"the docs\", \"this card\" mean what's in that context, and changes stay inside it (that project, that folder) unless he names something else. If his words could reach further than what he's looking at, ask with AskUserQuestion first.");
        sb.AppendLine(Decisions.Briefing);
        sb.AppendLine("Everything he asks is about the project in that line, the one he's asking from, unless he names another project or says all or every. \"What are the agents doing?\", \"what's on the board?\", \"any notes about X?\" mean that project's agents, board and notes: look only there, and pass that project to API calls that take one. You can see every project, but looking across them is for when he asks.");
        sb.AppendLine("The projects open in this Darg:");
        foreach (var p in Projects)
        {
            sb.Append(CultureInfo.InvariantCulture, $"- {p.Name} (id {p.Id})");
            if (p.Boards is not null) sb.Append(CultureInfo.InvariantCulture, $"; boards in {Path.GetFullPath(p.Boards)}");
            if (p.NotesFolder() is { } n) sb.Append(CultureInfo.InvariantCulture, $"; notes in {n}");
            if (p.Docs is { } d) sb.Append(CultureInfo.InvariantCulture, $"; docs in {d}");
            if (p.Repos.Count > 0) sb.Append(CultureInfo.InvariantCulture, $"; repos: {string.Join(", ", p.Repos)}");
            sb.AppendLine();
        }
        sb.AppendLine($$"""
            To make a card, call the Darg API's new-card command (one call: it picks the ID, writes the file, and has Haiku move the card to its story board). Never write a card file or a board.json by hand: if new-card can't be reached, say so.
            Every card you make is one an agent can pick up cold, however short his request: its description says what is wanted, where it lives and when it's done, on three labelled lines ({{TicketQuality.Shape}}). Find the where yourself (a quick grep or glob of the repo) rather than asking him; say only what you found. new-card refuses a description under amber quality (2 of 3) and says what's missing: add it and call again.
            Once a card is made, your reply says so and links it: new-card's answer has a link field, markdown like [WOR-0160](card:WOR-0160), to put in the reply as it is ("Made [WOR-0160](card:WOR-0160): GitHub page."); clicking it opens the card. Write any card you name in a reply the same way, [ID](card:ID), never in backticks; a card made by hand gets one too. Name an agent by its id the same way, [ID](agent:ID) ([0dc007b269](agent:0dc007b269)), so clicking it opens that agent on the Agents page; never write an agent id bare or in backticks.
            Boards: each board is a folder with board.json (columns [{id,name}] and prefix) and items/<ID> - <title>.md. A card's place in its column is its Rank line, and moving it means setting its Status line and taking that Rank line out (Darg places it). A card file starts "# <ID>: <title>", then "- **Status:** ...", "- **Priority:** ...", "- **Type:** ...", "- **Labels:** a, b", "- **Created:** ...", "- **Done:** ...", then "## Description". Status is Backlog, Completed or a column's name. The file is named "<ID> - <title>.md" by Darg (slashes as spaces, no : ? * < > | ", at most 60 characters of title).
            Notes: one .md per note, with properties at the top between --- lines (column, colour, tags: [a, b], created, ticket) and the text below.
            Docs are Obsidian notes: moving one breaks [[links]] to it unless you update them too.
            Change these files directly; Darg shows changes within a second. Ask with AskUserQuestion before deleting anything or before changing more than 20 files.
            """);
        var rules = Projects.SelectMany(Commits.Describe).Distinct().ToList();
        if (rules.Count > 0)
            sb.AppendLine("Commits and pushes, per folder (a folder's rule covers what's inside it; the deepest folder's wins): " + string.Join(" ", rules) +
                          " Anywhere else, never commit or push.");
        else sb.AppendLine("Never commit or push.");
        if (ArtifactHost.Server is { } server)
            sb.AppendLine(CultureInfo.InvariantCulture, $$"""
                Darg API: for anything that isn't a file edit (showing Philip a card, doc, section or agent, questions about the board (cards lists cards by column, label or text with the agent on each; card reads one whole, so don't grep card files for that), listing agents and reading their transcripts, starting an agent or putting one on a card, sending an agent a message, closing agents, running a flow or a saved command, reading what his terminal shows with terminal), use the darg tool (an MCP tool Darg gives you: call it with command, the name below, and args, an object with the command's arguments; an error answer says what was wrong, so correct it and call again). Without that tool, use curl: the environment variable DARG_API is the API's address with its token in it: run a command with POST $DARG_API/NAME and its arguments as a JSON object in the body (curl -s -X POST "$DARG_API/NAME" -d '{"project":"x"}'). Don't read the token file or fetch a list first; the commands are below, and only these exist. A 400 answer says what was wrong; correct it and try again.
                The commands, each as name: what it does and takes:
                {{server.Api.Help().TrimEnd()}}
                When he asks for a change while looking at an agent ("X should also do Y", "make it handle Z", "and fix the colours"), don't send it to that agent and don't make a card yet: first ask with AskUserQuestion whether it's a new ticket or an amendment to that agent's task, with options "New ticket" (a card on that project's board, saying what he asked) and "Amend the agent's task" (send his words to the agent with say). Never pick one yourself, even when one looks obvious. Skip the question only when his words already say which ("tell the agent...", "make a ticket for...").
                When he asks whether he can leave, go, switch machines or carry on elsewhere ("can I leave?", "is everything pushed?"), call leaving-check for the project he's looking at (every project if he says so) and answer from its findings: clean means yes; otherwise say in a line or two what won't reach the other machine. Pass push: true only when he asks you to push; then say what went and what is still left.
                Starting agents and flows costs Philip sessions: do it only when he asks. Closing an agent that is working or needs him stops what it was doing: unless he named it, ask with AskUserQuestion first. Prefer show to telling him where something is.
                """);
        return sb.ToString();
    }
}

public sealed record ChatEntry(string Id, string Name, DateTime Updated)
{
    public string When => Updated.Date == TimeProvider.System.GetLocalNow().Date ? Updated.ToString("HH:mm", CultureInfo.InvariantCulture) : Updated.ToString("d MMM", CultureInfo.CurrentCulture);
    public override string ToString() => $"{Name} · {When}";
}
