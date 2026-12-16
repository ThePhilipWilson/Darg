using System.Diagnostics;
using System.Text.Json.Nodes;
using Avalonia.Headless.XUnit;
using Darg.Core;
using Darg.Desktop.ViewModels;

namespace Darg.Desktop.Tests;

/// <summary>AUT-0005: making a card pulls first (at most 3 s, none when offline) and syncs straight after, whichever way the
/// card is made; closing commits and pushes, waiting up to 10 s with "Pushing…" showing. The quiet time and the timer are
/// left at their defaults (30 s, 5 min), so only the trigger under test can have pushed.</summary>
public class AutoSyncCardTests
{
    static readonly (string, string)[] Never = [];
    /// <summary>For the tests of pulling first (WOR-0368). The pull may take as long as git-bound work may
    /// (<see cref="DargApp.GitWorkSeconds"/>), not 3 s (that is A_slow_pull_holds_the_card_back_no_more_than_3_seconds's):
    /// beside other suites a round took 45 s, so the card was made after 20 s without it, numbered beside the Mac's. And no
    /// round runs but the one at open and the card's: the quiet time, timer and gap are out of reach. The Mac's round runs on
    /// the test's thread, which is the app's UI thread, so the app's quiet timer (30 s after what it wrote at start) was
    /// overdue by the time it ended and fired at once, its round the one running when the card asked for its pull. (The
    /// Mac's own CantPush was its git failing under load: <see cref="AutoSyncTests.MacSyncs"/>.)</summary>
    static readonly (string, string)[] Patient =
    [
        ("DARG_SYNC_CARD_MS", (DargApp.GitWorkSeconds * 1000).ToString(System.Globalization.CultureInfo.InvariantCulture)),
        ("DARG_SYNC_QUIET_MS", "3600000"), ("DARG_SYNC_SECONDS", "3600"), ("DARG_SYNC_GAP_MS", "3600000"),
    ];

    /// <summary>For the tests of pushing on close (WOR-0368, WOR-0334's): closing waits for the round as long as background
    /// git work may take, not 10 s (the default), which a round beside other suites outlasted, so Darg closed with the push
    /// unmade; and, as with <see cref="Patient"/>, no other round runs.</summary>
    static readonly (string, string)[] PatientClose =
    [
        ("DARG_SYNC_CLOSE_MS", (DargApp.GitWorkSeconds * 1000).ToString(System.Globalization.CultureInfo.InvariantCulture)),
        ("DARG_SYNC_QUIET_MS", "3600000"), ("DARG_SYNC_SECONDS", "3600"), ("DARG_SYNC_GAP_MS", "3600000"),
    ];

    /// <summary>A description new-card takes (amber or better).</summary>
    const string Described = "**What is wanted:** count every coin in the jar and write the total on the label, so we know how much there is " +
                             "before the bank trip.\n**Where:** `src/Coins.cs`\n**Done when:** the total matches the bank's count.";

    /// <summary>The other machine makes a card and pushes it, so the remote is ahead of this machine.</summary>
    static Card MacMakes(AutoSyncTests.Setup s, string title)
    {
        var card = BoardStore.Create(DiskFileStore.Instance, s.MacBoard, title, "");
        AutoSyncTests.MacSyncs(s.Machines);
        return card;
    }

    static string Number(string id) => id[(id.IndexOf('-') + 1)..];

    /// <summary>The card the PC made: numbered after the Mac's (so it pulled first), with the Mac's beside it here, and on the
    /// remote (so a round ran straight after it: <see cref="Patient"/> keeps the quiet time and timer from running one).</summary>
    static async Task MadeAfterPull(DargApp app, AutoSyncTests.Setup s, Card mac, string id)
    {
        Assert.True(int.Parse(Number(mac.Id)) + 1 == int.Parse(Number(id)),
            $"made {id} beside the Mac's {mac.Id}; the last round here ended {s.Target.State?.Text} at {s.Target.LastEnded:HH:mm:ss.fff}, {s.Target.Rounds} rounds, running {s.Target.Running}");
        Assert.Contains(BoardStore.ReadCards(DiskFileStore.Instance, s.PcBoard), c => c.Id == mac.Id);
        var made = BoardStore.ReadCards(DiskFileStore.Instance, s.PcBoard).Single(c => c.Id == id);
        await app.Until(() => s.Machines.OnRemote($"tasks/Main/items/{made.File}") is not null, $"{id} on the remote right after it was made",
            () => $"{s.Target.Rounds} rounds, running {s.Target.Running}, the last ended {s.Target.LastEnded:HH:mm:ss.fff}: {s.Target.State?.Text}", DargApp.GitWorkSeconds);
    }

    [AvaloniaFact]
    public async Task New_card_with_the_remote_ahead_pulls_first_and_pushes_after()
    {
        using var app = DargApp.Make();
        using var s = await AutoSyncTests.Make(app, Patient);
        await s.Opened();
        var mac = MacMakes(s, "weigh the coins");

        var reply = JsonNode.Parse(await app.Api("new-card", new
        {
            project = "proj", title = "count the coins",
            description = Described,
        }))!;

        await MadeAfterPull(app, s, mac, (string)reply["id"]!);
        Assert.Equal("", app.Crashes());
    }

    [AvaloniaFact]
    public async Task The_phone_s_quick_add_pulls_first_too()
    {
        using var app = DargApp.Make();
        using var s = await AutoSyncTests.Make(app, Patient);
        await s.Opened();
        var mac = MacMakes(s, "weigh the coins");

        var reply = JsonNode.Parse(await app.Api("new-card", new { project = "proj", title = "count the coins", board = "Main", column = "In Progress" }))!;

        await MadeAfterPull(app, s, mac, (string)reply["id"]!);
    }

    [AvaloniaFact]
    public async Task A_card_made_with_Card_on_the_board_pulls_first()
    {
        using var app = DargApp.Make();
        using var s = await AutoSyncTests.Make(app, Patient);
        await s.Opened();
        var mac = MacMakes(s, "weigh the coins");

        s.Board.NewCardCommand.Execute(null);
        var editor = s.Board.Editor!;
        editor.Title = "count the coins";
        await editor.SaveCommand.ExecuteAsync(null);

        Assert.Null(s.Board.Editor);
        var made = BoardStore.ReadCards(DiskFileStore.Instance, s.PcBoard).Single(c => c.Title == "count the coins");
        await MadeAfterPull(app, s, mac, made.Id);
        Assert.Equal("", app.Crashes());
    }

    [AvaloniaFact]
    public async Task A_note_s_ticket_pulls_first()
    {
        using var app = DargApp.Make();
        using var s = await AutoSyncTests.Make(app, Patient);
        await s.Opened();
        var mac = MacMakes(s, "weigh the coins");

        var notes = s.Proj.Notes!;
        notes.NewNoteCommand.Execute(null);
        notes.Editor!.Text = "count the coins in the jar";
        await notes.Editor.MakeTicketCommand.ExecuteAsync(null);

        var made = BoardStore.ReadCards(DiskFileStore.Instance, s.PcBoard).Single(c => c.Id != mac.Id && c.Id != s.Card.Id);
        await MadeAfterPull(app, s, mac, made.Id);
        Assert.Equal("", app.Crashes());
    }

    [AvaloniaFact]
    public async Task Make_cards_on_a_plan_pulls_first()
    {
        using var app = DargApp.Make();
        var design = Directory.CreateDirectory(Path.Combine(app.Docs, "design")).FullName;
        File.WriteAllText(Path.Combine(design, "coins.md"), """
            ---
            kind: feature
            status: draft
            board: Main
            ---
            # Coins

            ## Goals
            - Know how much is in the jar.

            ## Cards

            ### Count the coins
            Count every coin in the jar and say the total.
            **Where:** `src/Coins.cs`
            **Done when:** the total matches the bank's count.
            """.ReplaceLineEndings("\r\n"));
        using var s = await AutoSyncTests.Make(app, Patient);
        await s.Opened();
        var mac = MacMakes(s, "weigh the coins");

        var made = JsonNode.Parse(await app.Api("plan-cards", new { project = "proj", plan = "coins" }))!;

        await MadeAfterPull(app, s, mac, (string)made["made"]![0]!["id"]!);
        Assert.Equal("", app.Crashes());
    }

    [AvaloniaFact]
    public async Task A_card_made_offline_is_made_at_once_and_left_to_push()
    {
        using var app = DargApp.Make();
        using var s = await AutoSyncTests.Make(app, Never, beforeStart: s => Offline(app, s));
        await app.Until(() => s.Target.State?.Kind == SyncKind.Offline, "the round at open to find the remote gone",
            () => $"{s.Target.Rounds} rounds, running {s.Target.Running}, the last ended {s.Target.LastEnded:HH:mm:ss.fff}: {s.Target.State?.Text}", DargApp.GitWorkSeconds);

        // made at once: what a card waits on before it is made is already over, so no pull holds it. Asked directly rather than
        // timed (WOR-0334): beside other suites the make itself once took 62 s, a write of the card file with the disk
        // saturated. BeforeCard starts nothing when the last round found the remote gone, so asking it here changes nothing
        Assert.True(app.Main.Sync.BeforeCard("proj").IsCompleted, "a card made offline waits for a pull");
        var reply = JsonNode.Parse(await app.Api("new-card", new
        {
            project = "proj", title = "count the coins",
            description = Described,
        }))!;

        var made = BoardStore.ReadCards(DiskFileStore.Instance, s.PcBoard).Single(c => c.Id == (string)reply["id"]!);
        // the round after commits it, and it waits to go
        await app.Until(() => s.Machines.Pc.Git("log", "--format=%s", "-1").Contains("new card") && !s.Target.Running, "the new card committed here", DargApp.GitWorkSeconds);
        Assert.Equal(SyncKind.Offline, s.Target.State!.Kind);
        Assert.Null(s.Machines.OnRemote($"tasks/Main/items/{made.File}"));
    }

    [AvaloniaFact]
    public async Task A_slow_pull_holds_the_card_back_no_more_than_3_seconds()
    {
        // a remote that takes its time (a train's network): the card is made after 3 s and the round carries on
        using var app = DargApp.Make();
        using var s = await AutoSyncTests.Make(app, Never);
        await s.Opened();
        using var sync = new AutoSync(AutoSync.Timings.Default with { Every = TimeSpan.FromHours(1) });
        var release = new ManualResetEventSlim();
        sync.Add(new AutoSync.Target("slow", s.Machines.Pc.Darg, DargRemote.Branch, () =>
        {
            release.Wait(TimeSpan.FromMinutes(15));
            return (SyncRound.Run(new SyncRequest(s.Machines.Pc.Darg, s.Machines.Pc.Mark, Darg.Core.Git.Adapters.HubClis.Real, DargRemote.Branch) { On = false }), "");
        }));
        var making = new CardMaking(DiskFileStore.Instance) { Before = () => sync.BeforeCard("slow"), After = () => sync.AfterCard("slow") };

        var clock = Stopwatch.StartNew();
        var card = await making.Create(s.PcBoard, "count the coins");
        clock.Stop();

        // waited for the pull, then made the card while the round is still held: the round can't end before release, so
        // making it at all shows the card didn't wait for the round (were it to, the round would end at release's 15 minutes
        // and "still going" fails). No upper bound on the time (WOR-0334): beside other suites the 3 s wait plus making the
        // card took 13 s once, and 128 s another time, all but 3 of it one write of the card file with the disk at 100% busy
        Assert.True(clock.Elapsed.TotalSeconds >= 2.5, $"made in {clock.Elapsed.TotalSeconds:0.0} s, before the 3 s wait");
        Assert.True(File.Exists(Path.Combine(s.PcBoard, "items", card.File)));
        Assert.True(sync["slow"]!.Running, "the round still going");
        release.Set();
        await app.Until(() => !sync["slow"]!.Running, "the slow round and the one after the card to end", DargApp.GitWorkSeconds);
    }

    [AvaloniaFact]
    public async Task Closing_with_a_change_pushes_it_before_the_window_goes()
    {
        using var app = DargApp.Make();
        using var s = await AutoSyncTests.Make(app, PatientClose);
        await s.Opened();
        BoardStore.Move(DiskFileStore.Instance, s.PcBoard, s.Card.Id, s.Column("In Progress"));
        var window = app.Window;
        var closed = false;
        window.Closed += (_, _) => closed = true;

        window.Close();

        Assert.False(closed, "the window went before the push");
        Assert.StartsWith("Pushing…", app.Main.Pushing);
        Assert.Equal(TimeSpan.FromSeconds(DargApp.GitWorkSeconds), app.Main.Sync.Times.CloseWait); // DARG_SYNC_CLOSE_MS read
        await DargApp.Wait(() => closed, "the window to close once pushed", DargApp.GitWorkSeconds + 15);
        var onRemote = s.Machines.OnRemote(s.CardFile);
        if (onRemote?.Contains("**Status:** In Progress") != true)
            Assert.Fail($"the remote lacks the moved card. On the remote: {onRemote}\n On the PC now: {File.ReadAllText(Path.Combine(s.Machines.Pc.Darg, s.CardFile))}\n" +
                s.Machines.Pc.Git("log", "-p", "-3", "--format=%h %ad %s", "--date=iso", "--", "tasks"));
    }

    [AvaloniaFact]
    public async Task Closing_offline_commits_the_change_and_closes_anyway()
    {
        using var app = DargApp.Make();
        using var s = await AutoSyncTests.Make(app, PatientClose);
        await s.Opened();
        Offline(app, s);
        BoardStore.Move(DiskFileStore.Instance, s.PcBoard, s.Card.Id, s.Column("In Progress"));
        var window = app.Window;
        var closed = false;
        window.Closed += (_, _) => closed = true;

        window.Close();

        await DargApp.Wait(() => closed, "the window to close with the remote gone", DargApp.GitWorkSeconds + 15);
        // committed here, counted to push when this machine next opens
        Assert.Contains("1 card changed", s.Machines.Pc.LastMessage());
        Assert.Equal("", s.Machines.Pc.Git("status", "--porcelain", "--", "tasks"));
        Assert.Contains("**Status:** Backlog", s.Machines.OnRemote(s.CardFile));
    }

    [Fact]
    public void A_git_that_cannot_start_counts_as_a_change_so_closing_still_looks()
    {
        // WOR-0351: Windows couldn't start git (a loaded machine) and the check answered "nothing changed", so closing ran no
        // round and the window went with the moved card unpushed. Unsure means the round looks for itself
        Assert.True(AutoSync.HasChanges(Path.GetTempPath(), true, git: new Darg.Core.Tests.FaultyGit().Die("status", 1)));
    }

    [Fact]
    public void Only_CardMaking_calls_what_makes_a_card()
    {
        // AUT-0005: every way the app makes a card goes through CardMaking, so each pulls first and syncs after; a new way
        // that calls Core's makers directly fails here
        var root = new DirectoryInfo(AppContext.BaseDirectory);
        while (root is not null && !File.Exists(Path.Combine(root.FullName, "Darg.sln"))) root = root.Parent;
        Assert.NotNull(root);
        var src = Path.Combine(root.FullName, "src", "Darg.Desktop");
        string[] makers = ["BoardStore.Create(DiskFileStore.Instance, ", "BoardLayouts.Add(DiskFileStore.Instance, ", "NoteStore.MakeTicket(", "PlanStore.MakeCards(", "PlanStore.MakeAll("];
        var calls = Directory.GetFiles(src, "*.cs", SearchOption.AllDirectories)
            .Where(f => !f.Contains($"{Path.DirectorySeparatorChar}obj{Path.DirectorySeparatorChar}") && Path.GetFileName(f) != "CardMaking.cs")
            .SelectMany(f => File.ReadLines(f).Select((line, i) => (f, i, line)))
            .Where(x => makers.Any(m => x.line.Contains(m)) && !x.line.TrimStart().StartsWith("///") && !x.line.TrimStart().StartsWith("//"))
            .Select(x => $"{Path.GetFileName(x.f)}:{x.i + 1}: {x.line.Trim()}")
            .ToList();
        Assert.Empty(calls);
    }

    /// <summary>The remote stops answering: origin's GitHub URL now leads to a folder that isn't there (fake gh still says
    /// private, so the round tries and finds it gone).</summary>
    static void Offline(DargApp app, AutoSyncTests.Setup s)
    {
        AutoSyncTests.Git(app.Repo, "config", "--unset", $"url.{s.Machines.Remote.Replace('\\', '/')}.insteadOf");
        AutoSyncTests.Git(app.Repo, "config", $"url.{Path.Combine(app.Folder, "gone", "remote.git").Replace('\\', '/')}.insteadOf", AutoSyncTests.Origin);
    }
}
