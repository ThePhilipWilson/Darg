using System.Diagnostics;
using System.Text.Json.Nodes;
using Avalonia.Headless.XUnit;
using Darg.Core;
using Darg.Core.Tests;
using Darg.Desktop.ViewModels;

namespace Darg.Desktop.Tests;

/// <summary>AUT-0004: rounds run without being asked, at open, on focus, on switching, on the timer and after changes, with
/// <see cref="TwoMachines"/> playing the other machine. The project's boards are in its <c>.darg</c> (as a synced project's
/// are), and its origin is a GitHub URL (fake gh says private) that insteadOf points at the bare remote, so
/// <see cref="DargRemote"/> sends the branch there as it would on GitHub. Each test shortens only the timing it needs, so the
/// trigger it is about is the only one that could have synced.</summary>
public class AutoSyncTests
{
    internal const string Origin = "https://github.com/example-studio/proj.git";

    internal sealed class Setup : IDisposable
    {
        public required DargApp App { get; init; }
        public required TwoMachines Machines { get; init; }
        public required Card Card { get; init; }
        public string PcBoard => Machines.Pc.PathOf("tasks/Main");
        public string MacBoard => Machines.Mac.PathOf("tasks/Main");
        public ProjectViewModel Proj => App.Main.Projects.Single(p => p.Config.Id == "proj");
        public BoardViewModel Board => Proj.Board!;
        public AutoSync.Target Target => App.Main.Sync["proj"]!;
        public string Column(string name) => name == "Backlog" ? Darg.Core.Boards.Board.Backlog : BoardStore.Load(DiskFileStore.Instance, PcBoard).Columns.First(c => c.Name == name).Id;
        public string CardFile => $"tasks/Main/items/{Card.File}";

        /// <summary>The card on the PC's board, in that column.</summary>
        public bool Shows(string card, string column) => Board.Lists.Single(l => l.Id == Column(column)).Cards.Any(c => c.Id == card);

        /// <summary>The other machine moves the card and syncs.</summary>
        public void MacMoves(string column)
        {
            BoardStore.Move(DiskFileStore.Instance, MacBoard, Card.Id, Column(column));
            MacSyncs(Machines);
        }

        /// <summary>The round at open has ended. With a short timer (<paramref name="idle"/> false) the next round is under way
        /// by then whenever a round takes longer than the timer, as it does on a busy machine, so only the first round's end is
        /// waited for, not a moment with none running.</summary>
        public Task Opened(bool idle = true) => App.Until(() => Target.Rounds >= 1 && (!idle || !Target.Running), "the round at open to end", seconds: DargApp.GitWorkSeconds);

        public void Dispose() { Machines.Dispose(); App.Dispose(); }
    }

    /// <summary>The other machine (the Mac, a stand-in run by the test) syncs, and must end synced. Its round is run once more
    /// after one that didn't (WOR-0368): on a machine short of memory its own git can fail partway (a local push's helper,
    /// git failing to start), ending it CantPush, and the other machine would simply sync again; the app's rounds are what the
    /// tests are about. A second failure fails the test, naming both.</summary>
    internal static void MacSyncs(TwoMachines machines)
    {
        var first = machines.Mac.Round().State;
        if (first.Kind == SyncKind.Synced) return;
        // a git ended for taking too long dies mid-write and leaves its lock files (WOR-0334); the stand-in has no round of
        // its own clearing them as the app's does, so they go before it tries again (WOR-0462)
        ClearLocks(machines.Mac.Darg);
        var second = machines.Mac.Round().State;
        Assert.True(second.Kind == SyncKind.Synced, $"the Mac's round ended {first.Kind} ({first.Text}), and again {second.Kind} ({second.Text}); {LocksIn(machines.Mac.Darg)}");
    }

    static void ClearLocks(string folder)
    {
        if (SyncLock.FileFor(folder) is not { } mark || Path.GetDirectoryName(mark) is not { } gitDir || !Directory.Exists(gitDir)) return;
        foreach (var f in Directory.EnumerateFiles(gitDir, "*.lock").Where(f => Path.GetFileName(f) != Path.GetFileName(mark)))
            try { File.Delete(f); } catch (IOException) { }
    }

    /// <summary>The lock files in a .darg worktree's own git folder with their write times, so a failure that names a lock
    /// (WOR-0397) says which one and how old, whether it was made mid-round or is a leftover.</summary>
    static string LocksIn(string folder)
    {
        if (SyncLock.FileFor(folder) is not { } mark || Path.GetDirectoryName(mark) is not { } gitDir || !Directory.Exists(gitDir)) return "no git folder";
        var locks = Directory.EnumerateFiles(gitDir, "*.lock").Select(f => $"{Path.GetFileName(f)} written {File.GetLastWriteTimeUtc(f):HH:mm:ss.fff}Z").ToList();
        return locks.Count == 0 ? "no lock files left" : "lock files: " + string.Join(", ", locks) + $" (now {DateTime.UtcNow:HH:mm:ss.fff}Z)";
    }

    /// <summary>The app's project with its board in <c>.darg</c> on the <c>darg</c> branch, a card on it, both machines in step;
    /// <paramref name="env"/> set while the app starts (AutoSync reads its timings then), and cleared after.</summary>
    internal static async Task<Setup> Make(DargApp app, (string Name, string Value)[] env, Action<JsonObject>? config = null, Action<Setup>? beforeStart = null)
    {
        var tasks = Path.Combine(app.Repo, ProjectData.FolderName, "tasks");
        var board = BoardStore.CreateBoard(DiskFileStore.Instance, tasks, "Main", DargApp.Columns, "S");
        var card = BoardStore.Create(DiskFileStore.Instance, board, "round the coins", "");
        var machines = new TwoMachines(Path.Combine(app.Folder, "sync"), app.Repo);
        Git(app.Repo, "remote", "set-url", "origin", Origin);
        Git(app.Repo, "config", $"url.{machines.Remote.Replace('\\', '/')}.insteadOf", Origin);

        var file = Path.Combine(app.Home, "instance.json");
        var json = JsonNode.Parse(File.ReadAllText(file))!;
        var proj = json["projects"]![0]!.AsObject();
        proj["boards"] = tasks;
        config?.Invoke(json.AsObject());
        File.WriteAllText(file, json.ToJsonString());

        var s = new Setup { App = app, Machines = machines, Card = BoardStore.ReadCards(DiskFileStore.Instance, board).Single(c => c.Id == card.Id) };
        beforeStart?.Invoke(s);
        foreach (var (name, value) in env) Environment.SetEnvironmentVariable(name, value);
        try { await app.Start(); }
        finally { foreach (var (name, _) in env) Environment.SetEnvironmentVariable(name, null); }
        if (beforeStart is null) await app.Until(() => s.Shows(card.Id, "Backlog"), "the card on the board");
        return s;
    }

    static readonly (string, string)[] Never = [];

    [AvaloniaFact]
    public async Task A_card_moved_on_the_other_machine_before_opening_shows_after_open()
    {
        using var app = DargApp.Make();
        // moved on the Mac and pushed while this machine had Darg closed, and Darg opening on another project, so the focus
        // the window gets as it opens syncs that one, not this
        using var s = await Make(app, Never, json =>
            json["projects"]!.AsArray().Add(new JsonObject { ["id"] = "other", ["name"] = "Other", ["color"] = "#7ab8e0" }),
            beforeStart: s =>
            {
                s.MacMoves("In Progress");
                File.WriteAllText(Path.Combine(app.Home, "last-project"), "other");
            });
        Assert.Equal("other", app.Main.Selected?.Config.Id);

        // DargApp.Wait, not Until: Until's diagnosis reads the one project a test usually has
        await DargApp.Wait(() => s.Shows(s.Card.Id, "In Progress"), "the Mac's move on the board after open");
        Assert.Equal("", app.Crashes());
    }

    [AvaloniaFact]
    public async Task A_card_moved_on_the_other_machine_shows_after_the_window_gets_focus()
    {
        using var app = DargApp.Make();
        using var s = await Make(app, [("DARG_SYNC_GAP_MS", "0")]);
        await s.Opened();
        s.MacMoves("In Progress");

        app.Main.WindowActive = false;
        app.Main.WindowActive = true;

        await app.Until(() => s.Shows(s.Card.Id, "In Progress"), "the Mac's move on the board after a focus", DargApp.GitWorkSeconds);
        Assert.Equal(SyncKind.Synced, s.Target.State!.Kind);
        Assert.Equal("", app.Crashes());
    }

    [AvaloniaFact]
    public async Task Focus_within_the_minute_of_a_round_starts_none()
    {
        using var app = DargApp.Make();
        // the focus is within Gap of the last round whatever the Mac's git costs (a minute passed under load, which made it a
        // focus past the gap that rightly starts a round, WOR-0462), and no timer round comes meanwhile
        using var s = await Make(app, [("DARG_SYNC_GAP_MS", "3600000"), ("DARG_SYNC_SECONDS", "3600")]);
        await s.Opened();
        var rounds = s.Target.Rounds;
        s.MacMoves("In Progress");

        app.Main.WindowActive = false;
        app.Main.WindowActive = true;
        Assert.False(s.Target.Running, "a round started by the focus");
        await DargApp.Settle(1500);

        Assert.Equal(rounds, s.Target.Rounds);
        Assert.True(s.Shows(s.Card.Id, "Backlog"), "the card still where this machine last saw it");
    }

    [AvaloniaFact]
    public async Task A_card_moved_on_the_other_machine_shows_after_switching_to_the_project()
    {
        using var app = DargApp.Make();
        using var s = await Make(app, [("DARG_SYNC_GAP_MS", "0")], json =>
            json["projects"]!.AsArray().Add(new JsonObject { ["id"] = "other", ["name"] = "Other", ["color"] = "#7ab8e0" }));
        await s.Opened();
        var other = app.Main.Projects.Single(p => p.Config.Id == "other");
        app.Main.Selected = other;
        await DargApp.Settle();
        s.MacMoves("In Progress");

        app.Main.Selected = s.Proj;

        await DargApp.Wait(() => s.Shows(s.Card.Id, "In Progress"), "the Mac's move on the board after switching to the project");
        Assert.Equal("", app.Crashes());
    }

    [AvaloniaFact]
    public async Task A_card_moved_on_the_other_machine_shows_after_the_timer()
    {
        using var app = DargApp.Make();
        using var s = await Make(app, [("DARG_SYNC_SECONDS", "1")]);
        await s.Opened(idle: false);
        s.MacMoves("In Progress");

        // nothing pressed, focused or switched
        await app.Until(() => s.Shows(s.Card.Id, "In Progress"), "the Mac's move on the board after the timer", DargApp.GitWorkSeconds);
        Assert.Equal("", app.Crashes());
    }

    [AvaloniaFact]
    public async Task A_burst_of_card_moves_is_pushed_as_one_commit_after_the_quiet_time()
    {
        using var app = DargApp.Make();
        using var s = await Make(app, [("DARG_SYNC_QUIET_MS", "1500")]);
        var cards = new[] { s.Card }.Concat(Enumerable.Range(0, 2).Select(i => BoardStore.Create(DiskFileStore.Instance, s.PcBoard, $"coin {i}", ""))).ToList();
        await s.Opened();
        // whatever the app or those cards wrote at start goes first
        await app.Until(() => !s.Target.Running && s.Machines.OnRemote($"tasks/Main/items/{cards[2].File}") is not null, "the cards made at start to be pushed", DargApp.GitWorkSeconds);
        await DargApp.Settle(2000);
        await app.Until(() => !s.Target.Running, "any round to end", DargApp.GitWorkSeconds);
        var before = Git(s.Machines.Remote, "rev-parse", "darg");

        foreach (var c in cards)
        {
            BoardStore.Move(DiskFileStore.Instance, s.PcBoard, c.Id, s.Column("In Progress"));
            await DargApp.Settle(300);
        }

        await app.Until(() => cards.All(c => s.Machines.OnRemote($"tasks/Main/items/{c.File}")?.Contains("**Status:** In Progress") == true),
            "the three moves on the remote", DargApp.GitWorkSeconds);
        var after = Git(s.Machines.Remote, "rev-parse", "darg");
        var commits = Git(s.Machines.Remote, "log", "--format=%s", $"{before}..{after}", "--", "tasks/Main/items").Split('\n', StringSplitOptions.RemoveEmptyEntries);
        Assert.Single(commits);
        Assert.Contains("3 cards changed", commits[0]);
        Assert.Equal("", app.Crashes());
    }

    [AvaloniaFact]
    public async Task A_conversation_copy_waits_out_the_change_rounds_and_goes_on_close()
    {
        // WOR-0343: a turn's end rewrites the agent's session/ copy; a change round sends the agent's record, not a fresh
        // whole conversation, and the push as Darg closes sends it
        using var app = DargApp.Make();
        // closing may wait for its push as long as background git work may take (WOR-0368: 10 s ran out beside other suites)
        using var s = await Make(app, [("DARG_SYNC_QUIET_MS", "500"), ("DARG_SYNC_CLOSE_MS", (DargApp.GitWorkSeconds * 1000).ToString(System.Globalization.CultureInfo.InvariantCulture))]);
        await s.Opened();
        await app.Until(() => !s.Target.Running, "the round at open to end", DargApp.GitWorkSeconds);
        const string conversation = "agents/a1/session/s1.jsonl";

        // a conversation alone starts no round
        var rounds = s.Target.Rounds;
        s.Machines.Pc.Write(conversation, "{\"type\":\"user\"}\n");
        await DargApp.Settle(2000);
        Assert.Equal(rounds, s.Target.Rounds);

        // the agent's record beside it does, and goes without it
        s.Machines.Pc.Write("agents/a1/agent.json", "{\"id\":\"a1\"}");
        await app.Until(() => s.Machines.OnRemote("agents/a1/agent.json") is not null, "the agent's record on the remote", DargApp.GitWorkSeconds);
        await app.Until(() => !s.Target.Running, "the round to end", DargApp.GitWorkSeconds);
        Assert.Null(s.Machines.OnRemote(conversation));

        Assert.True(await app.Main.Sync.PushBeforeClosing());
        Assert.Equal("{\"type\":\"user\"}\n", s.Machines.OnRemote(conversation));
        Assert.Equal("", app.Crashes());
    }

    [AvaloniaFact]
    public async Task A_project_switched_off_in_Setup_pushes_nothing()
    {
        using var app = DargApp.Make();
        using var s = await Make(app, [("DARG_SYNC_SECONDS", "1"), ("DARG_SYNC_QUIET_MS", "200"), ("DARG_SYNC_GAP_MS", "0")]);
        await s.Opened(idle: false);

        app.Main.OpenSetupCommand.Execute(null);
        var setup = app.Main.Setup!;
        setup.Projects.Single(p => p.Name == "Proj").Sync = false;
        setup.SaveCommand.Execute(null);
        Assert.False(InstanceConfig.Load(folder: app.Home).Projects.Single(p => p.Id == "proj").Syncs);
        // a round that started before the switch may still be syncing: the moves wait until one has found it off
        await app.Until(() => s.Target.State?.Kind == SyncKind.Off && !s.Target.Running, "a round to find sync switched off before the moves", DargApp.GitWorkSeconds);

        s.MacMoves("Done"); // what the other machine pushes doesn't come in
        BoardStore.Move(DiskFileStore.Instance, s.PcBoard, s.Card.Id, s.Column("In Progress")); // and what this one does doesn't go
        app.Main.WindowActive = false;
        app.Main.WindowActive = true;
        await app.Until(() => s.Target.State?.Kind == SyncKind.Off, "a round to find sync switched off", DargApp.GitWorkSeconds);
        await DargApp.Settle(3000); // the timer, the watcher and the focus have each had their turn

        Assert.Contains("**Status:** Done", s.Machines.OnRemote(s.CardFile));
        Assert.Contains("**Status:** In Progress", File.ReadAllText(Path.Combine(s.PcBoard, "items", s.Card.File)));
        Assert.Equal(SyncKind.Off, s.Target.State!.Kind);
        Assert.Equal("", app.Crashes());
    }

    [AvaloniaFact]
    public async Task What_is_typed_in_the_open_card_is_saved_before_a_round_and_the_panel_stays_open()
    {
        using var app = DargApp.Make();
        using var s = await Make(app, [("DARG_SYNC_GAP_MS", "0")]);
        await s.Opened();
        s.Proj.OpenCommand.Execute("Board");
        var tile = s.Board.Lists.SelectMany(l => l.Cards).Single(c => c.Id == s.Card.Id);
        s.Board.Open(tile);
        var editor = s.Board.Editor!;
        editor.Description = "Typed on this machine and not saved yet.";

        app.Main.WindowActive = false;
        app.Main.WindowActive = true;

        await app.Until(() => s.Machines.OnRemote(s.CardFile)?.Contains("Typed on this machine") == true, "what was typed on the remote", DargApp.GitWorkSeconds);
        Assert.Same(editor, s.Board.Editor);
        Assert.Equal("", app.Crashes());
    }

    [Theory]
    [InlineData("tasks/Main/items/S-0001 - Coins.md", true)]
    [InlineData("tasks/Main/board.json", true)]
    [InlineData("tasks/Main/items/S-0001 - Coins.mine.md", false)]
    [InlineData("tasks/Main/board.mine.json", false)]
    [InlineData(".git", false)]
    [InlineData("index.lock", false)]
    [InlineData("agents/a1/agent.json", true)]
    [InlineData("agents/a1/session/s1.jsonl", false)] // WOR-0343: the timer round takes it once still
    [InlineData("chats/c1/session/s1.jsonl", false)]
    public void The_watcher_counts_changes_but_mine_copies_and_git_s_own(string rel, bool counts)
    {
        var folder = Path.Combine(Path.GetTempPath(), "darg-autosync", ".darg");
        Assert.Equal(counts, AutoSync.Counts(folder, Path.Combine(folder, rel)));
    }

    /// <summary>A test's own git: run once more a second later when it dies before it runs (an exit code outside 0 to 255
    /// and nothing said, as 0xC0000142 on a loaded machine, WOR-0394), and a failure names the step and exit code.</summary>
    internal static string Git(string cwd, params string[] args)
    {
        var (code, output, error) = GitOnce(cwd, args);
        if ((code < 0 || code > 255) && output.Length == 0 && error.Trim().Length == 0)
        {
            Thread.Sleep(SyncRound.DiedRetry);
            (code, output, error) = GitOnce(cwd, args);
        }
        if (code != 0) throw new InvalidOperationException($"git {string.Join(' ', args)} exited {SyncRound.ExitText(code)}: {error}");
        return output;
    }

    static (int Code, string Output, string Error) GitOnce(string cwd, string[] args)
    {
        var (output, error, code) = BoundedGit.Git(cwd, args, before: ["-c", "user.name=t", "-c", "user.email=t@example.com"]);
        return (code, output.Trim(), error);
    }
}
