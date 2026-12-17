using Darg.Core.Tests;
using System.Runtime.CompilerServices;
using System.Text.Json;
using System.Text.Json.Nodes;
using Avalonia.Headless;
using Avalonia.Threading;
using Darg.Core;
using Darg.Desktop.ViewModels;

namespace Darg.Desktop.Tests;

/// <summary>Darg as Philip runs it, on a throwaway instance: one project ("Proj") with a git repo and a board
/// in his columns, the real MainWindow drawn headless, agents played by the fake claude. Each test gets a
/// fresh folder, .shots/integration/&lt;test&gt;, which is left there afterwards to look at: the instance, the
/// board files, fake-claude.jsonl (what every agent was started with and sent) and the pictures taken.
///
/// Make one, add cards, then Start:
///   using var app = DargApp.Make();
///   var card = app.Card("fix the logo", "QA Ready");
///   await app.Start();
///   await app.Api("send-back", new { project = "proj", card = card.Id, notes = "still jagged" });</summary>
public sealed class DargApp : IDisposable
{
    public static readonly string[] Columns = ["To Do", "In Progress", "QA Ready", BoardStore.AttentionName, "needs more work", "Done"];

    public string Name { get; }
    /// <summary>.shots/integration/&lt;test&gt;.</summary>
    public string Folder { get; }
    public string Home { get; }
    /// <summary>The user home folder this app reads (the sandbox's, WOR-0509), as the app hands it to the agent stores.</summary>
    public string UserHomeFolder => UserHome.Folder(Env);
    /// <summary>What this app reads of the process: its own instance folder and the sandbox's home folder (WOR-0509).</summary>
    public AppEnvironment Env { get; }
    /// <summary>What the app is started with: <see cref="Env"/> and <see cref="Readings"/>.</summary>
    public DesktopSeams Services
    {
        get => _services ??= new DesktopSeams(Shell, _real ?? Processes, Toasts, new Darg.Desktop.Adapters.AvaloniaUiThread(), Darg.Core.Platform.Adapters.DiskFileStore.Instance, Audio, Env, Readings, Darg.Core.Git.Adapters.HubClis.Real) { Clock = Clock, Installed = Sandbox.Installed };
        set => _services = value;
    }
    DesktopSeams? _services;

    /// <summary>The app's clock: the real time, which a test moves on (<see cref="ShiftedClock.Shift"/>) to pass a usage reset it has seen
    /// the agent wait for (WOR-0398: a reset a few seconds off in real time left a window a loaded machine could skip).</summary>
    public ShiftedClock Clock { get; } = new();

    /// <summary>Real time plus an offset a test sets.</summary>
    public sealed class ShiftedClock : TimeProvider
    {
        long _ticks;
        public void Shift(TimeSpan by) => Interlocked.Add(ref _ticks, by.Ticks);
        public override DateTimeOffset GetUtcNow() => base.GetUtcNow() + TimeSpan.FromTicks(Interlocked.Read(ref _ticks));
    }

    /// <summary>What the app reads of the machine: plenty of disk and a low commit charge (WOR-0498), unless a test sets its own,
    /// so the real drive running low or busy never holds an agent. The environment is the real one: a test that asks where
    /// exits.log says the process is this one.</summary>
    public FakeMachineReadings Readings { get; } = new();
    public string Repo { get; }
    public string Boards { get; }
    /// <summary>The project's one board, Main.</summary>
    public string BoardFolder { get; }
    /// <summary>The project's docs folder, with a PLAN.md.</summary>
    public string Docs { get; }
    /// <summary>A JSON line per fake claude start, message and one-shot question (tools/perf/fake_claude.py).</summary>
    public string ClaudeLog { get; }

    MainWindow? _window;
    /// <summary>The in-memory claude installed on this app, put on every window <see cref="Start"/> opens (WOR-0540).</summary>
    internal MemoryClaude? Memory { get; set; }
    internal bool HasWindow => _window is not null;
    /// <summary>What the app opens, starts and shows instead of the OS: nothing leaves the test (WOR-0496).</summary>
    public FakeShellOpen Shell { get; } = new();
    public FakeProcessStarter Processes { get; } = new() { Script = p => { if (p.Spec.Program.EndsWith("wsl.exe", StringComparison.OrdinalIgnoreCase)) p.Exit(0); } }; // wsl lists no distros
    IProcessStarter? _real;
    /// <summary>Start programs for real in this app, for the one end-to-end test of a feature that follows a program (a plugin's
    /// command, a dev server). Call before <see cref="Start"/>.</summary>
    public void UseRealProcesses() => _real = new Darg.Core.Platform.Adapters.SystemProcessStarter();
    public FakeToasts Toasts { get; } = new(Sandbox.Notifications);
    /// <summary>The microphone dictation listens to (WOR-0507): a test sets its <see cref="FakeDictationAudio.Source"/>.</summary>
    public FakeDictationAudio Audio { get; } = new();
    /// <summary>Where this test's time went, written as profile.json in its folder on Dispose (WOR-0360).</summary>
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
        // where settings.json, profiles.md and the shared flows live (PER-0001), there to write into before Start
        Directory.CreateDirectory(SyncedFolder.Path(Home));
        ClaudeLog = Path.Combine(Folder, "fake-claude.jsonl");
        if (empty)
        {
            // another machine before its first folder is added (PRO-0007): no project, and the repo's place laid out
            // differently from Make's, so no path of the first machine's can pass for one here
            Repo = Path.GetFullPath(Path.Combine(Folder, "code", "clones", "repo"));
            Boards = BoardFolder = Docs = "";
            File.WriteAllText(Path.Combine(Home, "instance.json"), new JsonObject { ["name"] = "tests", ["remotePort"] = 0, ["remoteLoopback"] = true, ["projects"] = new JsonArray() }
                .ToJsonString(new JsonSerializerOptions { WriteIndented = true }));
            return;
        }
        Repo = Path.GetFullPath(Path.Combine(Folder, "proj", "repo"));
        Boards = boardsInDarg ? Path.Combine(Repo, ProjectData.FolderName, "tasks") : Path.Combine(Folder, "proj", "tasks");
        Copy(TemplateRepo.Value, Repo);
        if (boardsInDarg) ProjectData.Exclude(Repo); // as Darg does when it first makes .darg
        BoardFolder = BoardStore.CreateBoard(DiskFileStore.Instance, Boards, "Main", Columns, "T");
        Docs = Directory.CreateDirectory(Path.Combine(Folder, "proj", "docs")).FullName;
        File.WriteAllText(Path.Combine(Docs, "PLAN.md"), "# Plan\n\nWhat Proj is for, and what comes next.\n");
        var config = new JsonObject
        {
            ["name"] = "tests",
            // phone access on any free port, on loopback: never the real app's 47818, no firewall prompt
            ["remotePort"] = 0, ["remoteLoopback"] = true,
            ["projects"] = new JsonArray(new JsonObject
            {
                ["id"] = "proj", ["name"] = "Proj", ["color"] = "#e07ab8",
                ["boards"] = Boards, ["repos"] = new JsonArray(Repo), ["docs"] = Docs,
                // Work on starts the plain card agent unless a test asks for the default Full sweep (WOR-0268, DefaultFlowTests)
                ["defaultFlow"] = FlowStore.NoFlow,
            }),
        };
        File.WriteAllText(Path.Combine(Home, "instance.json"), config.ToJsonString(new JsonSerializerOptions { WriteIndented = true }));
    }

    /// <summary>A fresh instance for the calling test, not started yet.</summary>
    public static DargApp Make([CallerMemberName] string test = "") => new(test);

    /// <summary>A fresh instance whose board is in the repo's plain <c>.darg/tasks</c>, as a board Darg made is, rather
    /// than a folder outside the repo (TwoMachineSyncTests: each machine's <c>.darg</c> before its first sync).</summary>
    public static DargApp MakeWithBoardsInDarg([CallerMemberName] string test = "") => new(test, boardsInDarg: true);

    /// <summary>A second machine (PRO-0007): an instance with no project yet, as Darg is before its first folder is added.
    /// <see cref="Repo"/> is where <see cref="CloneOf"/> puts another machine's repo, at a path laid out unlike Make's;
    /// it has no board or docs (<see cref="Boards"/>, <see cref="BoardFolder"/> and <see cref="Docs"/> are empty).</summary>
    public static DargApp MakeEmpty([CallerMemberName] string test = "") => new(test, empty: true);

    /// <summary>Edit the project's entry in instance.json before Start, as a hand edit or an older Darg left it.</summary>
    public void Configure(Action<JsonObject> edit)
    {
        var path = Path.Combine(Home, "instance.json");
        var config = JsonNode.Parse(File.ReadAllText(path))!.AsObject();
        edit(config["projects"]!.AsArray().Single()!.AsObject());
        File.WriteAllText(path, config.ToJsonString(new JsonSerializerOptions { WriteIndented = true }));
    }

    /// <summary>A second project in instance.json before Start (WOR-0332): its own copy of the template repo and no board.
    /// With it <see cref="Project"/> and <see cref="Agents"/> (which expect one project) don't answer: find projects by id.</summary>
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

    /// <summary>Another machine's repo arriving here at <see cref="Repo"/>: its files, git folder and <c>.darg</c> copied
    /// as they stand, as a clone and a sync of its <c>.darg</c> would bring them. Close the other app first, so what it
    /// saved is all there.</summary>
    public string CloneOf(string repo)
    {
        AgentStore.Flush();
        Copy(repo, Repo);
        return Repo;
    }

    /// <summary>Fake agents started from now on keep a turn going while held (up to 60 s) and end it at their next step
    /// once released (tools/perf/fake_claude.py's FAKE_HOLD), so a test that catches an agent mid-turn and then waits
    /// for its turn to end waits only as long as it needs (WOR-0226), not out a fixed FAKE_SECONDS. Disposing it
    /// releases and puts the Sandbox's 1 s turns back.</summary>
    /// <param name="name">A hold of its own for the agents started from now on, so two agents' turns end apart.</param>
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

        /// <summary>Turns go on until <see cref="Release"/>; a turn already over isn't started again.</summary>
        public void Hold() => File.WriteAllText(_file, "");

        /// <summary>Every held turn ends at its next step (within a quarter second); turns started now take one step.</summary>
        public void Release() { if (File.Exists(_file)) File.Delete(_file); }

        public void Dispose()
        {
            Release();
            Environment.SetEnvironmentVariable("FAKE_HOLD", null);
            Environment.SetEnvironmentVariable("FAKE_SECONDS", "1");
        }
    }

    /// <summary>A card on the board, in a column (by name; Backlog by default).</summary>
    public Card Card(string title, string column = "Backlog", string description = "", string type = "Task", string[]? labels = null)
    {
        var card = BoardStore.Create(DiskFileStore.Instance, BoardFolder, title, description, labels ?? ["test"], type: type);
        if (column != "Backlog") BoardStore.Move(DiskFileStore.Instance, BoardFolder, card.Id, ColumnId(column));
        return BoardStore.ReadCards(DiskFileStore.Instance, BoardFolder).Single(c => c.Id == card.Id);
    }

    /// <summary>A board column's list id, by name.</summary>
    public string ColumnId(string name) => BoardStore.Load(DiskFileStore.Instance, BoardFolder).Columns.First(c => c.Name.Equals(name, StringComparison.OrdinalIgnoreCase)).Id;

    /// <summary>The card as it is on disk now. Tried again for up to 2 s while a card file is open for writing (the app moves a
    /// Work on N batch's cards on the pool, WOR-0318, and an agent writes its card whenever it likes).</summary>
    public Card Read(string id)
    {
        var until = DateTime.UtcNow + TimeSpan.FromSeconds(2);
        while (true)
        {
            try { return BoardStore.ReadCards(DiskFileStore.Instance, BoardFolder).Single(c => c.Id == id); }
            catch (IOException) when (DateTime.UtcNow < until) { Thread.Sleep(25); }
        }
    }

    /// <summary>Run a test's own read or write of a file the app may have open at that moment (a board pass reading a card it
    /// has just seen appear), trying again for up to <paramref name="seconds"/> while Windows says it is in use (WOR-0357).
    /// The action runs whole each time, so make it read before it writes.</summary>
    public static void WhileHeld(Action action, int seconds = 5)
    {
        var until = DateTime.UtcNow + TimeSpan.FromSeconds(seconds);
        while (true)
        {
            try { action(); return; }
            catch (IOException) when (DateTime.UtcNow < until) { Thread.Sleep(25); }
        }
    }

    /// <summary>Wait for every Work on N, Work All and QA Run All begun so far to land: agents started, cards moved, the boards
    /// read again (WOR-0318). A press returns before then, so wait on this after one, never a fixed time.</summary>
    public async Task BatchesLanded(int seconds = 30)
    {
        var landed = Board.BatchesLanded();
        await Until(() => landed.IsCompleted, "the Work on / Work All batches to start their agents, move their cards and be read", seconds);
    }

    /// <summary>Whether <see cref="Start"/> leaves instance.json as the test wrote it, project settings and all, for the app's
    /// own first-start move to take (PRO-0004's <c>ProjectSettingsMoveTests</c>). Off, Start moves them first, as a real
    /// instance is once it has started, so the footer opens on the project's own line rather than on what moved.</summary>
    public bool OldInstanceJson { get; set; }

    /// <summary>Open the app on this instance: the main window, shown, with its view model.</summary>
    public async Task Start()
    {
        var clock = System.Diagnostics.Stopwatch.StartNew();
        Be();
        Sandbox.Check(Home);
        if (!OldInstanceJson) ProjectData.MoveSettings(Home);
        lock (Sandbox.Notifications) Sandbox.Notifications.Clear();
        // the shared usage meter outlives a test: it starts empty, as a new process does, and reads this instance's usage.json
        UsageMeter.Shared.Forget();
        // Haiku's kept profile picks (WOR-0321) live for the process, as a new process starts with none
        ModelProfiles.PickCache.Clear();
        // and so does the theme: this instance's saved one (Dark unless it saved another), not whichever an earlier test
        // switched to (the theme loops end on Girlypop, which SyncedLiveTests then found where it expected Dark)
        ThemeManager.ApplySaved(Home);
        _window = new MainWindow(Services) { Width = 1400, Height = 900 };
        Memory?.Install(Main); // before anything is shown or read, so a cut-off agent resumes on it (WOR-0540)
        _window.Show();
        await Settle();
        _profile.Started(clock.Elapsed.TotalMilliseconds);
    }

    /// <summary>Make this the app whose agent processes log to FAKE_LOG, as Start does. A test with two apps open at once
    /// (TwoMachinesTests: the PC and the Mac) calls it before each one acts, since the agent process started then takes its log
    /// from it (the instance is each app's own <see cref="Env"/>, no longer the process's DARG_HOME).</summary>
    public void Be()
    {
        Environment.SetEnvironmentVariable("FAKE_LOG", ClaudeLog);
    }

    /// <summary>Run one of the app's Darg API commands, as Fettle or a script would. Throws on an ApiError (a 400).</summary>
    public async Task<string> Api(string command, object? args = null)
    {
        var server = ArtifactHost.Server ?? throw new InvalidOperationException("The artifact server (and with it the API) didn't start.");
        var (status, body) = await server.Api.Call(command, ApiArgs.Parse(JsonSerializer.Serialize(args ?? new { })));
        if (status != 200) throw new InvalidOperationException($"{command}: {status} {body}");
        await Settle();
        return body;
    }

    /// <summary><see cref="Api"/>, also saying how long the command itself took (WOR-0307): a command runs on the UI thread,
    /// so for one that finishes in the call (no await on another thread) that is how long it held the window. The time leaves
    /// out the <see cref="Settle"/> after it (a 50 ms wait, every job queued meanwhile and a frame), which isn't the command's.</summary>
    /// <param name="stopped">Run as the clock stops, before the Settle (WOR-0391: to stop a reading taken over the same span).</param>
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

    /// <summary>Let the UI catch up: queued work, bindings, layout and a frame.</summary>
    public static async Task Settle(int ms = 50)
    {
        var clock = System.Diagnostics.Stopwatch.StartNew();
        Dispatcher.UIThread.RunJobs();
        await Task.Delay(ms);
        Dispatcher.UIThread.RunJobs();
        AvaloniaHeadlessPlatform.ForceRenderTimerTick();
        TestProfile.Current?.Settled(clock.Elapsed.TotalMilliseconds);
    }

    /// <summary>One frame with no wait on a timer: queued work, layout, a render tick and what that queued. For a test that
    /// steps the view hundreds of times (a scroll a page at a time) and needs only layout between steps: a
    /// <see cref="Settle"/> waits at least one Windows timer tick (~16 ms, often 31) each time, which was 20 to 30 s of a
    /// transcript test (WOR-0360). Anything on a timer (MeasureRest, a quiet time) still needs Settle or Until.</summary>
    public static Task Frame()
    {
        var clock = System.Diagnostics.Stopwatch.StartNew();
        Dispatcher.UIThread.RunJobs();
        AvaloniaHeadlessPlatform.ForceRenderTimerTick();
        Dispatcher.UIThread.RunJobs();
        TestProfile.Current?.Settled(clock.Elapsed.TotalMilliseconds);
        return Task.CompletedTask;
    }

    /// <summary>Wait until something is true, letting the app run meanwhile; fails the test with <paramref name="what"/> if it never is.
    /// A condition that reads a file the app is writing at that moment is "not yet" (the IOException of a file in use), not a failure.
    /// With <paramref name="progress"/> the wait is for <paramref name="seconds"/> of no progress, not of time (WOR-0440): each
    /// time the number it returns changes the wait starts over, up to <see cref="ProgressCap"/> times <paramref name="seconds"/> in all.</summary>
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

    /// <summary>How many times a wait's own length <see cref="Until(Func{bool}, string, int)"/> may stretch while the app keeps
    /// making progress (<see cref="Progress"/>).</summary>
    public const int ProgressCap = 10;

    /// <summary>A number that changes whenever the app is getting on with something: fake claude's log and agents.log growing,
    /// any agent's state or transcript length changing. On a machine paging at 90% committed a 1 s fake turn took 48 s (WOR-0396
    /// and WOR-0440's runs): every step was slow and none was stuck, which a 30 s wait of time can't tell apart and a wait of
    /// no progress can. A stuck agent changes none of it, so it still fails after the same 30 s.</summary>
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
    /// <summary>As Wait, but a timeout says what the app was doing: so a failure can be read, not rerun.</summary>
    public async Task Until(Func<bool> condition, string what, int seconds = 30)
    {
        try { await WaitPastFakeStarts(condition, what, seconds); }
        catch (TimeoutException e) { throw new TimeoutException(e.Message + Environment.NewLine + Diagnose(), e); }
    }

    /// <summary>How much longer a wait goes on, past its own limit, while a fake claude Darg has started hasn't yet said so
    /// (<see cref="FakesComingUp"/>). WOR-0387: at 87% committed, beside other suites, Darg's spawn of a fake took 5 s and
    /// the fake then wrote nothing for over 30 s (python starting on a paging machine), so a 30 s wait for its first prompt
    /// failed with Darg having done all it does; it failed QueueSweepTests and AgentCapTests 2 runs in 20. A wait on
    /// something before the process start (a pick, a cap, a hang in Darg) still fails at its own limit.</summary>
    public const int FakeStartSeconds = 120;

    async Task WaitPastFakeStarts(Func<bool> condition, string what, int seconds)
    {
        var started = DateTime.UtcNow;
        try { await Wait(condition, what, seconds, Progress); }
        catch (TimeoutException) when (FakesComingUp())
        {
            // waited on processes still starting: wait on while one is, up to FakeStartSeconds more, then give what was
            // waited for its own limit again from there, as if the fakes had started at once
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

    /// <summary>Whether Darg has started more claude processes (agents.log's "process start" lines) than fake claude has
    /// logged starts: one is still coming up.</summary>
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

    /// <summary>How long to wait for work that is a run of git processes the app starts in the background (a sync round, a
    /// plan's commit and push, a QA agent's worktrees removed) before calling it stuck (WOR-0368). Such work is 5 to 40 git
    /// processes; on a machine paging at 90% committed, beside other suites, a process start takes seconds, so a 30 s wait ran
    /// out on work that was only slow (a test ran 8 minutes in one such run; a sync round with a conflict outlasted 90 s at
    /// 88% committed). Each git the app runs has its own limit, and a round may wait up to 3 minutes for the sync lock alone
    /// (<see cref="SyncRequest.LockWait"/>), so this bound, past those, catches work that never ends, not slow work: on a
    /// pass it costs nothing. A wait on what the app does on the UI thread keeps the default.</summary>
    public const int GitWorkSeconds = 300;

    /// <summary>How long to wait for an agent's prompt when getting there takes several fake claude processes one after
    /// another (WOR-0411): a Haiku pick's process, the claude started while it picks, and a second claude when the pick says
    /// to start again without hooks, each after pool work that reads the disk. At 89% committed beside other suites the
    /// default 30 s ran out with the agent still starting its second claude: slow, not stuck. Past that, it catches an
    /// agent that is never sent its prompt; on a pass it costs nothing.</summary>
    public const int AgentStartsSeconds = 120;

    /// <summary>As Until, with <paramref name="state"/> read at the timeout and said first (WOR-0368: what the thing waited
    /// on was doing, a round's state or a commit's outcome, so a failure on a loaded machine says why without a rerun).</summary>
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

    /// <summary>The agents (state, what they're doing, their transcript's last lines), what the fake claude logged, and crash.log.</summary>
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
        // WOR-0396: an agent "Starting…" past a 30 s wait under load is either waiting on pool work (its launch's disk work,
        // its process start) or on a claude process slow to come up; agents.log's steps and the pool's delay tell them apart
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
        // WOR-0387: how far each agent's start got (pick, process start, init), and whether the pool was starved: a chat
        // stuck "Starting" with no fake claude logged could have been either, and the run's folder was gone by the time it was read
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

    /// <summary>The thread pool as a timeout finds it (WOR-0396): its threads, the work waiting for one, and how long a new
    /// work item waited to run (up to 5 s), so a wait that ran out on a starved pool says so.</summary>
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

    /// <summary>Save what the window shows as a PNG in this test's folder; returns its path. Agents doing QA
    /// open these to see a change without a running app.</summary>
    public string Shot(string name)
    {
        Dispatcher.UIThread.RunJobs();
        AvaloniaHeadlessPlatform.ForceRenderTimerTick();
        var frame = Window.CaptureRenderedFrame() ?? throw new InvalidOperationException("Nothing was drawn.");
        var path = Path.Combine(Folder, name + ".png");
#pragma warning disable CS0618 // the newer overload wants encoder options; a plain PNG is all this needs
        frame.Save(path);
#pragma warning restore CS0618
        return path;
    }

    /// <summary>What the fake claude logged: each entry's kind (start, message, ask) and fields.</summary>
    public IReadOnlyList<JsonObject> ClaudeCalls()
    {
        var calls = new List<JsonObject>();
        foreach (var line in ReadShared(ClaudeLog).Split('\n'))
        {
            if (line.Trim().Length == 0) continue;
            try { calls.Add(JsonNode.Parse(line)!.AsObject()); }
            catch (JsonException) { } // the last line, half written as we read: the next look gets it whole
        }
        return calls;
    }

    /// <summary>A file another process may have open to write (fake claude appending to its log): read with
    /// read/write sharing, as File.ReadAllLines doesn't (it refused while python had the log open and failed a
    /// test, WOR-0127), retrying a moment if Windows still says no.</summary>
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

    /// <summary>The messages agents were sent, in order (a card agent's first is its prompt).</summary>
    public IReadOnlyList<string> Prompts() => ClaudeCalls().Where(c => (string?)c["kind"] == "message").Select(c => (string)c["text"]!).ToList();

    /// <summary>What went wrong in a view (crash.log in the instance), or empty.</summary>
    public string Crashes() => ReadShared(Path.Combine(Home, "crash.log"));

    /// <summary>Delete the last run's folder; git keeps its objects read-only, which Directory.Delete refuses.</summary>
    static void Wipe(string folder)
    {
        // A theory's cases share a folder: the case before may still be letting go of files in it (its agents'
        // processes ending), so a held file is waited out for a few seconds rather than failing the next case.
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

    /// <summary>The project's repo as every test starts it (a README, one commit), made once a run and copied into each
    /// test's folder: three git processes a test cost 0.3 to 1.9 s, about two minutes a run (WOR-0226).</summary>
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

    /// <summary>Run git in a repo; throws with git's error if it fails.</summary>
    public static void Git(string repo, params string[] args)
    {
        var (_, error, code) = BoundedGit.Git(repo, args);
        if (code != 0) throw new InvalidOperationException($"git {string.Join(' ', args)}: {error}");
    }

    /// <summary>Darg closing as a crash or an update leaves it, then opening again on the same instance (WOR-0221). Every
    /// agent is saved as it stands (what the window's Closing does), its saved files are kept as they are at that moment,
    /// the app is closed, the files are put back as they were (a crash writes nothing after; Darg's own close of a session
    /// doesn't either), <paramref name="whileClosed"/> runs, and a new window opens.</summary>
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
        // close the projects, not just their agents' sessions: the window closing leaves their view models, board
        // watchers and timers alive in the shared app, and work they had queued (a send-back's rework agent still
        // picking its model, a QA agent due when a turn ends) started agents during the next test, logging into its
        // FAKE_LOG (WOR-0131). Close ends every agent, those mid-pick too, stops the watchers and starts nothing after.
        foreach (var p in Main.Projects.ToList()) p.Close();
        foreach (var a in Main.Mascot.Live().ToList()) a.Shut();
        Main.Mascot.Close(); // and its spare session (WOR-0235)
        Main.Sync.Dispose(); // no push on this close (AUT-0005): the test's remote may be gone already
        _window.Close();
        _window = null;
        Dispatcher.UIThread.RunJobs();
    }
}
