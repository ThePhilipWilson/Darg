#pragma warning disable RS0030, SEAM001 // contract test of the harness every integration test is built on: the real files, environment and processes the app under test starts on
using Darg.Core.Tests;
using System.Runtime.CompilerServices;
using System.Text.Json;
using System.Text.Json.Nodes;
using Avalonia.Headless;
using Avalonia.Threading;
using Darg.Core;
using Darg.Desktop.ViewModels;

namespace Darg.Desktop.Tests;

public sealed class DargApp : IDisposable
{
    public static readonly string[] Columns = ["To Do", "In Progress", "QA Ready", BoardStore.AttentionName, "needs more work", "Done"];

    public string Name { get; }
    public string Folder { get; }
    public string Home { get; }
    public string UserHomeFolder => UserHome.Folder(Env);
    public AppEnvironment Env { get; }
    public DesktopSeams Services
    {
        get => _services ??= new DesktopSeams(Shell, _real ?? Processes, Toasts, new Darg.Desktop.Adapters.AvaloniaUiThread(), Files, Audio, Env, Readings, Darg.Core.Git.Adapters.HubClis.Real) { Clock = Clock, Installed = Sandbox.Installed };
        set => _services = value;
    }
    DesktopSeams? _services;

    public MemoryFileStore? AgentMemory { get; private set; }

    public DargApp WithMemoryAgents()
    {
        AgentMemory = new MemoryFileStore();
        _services = null;
        return this;
    }

    IFileStore Files => AgentMemory is { } memory
        ? new RoutedFileStore(Darg.Core.Platform.Adapters.DiskFileStore.Instance, memory, InAgentStore)
        : Darg.Core.Platform.Adapters.DiskFileStore.Instance;

    bool InAgentStore(string path)
    {
        var full = Path.GetFullPath(path);
        if (!full.StartsWith(Folder, StringComparison.OrdinalIgnoreCase)) return false;
        var parts = Path.GetRelativePath(Folder, full).Split(Path.DirectorySeparatorChar);
        return parts.Any(p => p is "agents" or "chats");
    }

    public ShiftedClock Clock { get; } = new();

    public sealed class ShiftedClock : TimeProvider
    {
        long _ticks;
        public void Shift(TimeSpan by) => Interlocked.Add(ref _ticks, by.Ticks);
        public override DateTimeOffset GetUtcNow() => base.GetUtcNow() + TimeSpan.FromTicks(Interlocked.Read(ref _ticks));
    }

    public FakeMachineReadings Readings { get; } = new();
    public string Repo { get; }
    public string Boards { get; }
    public string BoardFolder { get; }
    public string Docs { get; }
    public string ClaudeLog { get; }

    MainWindow? _window;
    internal MemoryClaude? Memory { get; set; }
    internal bool HasWindow => _window is not null;
    public FakeShellOpen Shell { get; } = new();
    public FakeProcessStarter Processes { get; } = new() { Script = p => { if (p.Spec.Program.EndsWith("wsl.exe", StringComparison.OrdinalIgnoreCase)) p.Exit(0); } };
    IProcessStarter? _real;
    public void UseRealProcesses() => _real = new Darg.Core.Platform.Adapters.SystemProcessStarter();
    public FakeToasts Toasts { get; } = new(Sandbox.Notifications);
    public FakeDictationAudio Audio { get; } = new();
    readonly TestProfile _profile;
    public MainWindow Window => _window ?? throw new InvalidOperationException("Start the app first.");
    public MainViewModel Main => (MainViewModel)Window.DataContext!;
    public ProjectViewModel Project => Main.Projects.Single();
    public BoardViewModel Board => Project.Board ?? throw new InvalidOperationException("The project has no board.");
    public AgentsViewModel Agents => Project.Agents ?? throw new InvalidOperationException("The project has no agents.");

    DargApp(string name, bool boardsInDarg = false, bool empty = false)
    {
        Name = name;
        Folder = Path.Combine(Sandbox.Root, name);
        Wipe(Folder);
        Directory.CreateDirectory(Folder);
        _profile = new TestProfile(name, Folder);
        Home = Directory.CreateDirectory(Path.Combine(Folder, "home")).FullName;
        Env = new AppEnvironment(Home);
        Directory.CreateDirectory(SyncedFolder.Path(Home));
        ClaudeLog = Path.Combine(Folder, "fake-claude.jsonl");
        if (empty)
        {
            Repo = Path.GetFullPath(Path.Combine(Folder, "code", "clones", "repo"));
            Boards = BoardFolder = Docs = "";
            File.WriteAllText(Path.Combine(Home, "instance.json"), new JsonObject { ["name"] = "tests", ["remotePort"] = 0, ["remoteLoopback"] = true, ["projects"] = new JsonArray() }
                .ToJsonString(new JsonSerializerOptions { WriteIndented = true }));
            return;
        }
        Repo = Path.GetFullPath(Path.Combine(Folder, "proj", "repo"));
        Boards = boardsInDarg ? Path.Combine(Repo, ProjectData.FolderName, "tasks") : Path.Combine(Folder, "proj", "tasks");
        Copy(TemplateRepo.Value, Repo);
        if (boardsInDarg) ProjectData.Exclude(Repo);
        BoardFolder = BoardStore.CreateBoard(DiskFileStore.Instance, Boards, "Main", Columns, "T");
        Docs = Directory.CreateDirectory(Path.Combine(Folder, "proj", "docs")).FullName;
        File.WriteAllText(Path.Combine(Docs, "PLAN.md"), "# Plan\n\nWhat Proj is for, and what comes next.\n");
        var config = new JsonObject
        {
            ["name"] = "tests",
            ["remotePort"] = 0, ["remoteLoopback"] = true,
            ["projects"] = new JsonArray(new JsonObject
            {
                ["id"] = "proj", ["name"] = "Proj", ["color"] = "#e07ab8",
                ["boards"] = Boards, ["repos"] = new JsonArray(Repo), ["docs"] = Docs,
                ["defaultFlow"] = FlowStore.NoFlow,
            }),
        };
        File.WriteAllText(Path.Combine(Home, "instance.json"), config.ToJsonString(new JsonSerializerOptions { WriteIndented = true }));
    }

    public static DargApp Make([CallerMemberName] string test = "") => new(test);

    public static DargApp MakeWithBoardsInDarg([CallerMemberName] string test = "") => new(test, boardsInDarg: true);

    public static DargApp MakeEmpty([CallerMemberName] string test = "") => new(test, empty: true);

    public void Configure(Action<JsonObject> edit)
    {
        var path = Path.Combine(Home, "instance.json");
        var config = JsonNode.Parse(File.ReadAllText(path))!.AsObject();
        edit(config["projects"]!.AsArray().Single()!.AsObject());
        File.WriteAllText(path, config.ToJsonString(new JsonSerializerOptions { WriteIndented = true }));
    }

    public string AddProject(string id, string name)
    {
        var repo = Path.GetFullPath(Path.Combine(Folder, id, "repo"));
        Copy(TemplateRepo.Value, repo);
        var path = Path.Combine(Home, "instance.json");
        var config = JsonNode.Parse(File.ReadAllText(path))!.AsObject();
        config["projects"]!.AsArray().Add(new JsonObject
        {
            ["id"] = id, ["name"] = name, ["color"] = "#7ab8e0", ["repos"] = new JsonArray(repo), ["defaultFlow"] = FlowStore.NoFlow,
        });
        File.WriteAllText(path, config.ToJsonString(new JsonSerializerOptions { WriteIndented = true }));
        return repo;
    }

    public string CloneOf(string repo)
    {
        AgentStore.Flush();
        Copy(repo, Repo);
        return Repo;
    }

    public TurnHold HoldTurns(bool held = true, string name = "turn-hold") => new(Path.Combine(Folder, name), held);

    public sealed class TurnHold : IDisposable
    {
        readonly string _file;

        internal TurnHold(string file, bool held)
        {
            _file = file;
            if (held) Hold(); else Release();
            Environment.SetEnvironmentVariable("FAKE_HOLD", file);
            Environment.SetEnvironmentVariable("FAKE_SECONDS", "60");
        }

        public void Hold() => File.WriteAllText(_file, "");

        public void Release() { if (File.Exists(_file)) File.Delete(_file); }

        public void Dispose()
        {
            Release();
            Environment.SetEnvironmentVariable("FAKE_HOLD", null);
            Environment.SetEnvironmentVariable("FAKE_SECONDS", "1");
        }
    }

    public Card Card(string title, string column = "Backlog", string description = "", string type = "Task", string[]? labels = null)
    {
        var card = BoardStore.Create(DiskFileStore.Instance, BoardFolder, title, description, labels ?? ["test"], type: type);
        if (column != "Backlog") BoardStore.Move(DiskFileStore.Instance, BoardFolder, card.Id, ColumnId(column));
        return BoardStore.ReadCards(DiskFileStore.Instance, BoardFolder).Single(c => c.Id == card.Id);
    }

    public string ColumnId(string name) => BoardStore.Load(DiskFileStore.Instance, BoardFolder).Columns.First(c => c.Name.Equals(name, StringComparison.OrdinalIgnoreCase)).Id;

    public Card Read(string id)
    {
        var until = DateTime.UtcNow + TimeSpan.FromSeconds(2);
        while (true)
        {
            try { return BoardStore.ReadCards(DiskFileStore.Instance, BoardFolder).Single(c => c.Id == id); }
            catch (IOException) when (DateTime.UtcNow < until) { Thread.Sleep(25); }
        }
    }

    public static void WhileHeld(Action action, int seconds = 5)
    {
        var until = DateTime.UtcNow + TimeSpan.FromSeconds(seconds);
        while (true)
        {
            try { action(); return; }
            catch (IOException) when (DateTime.UtcNow < until) { Thread.Sleep(25); }
        }
    }

    public async Task BatchesLanded(int seconds = 30)
    {
        var landed = Board.BatchesLanded();
        await Until(() => landed.IsCompleted, "the Work on / Work All batches to start their agents, move their cards and be read", seconds);
    }

    public bool OldInstanceJson { get; set; }

    public async Task Start()
    {
        var clock = System.Diagnostics.Stopwatch.StartNew();
        Be();
        Sandbox.Check(Home);
        if (!OldInstanceJson) ProjectData.MoveSettings(DiskFileStore.Instance, Home);
        lock (Sandbox.Notifications) Sandbox.Notifications.Clear();
        UsageMeter.Shared.Forget();
        ModelProfiles.PickCache.Clear();
        ThemeManager.ApplySaved(Home, Darg.Core.Platform.Adapters.DiskFileStore.Instance);
        _window = new MainWindow(Services) { Width = 1400, Height = 900 };
        Memory?.Install(Main);
        _window.Show();
        await Settle();
        _profile.Started(clock.Elapsed.TotalMilliseconds);
    }

    public void Be()
    {
        Environment.SetEnvironmentVariable("FAKE_LOG", ClaudeLog);
    }

    public async Task<string> Api(string command, object? args = null)
    {
        var server = ArtifactHost.Server ?? throw new InvalidOperationException("The artifact server (and with it the API) didn't start.");
        var (status, body) = await server.Api.Call(command, ApiArgs.Parse(JsonSerializer.Serialize(args ?? new { })));
        if (status != 200) throw new InvalidOperationException($"{command}: {status} {body}");
        await Settle();
        return body;
    }

    public async Task<(string Body, long Ms)> ApiTimed(string command, object? args = null, Action? stopped = null)
    {
        var server = ArtifactHost.Server ?? throw new InvalidOperationException("The artifact server (and with it the API) didn't start.");
        var parsed = ApiArgs.Parse(JsonSerializer.Serialize(args ?? new { }));
        var watch = System.Diagnostics.Stopwatch.StartNew();
        var (status, body) = await server.Api.Call(command, parsed);
        watch.Stop();
        stopped?.Invoke();
        if (status != 200) throw new InvalidOperationException($"{command}: {status} {body}");
        await Settle();
        return (body, watch.ElapsedMilliseconds);
    }

    public static async Task Settle(int ms = 50)
    {
        var clock = System.Diagnostics.Stopwatch.StartNew();
        Dispatcher.UIThread.RunJobs();
        await Task.Delay(ms);
        Dispatcher.UIThread.RunJobs();
        AvaloniaHeadlessPlatform.ForceRenderTimerTick();
        TestProfile.Current?.Settled(clock.Elapsed.TotalMilliseconds);
    }

    public static Task Frame()
    {
        var clock = System.Diagnostics.Stopwatch.StartNew();
        Dispatcher.UIThread.RunJobs();
        AvaloniaHeadlessPlatform.ForceRenderTimerTick();
        Dispatcher.UIThread.RunJobs();
        TestProfile.Current?.Settled(clock.Elapsed.TotalMilliseconds);
        return Task.CompletedTask;
    }

    public static async Task Wait(Func<bool> condition, string what, int seconds = 30, Func<long>? progress = null)
    {
        seconds = (int)Math.Ceiling(seconds * Sandbox.WaitScale);
        var started = DateTime.UtcNow;
        var end = started.AddSeconds(seconds);
        var last = progress?.Invoke() ?? 0;
        using var timed = TestProfile.Current?.Waiting(what);
        while (!Holds())
        {
            if (progress is not null)
            {
                long now;
                try { now = progress(); } catch (Exception e) when (e is IOException or InvalidOperationException) { now = last; }
                if (now != last)
                {
                    last = now;
                    var slid = DateTime.UtcNow.AddSeconds(seconds);
                    var cap = started.AddSeconds(seconds * ProgressCap);
                    end = slid < cap ? slid : cap;
                }
            }
            if (DateTime.UtcNow > end)
                throw new TimeoutException(progress is null ? $"Waited {seconds} s for: {what}"
                    : $"Waited {(DateTime.UtcNow - started).TotalSeconds:0} s for: {what} (no progress for the last {seconds} s, or the {seconds * ProgressCap} s cap)");
            await Settle(100);
        }
        bool Holds()
        {
            try { return condition(); }
            catch (IOException) when (DateTime.UtcNow <= end) { return false; }
        }
    }

    public const int ProgressCap = 10;

    long Progress()
    {
        long mark = 17;
        void Mix(long v) => mark = unchecked(mark * 31 + v);
        foreach (var path in new[] { ClaudeLog, Path.Combine(Home, "agents.log") })
            try { Mix(new FileInfo(path) is { Exists: true } f ? f.Length : -1); } catch (IOException) { }
        foreach (var a in _window is null ? [] : Main.Projects.SelectMany(p => p.Agents?.Agents ?? []).ToList())
        {
            Mix((long)a.State);
            Mix(a.Items.Count);
        }
        return mark;
    }
    public async Task Until(Func<bool> condition, string what, int seconds = 30)
    {
        try { await WaitPastFakeStarts(condition, what, seconds); }
        catch (TimeoutException e) { throw new TimeoutException(e.Message + Environment.NewLine + Diagnose(), e); }
    }

    public const int FakeStartSeconds = 120;

    async Task WaitPastFakeStarts(Func<bool> condition, string what, int seconds)
    {
        var started = DateTime.UtcNow;
        try { await Wait(condition, what, seconds, Progress); }
        catch (TimeoutException) when (FakesComingUp())
        {
            var hard = DateTime.UtcNow.AddSeconds(FakeStartSeconds);
            while (FakesComingUp() && DateTime.UtcNow < hard)
            {
                if (Holds()) return;
                await Settle(100);
            }
            try { await Wait(condition, what, seconds, Progress); }
            catch (TimeoutException)
            {
                throw new TimeoutException($"Waited {(int)(DateTime.UtcNow - started).TotalSeconds} s for: {what} " +
                    $"({seconds} s, plus the time a fake claude Darg had started took to log its start)");
            }
        }

        bool Holds()
        {
            try { return condition(); } catch (IOException) { return false; }
        }
    }

    bool FakesComingUp()
    {
        try
        {
            var log = Path.Combine(Home, "agents.log");
            if (!File.Exists(log)) return false;
            var spawned = File.ReadLines(log).Count(l => l.Contains(" · process start (", StringComparison.Ordinal));
            return spawned > ClaudeCalls().Count(c => (string?)c["kind"] == "start");
        }
        catch (IOException) { return false; }
    }

    public const int GitWorkSeconds = 300;

    public const int AgentStartsSeconds = 120;

    public async Task Until(Func<bool> condition, string what, Func<string> state, int seconds = 30)
    {
        try { await WaitPastFakeStarts(condition, what, seconds); }
        catch (TimeoutException e)
        {
            string now;
            try { now = state(); } catch (Exception x) { now = $"(couldn't say: {x.Message})"; }
            throw new TimeoutException(e.Message + Environment.NewLine + "state: " + now + Environment.NewLine + Diagnose(), e);
        }
    }

    public string Diagnose()
    {
        var s = new System.Text.StringBuilder();
        foreach (var a in _window is null ? [] : Main.Projects.SelectMany(p => p.Agents?.Agents ?? []))
        {
            s.AppendLine($"agent {a.Id} \"{a.Name}\" card {a.CardId} purpose {a.Purpose}: {a.State} ({a.StateText}) {a.Activity}");
            foreach (var item in a.Items.TakeLast(5))
                s.AppendLine("  " + Clip(item switch
                {
                    UserItem u => "you: " + u.Text, TextItem t => "agent: " + t.Text,
                    _ => item.GetType().Name + ": " + item.GetType().GetProperty("Text")?.GetValue(item),
                }, 200));
        }
        try
        {
            var log = Path.Combine(Home, "agents.log");
            if (File.Exists(log))
            {
                s.AppendLine("agents.log (last 12):");
                foreach (var line in File.ReadLines(log).TakeLast(12)) s.AppendLine("  " + Clip(line, 160));
            }
        }
        catch (IOException) { }
        s.AppendLine(PoolText());
        s.AppendLine("fake claude log:");
        foreach (var c in ClaudeCalls()) s.AppendLine($"  {c["kind"]} pid {c["pid"]}: {Clip((string?)c["text"] ?? "", 120)}");
        if (Crashes() is { Length: > 0 } crash) s.AppendLine("crash.log:" + Environment.NewLine + crash);
        try
        {
            var log = Path.Combine(Home, "agents.log");
            if (File.Exists(log))
            {
                s.AppendLine("agents.log:");
                foreach (var line in File.ReadLines(log).TakeLast(40)) s.AppendLine("  " + line);
            }
        }
        catch (IOException) { }
        ThreadPool.GetMinThreads(out var minWorkers, out _);
        s.AppendLine($"pool: {ThreadPool.ThreadCount} threads (min {minWorkers}), {ThreadPool.PendingWorkItemCount} work items waiting");
        return s.ToString();
    }

    internal static string PoolText()
    {
        var waited = System.Diagnostics.Stopwatch.StartNew();
        var ran = Task.Run(() => waited.Elapsed);
        var delay = ran.Wait(TimeSpan.FromSeconds(5)) ? $"{ran.Result.TotalMilliseconds:0} ms" : "over 5 s";
        return $"pool: {ThreadPool.ThreadCount} threads, {ThreadPool.PendingWorkItemCount} items waiting, a new item ran after {delay}";
    }

    static string Clip(string text, int length)
    {
        text = text.ReplaceLineEndings(" ");
        return text.Length <= length ? text : text[..length] + "…";
    }

    public string Shot(string name)
    {
        Dispatcher.UIThread.RunJobs();
        AvaloniaHeadlessPlatform.ForceRenderTimerTick();
        var frame = Window.CaptureRenderedFrame() ?? throw new InvalidOperationException("Nothing was drawn.");
        var path = Path.Combine(Folder, name + ".png");
#pragma warning disable CS0618
        frame.Save(path);
#pragma warning restore CS0618
        return path;
    }

    public IReadOnlyList<JsonObject> ClaudeCalls()
    {
        var calls = new List<JsonObject>();
        foreach (var line in ReadShared(ClaudeLog).Split('\n'))
        {
            if (line.Trim().Length == 0) continue;
            try { calls.Add(JsonNode.Parse(line)!.AsObject()); }
            catch (JsonException) { }
        }
        return calls;
    }

    static string ReadShared(string path)
    {
        for (var tries = 0; ; tries++)
        {
            try
            {
                if (!File.Exists(path)) return "";
                using var f = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete);
                using var r = new StreamReader(f);
                return r.ReadToEnd();
            }
            catch (IOException) when (tries < 50) { Thread.Sleep(20); }
        }
    }

    public IReadOnlyList<string> Prompts() => ClaudeCalls().Where(c => (string?)c["kind"] == "message").Select(c => (string)c["text"]!).ToList();

    public string Crashes() => ReadShared(Path.Combine(Home, "crash.log"));

    static void Wipe(string folder)
    {
        for (var tries = 0; ; tries++)
        {
            if (!Directory.Exists(folder)) return;
            try
            {
                foreach (var f in Directory.EnumerateFiles(folder, "*", SearchOption.AllDirectories))
                    File.SetAttributes(f, FileAttributes.Normal);
                Directory.Delete(folder, true);
                return;
            }
            catch (Exception e) when ((e is IOException || e is UnauthorizedAccessException) && tries < 50) { Thread.Sleep(200); }
        }
    }

    static readonly Lazy<string> TemplateRepo = new(() =>
    {
        var repo = Path.Combine(Sandbox.RunFolder, "_template", "repo");
        Wipe(Path.GetDirectoryName(repo)!);
        Directory.CreateDirectory(repo);
        Git(repo, "init", "-q", "-b", "main");
        File.WriteAllText(Path.Combine(repo, "README.md"), "# Proj\n\nA throwaway project for Darg's integration tests.\n");
        Git(repo, "add", "README.md");
        Git(repo, "-c", "user.name=Darg tests", "-c", "user.email=tests@example.com", "commit", "-q", "-m", "First");
        return repo;
    });

    static void Copy(string from, string to)
    {
        Directory.CreateDirectory(to);
        foreach (var dir in Directory.EnumerateDirectories(from, "*", SearchOption.AllDirectories))
            Directory.CreateDirectory(Path.Combine(to, Path.GetRelativePath(from, dir)));
        foreach (var file in Directory.EnumerateFiles(from, "*", SearchOption.AllDirectories))
            File.Copy(file, Path.Combine(to, Path.GetRelativePath(from, file)));
    }

    public static void Git(string repo, params string[] args)
    {
        var (_, error, code) = BoundedGit.Git(repo, args);
        if (code != 0) throw new InvalidOperationException($"git {string.Join(' ', args)}: {error}");
    }

    public async Task Reopen(Action? whileClosed = null)
    {
        Main.SaveAll();
        AgentStore.Flush();
        var store = AgentStore.Folder("proj", Home, UserHomeFolder);
        string[] Files() => Directory.Exists(store) ? Directory.GetFiles(store, AgentStore.AgentFile, SearchOption.AllDirectories) : [];
        var saved = Files().ToDictionary(f => f, File.ReadAllText);
        Close();
        AgentStore.Flush();
        foreach (var f in Files()) File.Delete(f);
        foreach (var (f, text) in saved) { Directory.CreateDirectory(Path.GetDirectoryName(f)!); File.WriteAllText(f, text); }
        whileClosed?.Invoke();
        await Start();
    }

    public void Dispose()
    {
        Close();
        try
        {
            var calls = ClaudeCalls();
            _profile.Write(calls.Count(c => (string?)c["kind"] == "start"), calls.Count(c => (string?)c["kind"] == "message"));
        }
        catch (Exception) { _profile.Write(-1, -1); }
    }

    void Close()
    {
        if (_window is null) return;
        foreach (var p in Main.Projects.ToList()) p.Close();
        foreach (var a in Main.Mascot.Live().ToList()) a.Shut();
        Main.Mascot.Close();
        Main.Sync.Dispose();
        Main.LeavingOnClose = false;
        _window.Close();
        _window = null;
        Dispatcher.UIThread.RunJobs();
    }
}
