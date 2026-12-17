using System.Globalization;
using System.Collections.Concurrent;
using System.Collections.ObjectModel;
using System.Text;
using System.Text.RegularExpressions;
using Avalonia.Media.Imaging;
using Avalonia.Threading;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using Darg.Core;

namespace Darg.Desktop.ViewModels;

/// <summary>Fettle (once called Bench), the mascot: Claude sessions for the whole instance. It can see every project's
/// boards, notes, docs and repos (--add-dir) and is told how the board and note files are laid out.
/// Every message carries a line saying what Philip is looking at (project, section, open doc or card),
/// so "sort these into folders" means the docs he has open, not every project's. Chats are kept: New
/// chat starts another, and the list switches back to an old one (resuming its session). Each chat
/// belongs to the project it was started in and lists only there, like a project's own agents;
/// switching project tabs switches Bench to that project's chat, leaving the other one running.</summary>
public partial class MascotViewModel(IReadOnlyList<ProjectConfig> projects, IShellOpen shell, IFileStore fileStore, DesktopSeams services, IFileWatch? files = null) : ObservableObject, IPictureTarget
{
    internal DesktopSeams Services { get; } = services;
    static readonly ObservableCollection<TranscriptItem> Nothing = [];
    /// <summary>The instance's projects (updated when Setup saves; a session already running keeps what it was given).</summary>
    public IReadOnlyList<ProjectConfig> Projects
    {
        get => _projects;
        set { _projects = value; _stores = KeepStores(value, Services.InstanceFolder, Services.Home); PlanSpare(); if (_watching) WatchChats(); } // the briefing lists them: a spare started before is stale
    }
    IReadOnlyList<ProjectConfig> _projects = projects;
    /// <summary>Each project's chats folder (key "" for none), worked out once per project list (WOR-0361): <see cref="AgentStore.ChatsFolder"/>
    /// reads instance.json's stamp and every repo's folder, which every chat's save asked for on the UI thread. Filled on the
    /// pool as the list is set; a folder asked for before that is worked out there and then, once.</summary>
    ChatStores _stores = KeepStores(projects, services.InstanceFolder, services.Home);

    sealed class ChatStores(string instance, string home)
    {
        readonly ConcurrentDictionary<string, string> _byProject = new(StringComparer.OrdinalIgnoreCase);
        /// <summary>Chats of no project: a plain path under the instance, no file read.</summary>
        public string None { get; } = AgentStore.ChatsFolder(null, instance, home);
        public string Of(string project) => _byProject.GetOrAdd(project, p => AgentStore.ChatsFolder(p, instance, home));
    }

    static ChatStores KeepStores(IReadOnlyList<ProjectConfig> list, string instance, string home)
    {
        var stores = new ChatStores(instance, home); // the instance as the list is set, not whichever a later call sees
        var ids = list.Select(p => p.Id).ToList();
        _ = Task.Run(() =>
        {
            foreach (var id in ids)
                try { stores.Of(id); }
                catch (Exception swallowed) { System.Diagnostics.Trace.WriteLine($"MascotViewModel: {swallowed.Message}"); } // worked out again when first needed
        });
        return stores;
    }
    /// <summary>Set by the app: a line saying what Philip is looking at right now.</summary>
    public Func<string>? Context { get; set; }

    [ObservableProperty] [NotifyPropertyChangedFor(nameof(Items), nameof(HasChat))] public partial AgentViewModel? Agent { get; set; }
    [ObservableProperty] public partial bool Open { get; set; }
    [ObservableProperty] public partial string Compose { get; set; } = "";
    public ObservableCollection<TranscriptItem> Items => Agent?.Items ?? Nothing;
    public bool HasChat => Agent is not null;
    public event Action<AgentViewModel, string, string>? Notify;
    public event Action<AgentViewModel>? AsksSettled;

    /// <summary>Saved chats, newest first, to switch between.</summary>
    public ObservableCollection<ChatEntry> Chats { get; } = [];
    [ObservableProperty] public partial ChatEntry? SelectedChat { get; set; }
    bool _listing, _shown;
    /// <summary>The project on screen: its chats are the ones listed. Null: no project (every chat lists).</summary>
    public string? ProjectId { get; private set; }
    /// <summary>The chat each project had open, kept (and running) while another project is on screen.</summary>
    readonly Dictionary<string, AgentViewModel?> _open = new(StringComparer.OrdinalIgnoreCase);
    /// <summary>Chats left mid-turn (+ New chat, another chat picked), still running until that turn ends (WOR-0157).</summary>
    readonly HashSet<AgentViewModel> _finishing = [];
    /// <summary>The chat the phone is in, per project (AND-0007): kept running whatever the desktop shows.</summary>
    readonly Dictionary<string, AgentViewModel> _phone = new(StringComparer.OrdinalIgnoreCase);

    /// <summary>Where a chat of <paramref name="project"/> is saved (AGE-0003): that project's <c>.darg/chats</c>, or the
    /// instance's folder for a chat of no project (or of one this instance doesn't list, so it still lists somewhere).</summary>
    string StoreOf(string? project)
    {
        var stores = _stores;
        return project is not null && Projects.Any(p => string.Equals(p.Id, project, StringComparison.OrdinalIgnoreCase)) ? stores.Of(project) : stores.None;
    }

    /// <summary>Every folder a chat can be saved in: each project's, and the one for none.</summary>
    List<string> Folders()
    {
        var stores = _stores;
        return Projects.Select(p => stores.Of(p.Id)).Append(stores.None).Distinct(StringComparer.OrdinalIgnoreCase).ToList();
    }

    /// <summary>The saved chats, newest first: every project's, or one project's and those of none.</summary>
    public List<AgentRecord> Saved(string? project = null) =>
        AgentStore.ListAll(project is null ? Folders() : [StoreOf(project), AgentStore.ChatsFolder(null, Services.InstanceFolder, Services.Home)]);

    /// <summary>Tidy the saved chats at start-up. Chats with no real title yet (older ones were "Bench" or a
    /// cut-off first message) get one. Chats from before chats had a project get the one whose name they
    /// mention, and move to its folder; one that names none stays in every project's list. A chat saved in another
    /// folder than its project's moves there. The list itself comes with ShowProject.</summary>
    public void Restore()
    {
        foreach (var folder in Folders())
            foreach (var r in AgentStore.List(folder))
            {
                var guessed = false;
                if (r.Project is null && Guess(r) is { } p) { r.Project = p; guessed = true; }
                var home = StoreOf(r.Project);
                if (!SameFolder(home, folder)) AgentStore.Move(folder, home, r); // its pictures with it (AGE-0004)
                else if (guessed) AgentStore.Save(folder, r);
                if (NeedsTitle(r.Name) && r.Items.FirstOrDefault(i => i.Kind == "user")?.Text is { } first) _ = Retitle(r.Id, first);
            }
        WatchChats();
    }

    // ---- The chats follow the disk (AGE-0007): a chat a pull adds, changes or deletes in any chats folder shows in the
    // list, read off the UI thread once changes stop for a moment. A chat loaded here that isn't live is read again from
    // its changed record, or let go once its record is deleted; a live one is left alone, and its next save writes it back.

    readonly List<IFileWatcher> _watches = [];
    readonly IFileWatch _files = files ?? DiskFileWatch.Instance;
    bool _watching;
    DispatcherTimer? _followTimer;
    BackgroundRead<(DateTime At, Dictionary<string, List<AgentRecord>> ByFolder)>? _follow;
    readonly Dictionary<string, DateTime> _forgottenAt = [];

    /// <summary>Watch every folder a chat can be in (again, when the projects change).</summary>
    void WatchChats()
    {
        _watching = true;
        foreach (var w in _watches) w.Dispose();
        _watches.Clear();
        if (_closed) return;
        foreach (var folder in Folders())
            try
            {
                Directory.CreateDirectory(folder);
                var w = _files.Watch(folder, subfolders: true);
                void Poke(FileChange e)
                {
                    if (!AgentStore.IsRecordChange(folder, e.Path)) return;
                    StallWatch.Shared.Count("Watch.Chats");
                    Dispatcher.UIThread.Post(FollowSoon);
                }
                w.Changed += Poke;
                w.Lost += () => Dispatcher.UIThread.Post(FollowSoon);
                _watches.Add(w);
            }
            catch (Exception swallowed) { System.Diagnostics.Trace.WriteLine($"MascotViewModel: {swallowed.Message}"); } // a folder that can't be made or watched: its chats are as last read
    }

    /// <summary>Stop watching the chats folders until <see cref="Projects"/> is set again (DAR-0006: a project's first sync
    /// moves its <c>.darg</c>, which a watcher on its <c>chats</c> would stop).</summary>
    public void LetGoOfChats()
    {
        foreach (var w in _watches) w.Dispose();
        _watches.Clear();
    }

    void FollowSoon()
    {
        if (_closed) return;
        _followTimer ??= new DispatcherTimer(AgentsViewModel.FollowAfter, DispatcherPriority.Background, (_, _) => { _followTimer!.Stop(); _ = FollowNow(); });
        _followTimer.Stop();
        _followTimer.Start();
    }

    /// <summary>Read every chats folder and bring the list and the loaded chats to them now (the watcher's debounce calls this).</summary>
    public Task FollowNow()
    {
        if (_closed) return Task.CompletedTask;
        _followFolders = Folders(); // from the projects as they are now, here rather than on the reading thread
        _follow ??= new(ReadChats, Follow, _ => { });
        return _follow.Run();
    }
    volatile List<string> _followFolders = [];

    (DateTime, Dictionary<string, List<AgentRecord>>) ReadChats()
    {
        var at = DateTime.Now; // before the read: a save asked for after this may be missing from it
        var folders = _followFolders;
        return (at, folders.ToDictionary(f => f, f => AgentStore.List(f, cache: _chatCache), StringComparer.OrdinalIgnoreCase));
    }
    /// <summary>The chats last read (WOR-0320), so a chat's own saves read nothing back.</summary>
    readonly StoreCache _chatCache = new(services.StoreProbe);

    void Follow((DateTime At, Dictionary<string, List<AgentRecord>> ByFolder) read)
    {
        if (_closed) return;
        using var timing = StallWatch.Shared.Section("Fettle.Follow");
        foreach (var (id, _) in _forgottenAt.Where(kv => kv.Value < read.At).ToList()) _forgottenAt.Remove(id);
        var all = read.ByFolder.Values.SelectMany(l => l).GroupBy(r => r.Id).Select(g => g.First()).OrderByDescending(r => r.Updated).ToList();
        // the chats loaded on the desktop (on screen, or kept for another project) may follow; the phone's and the ones
        // finishing a turn count as live
        var held = _phone.Values.Concat(_finishing).ToHashSet();
        var listed = Live().Where(a => !a.Gone).Select(a => held.Contains(a) ? a.Listed() with { Live = true } : a.Listed());
        var changes = StoreFollow.Diff(all, listed, read.At, _forgottenAt, Machines.This(env: Services.Environment, instanceFolder: Services.InstanceFolder));
        // a file that's there but wouldn't read (a pull writing it now) isn't gone: its write brings another read
        foreach (var id in changes.Removed.Where(id => !read.ByFolder.Keys.Any(f => File.Exists(AgentStore.PathOf(f, id)))))
        {
            foreach (var a in Live().Where(a => a.Id == id).ToList()) { a.Gone = true; a.End(); }
            foreach (var k in _open.Where(kv => kv.Value?.Id == id).Select(kv => kv.Key).ToList()) _open[k] = null;
            if (Agent?.Id == id) Agent = null;
            ChatForgotten?.Invoke(id);
        }
        foreach (var r in changes.Changed.Concat(changes.TakenOver)) // AGE-0006: taken over on another machine, its session here ends too
        {
            var old = Live().FirstOrDefault(a => a.Id == r.Id);
            if (old is null) continue;
            var fresh = Wire(new AgentViewModel(Services, r, StoreOf(r.Project), fileStore) { Compose = old.Compose });
            fresh.ArrivedFromDisk();
            old.Gone = true; // the old copy never saves over the new one
            old.End();
            foreach (var k in _open.Where(kv => kv.Value == old).Select(kv => kv.Key).ToList()) _open[k] = fresh;
            if (Agent == old) Agent = fresh;
            foreach (var k in _phone.Where(kv => kv.Value == old).Select(kv => kv.Key).ToList()) _phone[k] = fresh;
            _finishing.Remove(old);
            if (changes.TakenOver.Contains(r)) fresh.NoteTakenOver();
            ChatReloaded?.Invoke(fresh);
        }
        var shown = new[] { StoreOf(ProjectId), AgentStore.ChatsFolder(null, Services.InstanceFolder, Services.Home) }.Distinct(StringComparer.OrdinalIgnoreCase)
            .SelectMany(f => read.ByFolder.TryGetValue(f, out var l) ? l : []);
        ShowChats(shown.GroupBy(r => r.Id).Select(g => g.First()).OrderByDescending(r => r.Updated).Where(r => Mine(r.Project)));
    }

    /// <summary>A chat was read again from its record changed on disk: a view showing the old copy shows this one.</summary>
    public event Action<AgentViewModel>? ChatReloaded;

    static bool SameFolder(string a, string b) =>
        string.Equals(Path.TrimEndingDirectorySeparator(Path.GetFullPath(a)), Path.TrimEndingDirectorySeparator(Path.GetFullPath(b)), StringComparison.OrdinalIgnoreCase);

    string? Guess(AgentRecord r)
    {
        var text = r.Name + " " + r.Items.FirstOrDefault(i => i.Kind == "user")?.Text;
        var named = Projects.Where(p => Regex.IsMatch(text, $@"\b{Regex.Escape(p.Name)}\b", RegexOptions.IgnoreCase)).ToList();
        return named.Count == 1 ? named[0].Id : null;
    }

    bool Mine(string? project) => ProjectId is null || project is null || string.Equals(project, ProjectId, StringComparison.OrdinalIgnoreCase);

    /// <summary>The project on screen changed: Fettle shows that project's chats, and the chat it had open
    /// (the newest saved one, the first time). The chat left behind keeps running and still notifies.</summary>
    public void ShowProject(string? projectId)
    {
        if (_shown && string.Equals(projectId, ProjectId, StringComparison.OrdinalIgnoreCase)) return;
        _shown = true; // no save here: a chat saves after every turn, and saving bumps its time in the list
        if (ProjectId is not null) _open[ProjectId] = Agent;
        ProjectId = projectId;
        if (projectId is not null && _open.TryGetValue(projectId, out var kept)) Agent = kept;
        else Agent = Saved(projectId).FirstOrDefault(r => Mine(r.Project)) is { } newest ? Load(newest) : null;
        ListChats();
        PlanSpare(); // its MCP servers are this project's
    }

    /// <summary>The project a Bench chat belongs to (for a notification about it), or null.</summary>
    public string? ProjectOf(string chatId) =>
        Live().FirstOrDefault(a => a.Id == chatId)?.Project ?? Saved().FirstOrDefault(r => r.Id == chatId)?.Project;

    /// <summary>Open a chat by id, in whatever project is on screen (after the caller has switched to its project).</summary>
    public void OpenChat(string chatId)
    {
        if (Agent?.Id != chatId && Chats.FirstOrDefault(c => c.Id == chatId) is { } c) SelectedChat = c;
    }

    /// <summary>Save every live chat, each project's (on closing, so nothing since the last turn is lost).</summary>
    public void SaveAll() { foreach (var a in Live()) a.Save(); }

    /// <summary>A saved chat as an agent: the live one if it's already open somewhere (an untagged chat lists in every project).</summary>
    AgentViewModel Load(AgentRecord r) => Live().FirstOrDefault(a => a.Id == r.Id) ?? Wire(new AgentViewModel(Services, r, StoreOf(r.Project), fileStore));

    /// <summary>The chats running or open now: the one on screen, each other project's, and those finishing a turn.</summary>
    public IEnumerable<AgentViewModel> Live() => _open.Values.Append(Agent).Concat(_finishing).Concat(_phone.Values).OfType<AgentViewModel>().Distinct();

    /// <summary>Held open somewhere other than the desktop's box: another project's, or the phone's.</summary>
    bool HeldElsewhere(AgentViewModel a) => _open.Values.Contains(a) || _phone.Values.Contains(a);

    /// <summary>A chat is no longer on screen. Its session ends, unless another project has it open or it's mid-turn:
    /// ending it then cut Fettle off after the work and before the reply, which came back to nothing (WOR-0157: a
    /// request, + New chat to type the next, and the first one's card was made with no word said). A chat mid-turn
    /// runs on, saving and notifying as ever, and its session ends once the turn has (unless it's back on screen).</summary>
    void LetGo(AgentViewModel left)
    {
        left.Save();
        if (HeldElsewhere(left)) return; // another project, or the phone, has it open: it carries on there
        if (!left.Working && !left.NeedsYou) { left.End(); return; }
        if (!_finishing.Add(left)) return;
        left.TurnEnded += Ended;
        // posted: not from inside the session's own event
        void Ended(bool _) => Dispatcher.UIThread.Post(() =>
        {
            if (left.Working || left.NeedsYou) return; // carried on (a message from the Agents view): wait for that turn
            left.TurnEnded -= Ended;
            _finishing.Remove(left);
            if (left != Agent && !HeldElsewhere(left)) left.End();
        });
    }

    static bool NeedsTitle(string name) => name is "Bench" or "" || name.EndsWith('…');

    /// <summary>Give a chat a short title (Haiku, else a guess from the words) and save it.</summary>
    async Task Retitle(string id, string firstMessage)
    {
        var title = await Task.Run(() => ChatTitle.Make(firstMessage, launcher: Launcher)); // Haiku's process starts off the UI thread (WOR-0076)
        if (Live().FirstOrDefault(a => a.Id == id) is { } live) { live.Name = title; live.Save(); }
        else if (Saved().FirstOrDefault(r => r.Id == id) is { } r) { r.Name = title; AgentStore.Save(StoreOf(r.Project), r); }
        ListChats();
    }

    void ListChats() => ShowChats(Saved(ProjectId).Where(r => Mine(r.Project)));

    /// <summary>Bring the list to these chats in place (AGE-0007): an entry that hasn't changed keeps its row.</summary>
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

    /// <summary>A new chat's model profile (WOR-0034): by a "kind: fettle" rule, else by what was asked.</summary>
    ProfilePicking ProfileFor(string text, string? project = null)
    {
        var job = new AgentJob(JobKinds.Fettle, text, Project: project ?? ProjectId);
        return ModelProfiles.StartPick(job, () => ModelProfiles.Load(Services.InstanceFolder), launcher: Launcher); // off the UI thread, as in AgentsViewModel.Start
    }

    /// <summary>What starts Fettle's claude (WOR-0492); null: the real one.</summary>
    public IAgentLauncher? Launcher { get; set; }

    AgentViewModel Wire(AgentViewModel a)
    {
        a.Shell = shell;
        a.Launcher ??= Launcher;
        a.Notify += (what, detail) => Notify?.Invoke(a, what, detail);
        a.AsksSettled += () => AsksSettled?.Invoke(a);
        // typed in the Agents view too, it still hears where Philip is, and an untagged chat joins the project it carries on in
        a.Wrap = text => { a.Project ??= ProjectId; return WithContext(text); };
        a.McpArgs ??= () => McpFor(a.Project)();
        // saved in its project's folder, which follows the project it joins (AGE-0003)
        a.StoreOf = chat => StoreOf(chat.Project);
        // resumed, it works across this machine's projects as they are now, not the ones it was saved with (AGE-0003)
        a.FreshArgs = () => Args().ToList();
        return a;
    }

    /// <summary>A chat's MCP flags (WOR-0208): the servers ticked for its project, read from instance.json as it starts
    /// (the Context page saves there; Projects may be an older copy); none for a chat of no project.</summary>
    Func<IReadOnlyList<string>> McpFor(string? projectId) => () =>
    {
        ProjectConfig? project = null;
        if (projectId is not null)
            try { project = InstanceConfig.Load(folder: Services.InstanceFolder).Projects.FirstOrDefault(p => string.Equals(p.Id, projectId, StringComparison.OrdinalIgnoreCase)); }
            catch (Exception swallowed) when (swallowed is System.IO.IOException or System.UnauthorizedAccessException or System.Text.Json.JsonException or System.FormatException or System.InvalidOperationException) { } // unreadable: no servers rather than no chat
        return McpServers.LaunchArgs(project, Services.InstanceFolder, McpServers.Sources.Here(Services.Environment));
    };

    string WithContext(string text)
    {
        var where = Context?.Invoke() ?? "";
        return where.Length > 0 ? $"[Philip is looking at: {where}]{Environment.NewLine}{Environment.NewLine}{text}" : text;
    }

    /// <summary>Start a new chat. The current one is kept in the list.</summary>
    [RelayCommand]
    void Fresh()
    {
        if (Agent is { } left) LetGo(left);
        Agent = null;
        ListChats();
    }

    /// <summary>Forget the open chat (Claude Code keeps its own history).</summary>
    [RelayCommand]
    void Forget()
    {
        if (Agent is not null) ForgetChat(Agent.Id);
    }

    /// <summary>A chat was forgotten (its id): a view showing it lets go.</summary>
    public event Action<string>? ChatForgotten;

    /// <summary>Forget a chat by id, open or not (the × in the Agents view's Fettle chats): its session ends
    /// wherever it's open, in any project, and its saved file goes. Claude Code keeps its own history.</summary>
    public void ForgetChat(string id)
    {
        foreach (var a in Live().Where(a => a.Id == id).ToList()) a.End();
        _forgottenAt[id] = DateTime.Now; // a read of the folders already under way still has it (AGE-0007)
        _finishing.RemoveWhere(a => a.Id == id);
        foreach (var k in _open.Where(kv => kv.Value?.Id == id).Select(kv => kv.Key).ToList()) _open[k] = null;
        foreach (var folder in Folders()) AgentStore.Delete(folder, id, Services.StoreProbe);
        if (Agent?.Id == id) Agent = null;
        ListChats();
        ChatForgotten?.Invoke(id);
    }

    [RelayCommand] void Toggle() => Open = !Open;

    /// <summary>Fettle is in the middle of something in the chat on screen.</summary>
    public bool Busy => Agent?.State is AgentState.Starting or AgentState.Working or AgentState.NeedsYou;

    /// <summary>A job from a button elsewhere (Organise on the notes wall): a new chat with this message,
    /// shown as <paramref name="shown"/>, with the box opened. The chat that was open stays in the list.
    /// False, and nothing sent, while the open chat is busy: ending it would cut Fettle off mid-turn.</summary>
    public bool Ask(string shown, string text)
    {
        if (Busy) return false;
        Fresh();
        var home = InstanceConfig.Folder(env: Services.Environment);
        Directory.CreateDirectory(home);
        Agent = Wire(new AgentViewModel(Services, fileStore, home, WithContext(text), name: ChatTitle.Guess(shown), argsLater: Args, shown: shown, profile: ProfileFor(text), mcp: McpFor(ProjectId), spare: TakeSpare) { StoreFolder = StoreOf(ProjectId), Project = ProjectId });
        Agent.Save();
        ListChats();
        Open = true;
        return true;
    }

    /// <summary>WOR-0190: empties what's typed in the box; sends nothing, leaves the chat alone. Disabled while the box is empty.</summary>
    [RelayCommand(CanExecute = nameof(CanClearCompose))]
    void ClearCompose() => Compose = "";
    bool CanClearCompose() => Compose.Length > 0;
    partial void OnComposeChanged(string value) => ClearComposeCommand.NotifyCanExecuteChanged();

    /// <summary>WOR-0256: a screenshot of the app taken from the box: <paramref name="save"/> writes the PNG to the path
    /// given (in the instance's <c>shots</c> folder, which Fettle works from), and a line naming it goes into what's
    /// typed, for Fettle to read when it's sent. Returns the path, or null when nothing could be saved.</summary>
    public string? AttachScreenshot(Action<string> save)
    {
        try
        {
            var folder = Path.Combine(InstanceConfig.Folder(env: Services.Environment), "shots");
            Directory.CreateDirectory(folder);
            var path = Path.Combine(folder, $"fettle-{DateTime.Now:yyyyMMdd-HHmmss-fff}.png").Replace('\\', '/');
            save(path);
            if (!File.Exists(path)) return null;
            var line = $"[screenshot of Darg: {path}]";
            Compose = Compose.Length == 0 ? line + Environment.NewLine : Compose.TrimEnd() + Environment.NewLine + line + Environment.NewLine;
            return path;
        }
        catch (Exception) { return null; } // a window that won't render: no attachment, the box left as it was
    }

    /// <summary>Pictures pasted (Ctrl+V), dropped or picked (📎) into the box (WOR-0401, as an agent's box takes them,
    /// WOR-0400), sent with the next message. Kept here, not on the chat: the box sends before a chat exists.</summary>
    public ObservableCollection<AttachedImage> Attachments => SendPictures.Items;
    public bool HasAttachments => Attachments.Count > 0;
    /// <summary>Why the last picture wasn't attached, shown under the box; cleared by the next one attached or a send.</summary>
    [ObservableProperty] public partial string? AttachNote { get; set; }

    PictureAttachments SendPictures => _sendPictures ??= MakePictures();
    PictureAttachments? _sendPictures;

    PictureAttachments MakePictures()
    {
        // a pasted picture goes with the chat open (AGE-0004), else into the instance's shots folder, where Fettle works
        var p = new PictureAttachments(() => MessageImages.PastedPath(Agent?.StoreFolder, Agent?.Id ?? "", Path.Combine(InstanceConfig.Folder(env: Services.Environment), "shots"), DateTime.Now, fileStore),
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
        // no session to carry on (never began, or saved without one): a new chat, not a message into the void (WOR-0133)
        if (Agent is null || (Agent.State is AgentState.Exited or AgentState.Saved && Agent.SessionId is null))
        {
            var home = InstanceConfig.Folder(env: Services.Environment);
            Directory.CreateDirectory(home);
            // a quick title from the words now, a better one from Haiku a few seconds later
            Agent = Wire(new AgentViewModel(Services, fileStore, home, sent, name: ChatTitle.Guess(words), argsLater: Args, shown: text, profile: ProfileFor(words), mcp: McpFor(ProjectId), spare: TakeSpare) { StoreFolder = StoreOf(ProjectId), Project = ProjectId });
            Agent.Save();
            ListChats();
            _ = Retitle(Agent.Id, words); // titled by its words, not its pictures' paths
            return;
        }
        Agent.Project ??= ProjectId; // as in Wire: an untagged chat joins the project it carries on in
        Agent.Say(text, sent);
    }

    /// <summary>A message from the phone (AND-0007, the fettle-say command): into <paramref name="chatId"/>, or a new chat
    /// in <paramref name="projectId"/> when there's none or it has no session to carry on. <paramref name="sent"/> carries
    /// the phone's own context line (<see cref="PhoneFettle.Message"/>), not the desktop's. The phone's chat stays
    /// running while the desktop shows other chats or projects; starting another lets the last one go, as + New chat does.</summary>
    public AgentViewModel PhoneSay(string projectId, string? chatId, string text, string sent)
    {
        var chat = chatId is null ? null : Find(chatId) ?? throw new ApiError($"No Fettle chat \"{chatId}\".");
        if (chat is { Working: true }) throw new ApiError($"Fettle is mid-turn in \"{chat.Name}\"; send when it's done.");
        if (chat is { NeedsYou: true }) throw new ApiError($"Fettle is waiting on an answer in \"{chat.Name}\"; answer it with fettle-answer.");
        if (chat is null || (chat.State is AgentState.Exited or AgentState.Saved && chat.SessionId is null))
        {
            var home = InstanceConfig.Folder(env: Services.Environment);
            Directory.CreateDirectory(home);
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

    /// <summary>A chat by id: a live one, else a saved one (loaded, not yet running).</summary>
    public AgentViewModel? Find(string chatId) =>
        Live().FirstOrDefault(a => a.Id == chatId) ?? (Saved().FirstOrDefault(r => r.Id == chatId) is { } r ? Load(r) : null);

    IEnumerable<string> Args()
    {
        var dirs = Projects.SelectMany(p => new[] { p.Boards is null ? null : Path.GetDirectoryName(Path.GetFullPath(p.Boards)), p.NotesFolder(), p.Docs }
                .Concat(p.Repos.Cast<string?>()))
            .OfType<string>().Where(Directory.Exists).Distinct(StringComparer.OrdinalIgnoreCase);
        foreach (var d in dirs) { yield return "--add-dir"; yield return d; }
        // WOR-0138: the briefing, with the whole command list, is far past what a .cmd shim's command line takes
        // (8191 characters), so it goes in a file; claude reads it whole
        var file = Path.Combine(InstanceConfig.Folder(env: Services.Environment), "fettle-briefing.md");
        WriteBriefing(file, Briefing());
        yield return "--append-system-prompt-file";
        yield return file;
    }

    /// <summary>The briefing file, rewritten only when it changes, aside and moved in: a spare (WOR-0235) writes it off the
    /// UI thread while a chat may be writing it too, and a session starting must never read half of one.</summary>
    static void WriteBriefing(string file, string text)
    {
        lock (BriefingLock)
        {
            try
            {
                if (File.Exists(file) && File.ReadAllText(file) == text) return;
                Directory.CreateDirectory(Path.GetDirectoryName(file)!);
                var temp = file + "." + Guid.NewGuid().ToString("N")[..8] + ".tmp";
                File.WriteAllText(temp, text);
                File.Move(temp, file, overwrite: true);
            }
            catch (Exception e) when (e is IOException or UnauthorizedAccessException) { } // a file in use: the one there stands
        }
    }
    static readonly object BriefingLock = new();

    // ---- A spare session (WOR-0235): a new chat's first reply waited on Claude Code starting up (node, the person's
    // SessionStart hooks, MCP servers: about 2.2 s of a 6.4 s first reply). One session is kept started and idle, as the
    // next new chat (Send, Ask) would start it, and handed to that chat; another is started after. Its args come from the
    // chat's own (Args, the model a rule picks, McpFor), and a chat takes it only when its own args and the files they name
    // match exactly (SpareSession.KeyFor), else it starts afresh and the spare is replaced. One at a time, for the project
    // on screen; nothing is sent to it. The phone's chat and resumed chats don't use it. It ends with the app (Close, and
    // Darg's job if it dies).

    /// <summary>How long after the project shows (or a spare is taken) the next spare starts, so it doesn't compete with
    /// Darg's own start-up; null: no spares (the integration tests, except those about it).</summary>
    public static TimeSpan? SpareAfter { get; set; } = TimeSpan.FromSeconds(5);

    SpareSession? _spare;
    DispatcherTimer? _spareTimer;
    bool _spareStarting, _closed;
    int _spareAsked; // bumped by every PlanSpare: one landing after a newer ask checks it still fits

    /// <summary>The spare waiting now, if any (tests, and what's ended on closing).</summary>
    public SpareSession? Spare => _spare;

    /// <summary>Something a new chat starts with changed (Optimise tokens): replace the spare now rather than at the next chat.</summary>
    public void RefreshSpare() => PlanSpare();

    /// <summary>Make sure a spare that fits the project on screen is there, after <see cref="SpareAfter"/>.</summary>
    void PlanSpare()
    {
        if (SpareAfter is not { } after || _closed || !_shown) return;
        _spareAsked++;
        if (_spareTimer is null)
        {
            _spareTimer = new DispatcherTimer(DispatcherPriority.Background);
            _spareTimer.Tick += (_, _) => { _spareTimer.Stop(); MakeSpare(); };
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
        // reading profiles.md and instance.json and writing the briefing and MCP files, and the process start: off the UI thread
        Task.Run<(string? Key, SpareSession? Made)>(() =>
        {
            var home = InstanceConfig.Folder(env: Services.Environment);
            Directory.CreateDirectory(home);
            var args = SpareArgs(project, home);
            var key = args is null ? null : SpareSession.KeyFor(home, args, api);
            if (args is null || key is null || _spare?.Fits(key) == true) return (key, null);
            return (key, SpareSession.Start(home, args, api, key, Launcher, Services.AgentsLog));
        }).ContinueWith(t => Dispatcher.UIThread.Post(() =>
        {
            _spareStarting = false;
            if (t.IsFaulted) return; // claude not found, and the like: a chat says so when it starts
            var (key, made) = t.Result;
            if (made is null)
            {
                // none needed (the one there fits), or none possible (the pick depends on the words): end one that doesn't fit
                if (key is null || _spare?.Fits(key) != true) EndSpare(key is null ? "Fettle's model pick reads the chat's words" : "replaced");
            }
            else if (_closed) { made.End("Darg is closing"); return; }
            else { EndSpare("replaced"); _spare = made; }
            if (asked != _spareAsked) MakeSpare(); // the project or briefing changed while it started
        }), TaskScheduler.Default);
    }

    /// <summary>The args a new chat in <paramref name="project"/> would start with, as Begin makes them; null when its model
    /// depends on what is asked (Haiku picks), so no spare could match.</summary>
    List<string>? SpareArgs(string? project, string home)
    {
        if (!ModelProfiles.PickWithoutText(ModelProfiles.Load(instanceFolder: Services.InstanceFolder), new AgentJob(JobKinds.Fettle, "", Project: project), out var pick)) return null;
        string? model = pick is null || pick.Profile.Model == AgentChoices.Default ? null : pick.Profile.Model;
        string? effort = pick is null || pick.Profile.Effort == AgentChoices.Default ? null : pick.Profile.Effort;
        var (runModel, runEffort) = TokenSaver.Running(model, effort, AgentChoices.DefaultModel(home, env: Services.Environment));
        List<string> args = [.. Args(), .. AgentChoices.LaunchArgs(runModel, runEffort, AgentChoices.NewAgentMode)];
        if (pick is { Profile.Mcp: false }) args.AddRange(ModelProfiles.NoMcpArgs); // WOR-0467, where Begin puts them
        else
        {
            try { args.AddRange(McpFor(project)()); }
            catch (Exception) { args.AddRange(McpServers.LaunchArgs(null, Services.InstanceFolder, McpServers.Sources.Here(Services.Environment))); }
        }
        if (pick is { Profile.Hooks: false }) args.AddRange(ModelProfiles.NoHooksArgs()); // WOR-0236, where Begin puts them
        return args;
    }

    /// <summary>A new chat's first session (AgentViewModel's spare hook, given the <see cref="SpareSession.KeyFor"/> of what
    /// it would start with, made from file texts read on the pool, WOR-0342): the spare, when it was started with exactly
    /// that; else null, and the spare (if any) is ended. Either way another is planned.</summary>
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

    /// <summary>The app is closing: the spare ends and none starts again.</summary>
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
        // WOR-0089: the box is small; full detail is what agents are for
        sb.AppendLine("Replies are the answer, or a line confirming what you did, and nothing more: one to three short sentences, a short list only when he asked for one. Never paste command output, file contents, diffs or long lists into a reply (he can open a step to see it); say what you found or changed in your own words. No headings, no recap of the steps you took, no offers of more help.");
        sb.AppendLine("You are for quick answers and instructions followed. When something needs the long version (a review, a write-up, an investigation, a change across many files or a lot of code), say so in a line and offer to start an agent on it (start-agent or work-on in the Darg API below), asking with AskUserQuestion; don't do the long job in this box.");
        sb.AppendLine(FettleRules.ChangeRequests); // WOR-0132
        sb.AppendLine(FettleRules.SayWhatYouDo); // WOR-0157
        sb.AppendLine(FettleRules.DargIsDargs); // DAR-0008: git in a main checkout once cost 210 cards
        sb.AppendLine(FettleRules.MainCheckout);
        sb.AppendLine(AgentShell.Briefing); // WOR-0313: PowerShell and the dedicated tools, no bash pipelines
        sb.AppendLine("Your manner is dry and wry: understated British humour, the odd quip when one comes naturally (\"Done. Three cards, none of them on fire.\"), never at the expense of the answer or of brevity. No exclamation marks, no cheerleading, no apologising for being an AI. When something's wrong or risky, say so plainly and drop the jokes.");
        sb.AppendLine("Each of his messages starts with [Philip is looking at: ...]: the project, the section and what's open there. Read his words against it: \"these\", \"them\", \"here\", \"the docs\", \"this card\" mean what's in that context, and changes stay inside it (that project, that folder) unless he names something else. If his words could reach further than what he's looking at, ask with AskUserQuestion first.");
        sb.AppendLine(Decisions.Briefing); // WOR-0078: only questions reach him
        // WOR-0059: you can see every project, but a question is about the one it was asked from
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
            To make a card, call the Darg API's new-card command (one call: it picks the ID, writes the file and board.json, and has Haiku move the card to its story board); write card files by hand only if the API isn't there.
            Every card you make is one an agent can pick up cold, however short his request: its description says what is wanted, where it lives and when it's done, on three labelled lines ({{TicketQuality.Shape}}). Find the where yourself (a quick grep or glob of the repo) rather than asking him; say only what you found. new-card refuses a description under amber quality (2 of 3) and says what's missing: add it and call again.
            Once a card is made, your reply says so and links it: new-card's answer has a link field, markdown like [WOR-0160](card:WOR-0160), to put in the reply as it is ("Made [WOR-0160](card:WOR-0160): GitHub page."); clicking it opens the card. Write any card you name in a reply the same way, [ID](card:ID), never in backticks; a card made by hand gets one too. Name an agent by its id the same way, [ID](agent:ID) ([0dc007b269](agent:0dc007b269)), so clicking it opens that agent on the Agents page; never write an agent id bare or in backticks.
            Boards: each board is a folder with board.json (columns [{id,name}], prefix, nextId, order {list id: [card ids]}) and items/<ID> - <title>.md. A card file starts "# <ID>: <title>", then "- **Status:** ...", "- **Priority:** ...", "- **Type:** ...", "- **Labels:** a, b", "- **Created:** ...", "- **Done:** ...", then "## Description". Status is Backlog, Completed or a column's name. Only if new-card can't be used, to add a card by hand: the next ID is past nextId and every ID in items, bump nextId, add the ID to order.backlog, and name the file "<ID> - <title>.md" (slashes as spaces, no : ? * < > | ", at most 60 characters of title).
            Notes: one .md per note, with properties at the top between --- lines (column, colour, tags: [a, b], created, ticket) and the text below.
            Docs are Obsidian notes: moving one breaks [[links]] to it unless you update them too.
            Change these files directly; Darg shows changes within a second. Ask with AskUserQuestion before deleting anything or before changing more than 20 files.
            """);
        // commit and push rules are per folder: Darg's own repo is pushed freely, the live site's needs a yes
        var rules = Projects.SelectMany(Commits.Describe).Distinct().ToList();
        if (rules.Count > 0)
            sb.AppendLine("Commits and pushes, per folder (a folder's rule covers what's inside it; the deepest folder's wins): " + string.Join(" ", rules) +
                          " Anywhere else, never commit or push.");
        else sb.AppendLine("Never commit or push.");
        if (ArtifactHost.Server is { } server)
            sb.AppendLine(CultureInfo.InvariantCulture, $$"""
                Darg API: for anything that isn't a file edit (showing Philip a card, doc, section or agent, questions about the board (cards lists cards by column, label or text with the agent on each; card reads one whole, so don't grep card files for that), listing agents and reading their transcripts, starting an agent or putting one on a card, sending an agent a message, closing agents, running a flow or a saved command, reading what his terminal shows with terminal), use the API with curl. The environment variable DARG_API is the API's address with its token in it: run a command with POST $DARG_API/NAME and its arguments as a JSON object in the body (curl -s -X POST "$DARG_API/NAME" -d '{"project":"x"}'). Don't read the token file or fetch a list first; the commands are below, and only these exist. A 400 answer says what was wrong; correct it and try again.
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
    public string When => Updated.Date == DateTime.Today ? Updated.ToString("HH:mm", CultureInfo.InvariantCulture) : Updated.ToString("d MMM", CultureInfo.CurrentCulture);
    public override string ToString() => $"{Name} · {When}";
}
