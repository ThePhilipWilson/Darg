using System.Diagnostics;
using Darg.Core;

namespace Darg.Core.Tests;

/// <summary>WOR-0248: a card blocked by something that isn't a card. Its Blocked and Blocked until lines, setting and clearing
/// them (setting moves it to the backlog), the shapes of Blocked until Darg can check, the sweep that keeps blocked cards in
/// the backlog and clears ended waits, and the reason counting as an open blocker wherever work starts.</summary>
public sealed class CardWaitTests : IDisposable
{
    readonly string _root = Path.Combine(Path.GetTempPath(), "darg-wait-" + Guid.NewGuid().ToString("N")[..8]);
    readonly string _boards;

    public CardWaitTests() => _boards = Directory.CreateDirectory(Path.Combine(_root, "tasks")).FullName;
    public void Dispose()
    {
        try
        {
            foreach (var f in Directory.EnumerateFiles(_root, "*", SearchOption.AllDirectories)) File.SetAttributes(f, FileAttributes.Normal); // git's read-only objects
            Directory.Delete(_root, true);
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException) { }
    }

    static BoardCard C(string id, string column, string? blocked = null, string? until = null, bool done = false) =>
        new(new Card(id, id + " title", column, "", "Task", [], id + ".md", "") { Blocked = blocked, BlockedUntil = until },
            "Main", column, id + ".md", false, false, done);

    static readonly DateTime Now = new(2026, 11, 29, 9, 0, 0);

    [Fact]
    public void The_lines_among_the_properties_are_read_and_ones_in_the_description_are_not()
    {
        var card = BoardStore.Parse("# T-0002: x\n\n- **Status:** In Progress\n- **Labels:** a\n- **Blocked by:** T-0001\n- **Blocked:** waits on   the release\n" +
                                    "- **Blocked until:** 2026-12-06\n- **Created:** 2026-11-20\n\n## Description\n\n- **Blocked:** not this\n", "x.md")!;
        Assert.Equal("waits on the release", card.Blocked);
        Assert.Equal("2026-12-06", card.BlockedUntil);
        Assert.Equal(["T-0001"], card.BlockedBy);
        Assert.True(card.HasBlockers);

        var quoted = BoardStore.Parse("# T-0003: y\n\n- **Status:** To Do\n\n## Description\n\n- **Blocked:** quoted\n- **Blocked until:** 2026-12-06\n", "y.md")!;
        Assert.Null(quoted.Blocked);
        Assert.Null(quoted.BlockedUntil);
        Assert.False(quoted.HasBlockers);
        // an empty line is no block
        Assert.Null(BoardStore.Parse("# T-0004: z\n\n- **Status:** To Do\n- **Blocked:**\n", "z.md")!.Blocked);
        // a change to the reason is a change to the card (the tile is made again)
        Assert.False(card.SameAs(card with { Blocked = "something else" }));
    }

    [Fact]
    public void Setting_it_writes_the_lines_and_moves_the_card_to_the_backlog_and_clearing_leaves_it_there()
    {
        var main = BoardStore.CreateBoard(DiskFileStore.Instance, _boards, "Main", ["To Do", "In Progress", "Done"], "T");
        var card = BoardStore.Create(DiskFileStore.Instance, main, "check a week of stalls", "Words.", labels: ["performance"]);
        BoardStore.Move(DiskFileStore.Instance, main, card.Id, "c2");
        var file = Path.Combine(main, "items", card.File);

        var set = BoardStore.SetBlocked(DiskFileStore.Instance, main, card.Id, "waits on a published build\nholding 4e76e82", "installed 4e76e82 + 7 days");
        Assert.Equal("waits on a published build holding 4e76e82", set.Blocked);
        Assert.Equal("installed 4e76e82 + 7 days", set.BlockedUntil);
        Assert.Equal("Backlog", set.Status);
        Assert.Contains(card.Id, BoardStore.Load(DiskFileStore.Instance, main).Lists[Board.Backlog].Select(c => c.Id));
        var lines = File.ReadAllLines(file);
        var labels = Array.FindIndex(lines, l => l.StartsWith("- **Labels:**"));
        Assert.Equal("- **Blocked:** waits on a published build holding 4e76e82", lines[labels + 1]);
        Assert.Equal("- **Blocked until:** installed 4e76e82 + 7 days", lines[labels + 2]);

        // set again: replaced where they are, not added twice; no until takes that line out
        BoardStore.SetBlocked(DiskFileStore.Instance, main, card.Id, "waits on the release", null);
        Assert.Single(File.ReadAllLines(file), l => l.StartsWith("- **Blocked:**"));
        Assert.DoesNotContain(File.ReadAllLines(file), l => l.StartsWith("- **Blocked until:**"));

        var cleared = BoardStore.ClearBlocked(DiskFileStore.Instance, main, card.Id);
        Assert.Null(cleared.Blocked);
        Assert.Equal("Backlog", cleared.Status);
        Assert.DoesNotContain(File.ReadAllLines(file), l => l.StartsWith("- **Blocked"));
        Assert.Contains("## Description", File.ReadAllText(file));
        Assert.Throws<ArgumentException>(() => BoardStore.SetBlocked(DiskFileStore.Instance, main, card.Id, "  "));
    }

    [Theory]
    [InlineData("2026-12-06", UntilKind.Date)]
    [InlineData("2026-12-06 14:30", UntilKind.Date)]
    [InlineData("2026-12-06 (installed copy has 4e76e82 since 2026-11-29)", UntilKind.Date)]
    [InlineData("installed 4e76e82 + 7 days", UntilKind.Installed)]
    [InlineData("Installed 4E76E82", UntilKind.Installed)]
    [InlineData("when Sam replies", UntilKind.Text)]
    [InlineData("", UntilKind.None)]
    public void Blocked_until_is_read_in_the_shapes_Darg_can_check(string value, UntilKind kind) =>
        Assert.Equal(kind, CardWait.ParseUntil(value).Kind);

    [Fact]
    public void An_installed_wait_names_its_commit_and_days()
    {
        var u = CardWait.ParseUntil("installed 4E76E82 + 7 days");
        Assert.Equal("4e76e82", u.Commit);
        Assert.Equal(7, u.Days);
        Assert.Equal(new DateTime(2026, 12, 6, 14, 30, 0), CardWait.ParseUntil("2026-12-06 14:30").Date);
    }

    [Fact]
    public void The_sweep_returns_blocked_cards_to_the_backlog_unless_an_agent_is_on_them()
    {
        var cards = new[]
        {
            C("T-1", "In Progress", "waits on the release"),
            C("T-2", "To Do", "waits on Sam"),
            C("T-3", "Backlog", "already there"),
            C("T-4", "In Progress"),                          // not blocked
            C("T-5", "Done", "finished anyway", done: true),  // done: left alone
        };
        var steps = CardWait.Sweep(cards, Now, id => id == "T-2", _ => null);
        Assert.Equal(["T-1"], steps.Select(s => s.Card.Card.Id));
        Assert.Equal(WaitAction.ToBacklog, steps[0].Action);
    }

    [Fact]
    public void A_date_wait_clears_once_it_comes_and_a_wait_in_words_never_does()
    {
        var cards = new[]
        {
            C("T-1", "Backlog", "a date", "2026-11-28"),
            C("T-2", "Backlog", "a later date", "2026-12-06"),
            C("T-3", "Backlog", "words", "when Sam replies"),
            C("T-4", "In Progress", "a date, not in the backlog", "2026-11-01"),
        };
        var steps = CardWait.Sweep(cards, Now, _ => false, _ => null);
        Assert.Equal([("T-1", WaitAction.Clear), ("T-4", WaitAction.Clear)], steps.Select(s => (s.Card.Card.Id, s.Action)));
    }

    [Fact]
    public void An_installed_wait_pins_its_end_date_once_the_commit_is_installed_and_clears_when_the_days_are_up()
    {
        var card = C("T-1", "Backlog", "a week of stalls", "installed 4e76e82 + 7 days");
        // not installed yet: nothing
        Assert.Empty(CardWait.Sweep([card], Now, _ => false, _ => null));

        // installed two days ago: the until becomes the date it ends, so a newer publish can't restart the count
        var step = Assert.Single(CardWait.Sweep([card], Now, _ => false, c => c == "4e76e82" ? Now.AddDays(-2) : null));
        Assert.Equal(WaitAction.SetUntil, step.Action);
        Assert.StartsWith("2026-12-04 (installed copy has 4e76e82 since 2026-11-27", step.Until);
        Assert.Equal(UntilKind.Date, CardWait.ParseUntil(step.Until).Kind);

        // installed eight days ago: cleared
        Assert.Equal(WaitAction.Clear, Assert.Single(CardWait.Sweep([card], Now, _ => false, _ => Now.AddDays(-8))).Action);
    }

    [Fact]
    public void Applying_a_sweep_moves_and_clears_on_the_board_files()
    {
        var main = BoardStore.CreateBoard(DiskFileStore.Instance, _boards, "Main", ["To Do", "In Progress", "Done"], "T");
        var a = BoardStore.Create(DiskFileStore.Instance, main, "blocked in progress");
        var b = BoardStore.Create(DiskFileStore.Instance, main, "wait over");
        BoardStore.SetBlocked(DiskFileStore.Instance, main, a.Id, "waits on the release", move: false);
        BoardStore.Move(DiskFileStore.Instance, main, a.Id, "c2");
        BoardStore.SetBlocked(DiskFileStore.Instance, main, b.Id, "a date", "2026-11-01");
        var cards = CardIndex.Read(DiskFileStore.Instance, _boards);

        var done = CardWait.Apply(DiskFileStore.Instance, CardWait.Sweep(cards, Now, _ => false, _ => null), name => Path.Combine(_boards, name));
        Assert.Equal(2, done.Count);
        var after = BoardStore.ReadCards(DiskFileStore.Instance, main).ToDictionary(c => c.Id);
        Assert.Equal("Backlog", after[a.Id].Status);
        Assert.Equal("waits on the release", after[a.Id].Blocked);
        Assert.Null(after[b.Id].Blocked);
        Assert.Equal("Backlog", after[b.Id].Status);
    }

    [Fact]
    public void The_reason_is_an_open_blocker_so_work_on_asks_the_API_refuses_and_a_queue_passes_it_over()
    {
        var index = Blockers.Index([C("T-1", "Backlog", "waits on the release", "2026-12-06"), C("T-2", "Backlog")]);
        var card = index["T-1"].Card;
        var open = Blockers.Open(card, index);
        var wait = Assert.Single(open);
        Assert.True(wait.IsWait);
        Assert.Equal("blocked: waits on the release", wait.Chip);
        Assert.Equal("Blocked: waits on the release (until 2026-12-06)", wait.Tip);
        Assert.Equal("Blocked: waits on the release (until 2026-12-06). Start anyway?", BlockedStart.Question(open));
        Assert.StartsWith("T-1 is marked blocked: waits on the release (until 2026-12-06): it waits until that is cleared (unblock).", BlockedStart.Refusal("T-1", open));
        Assert.EndsWith("Send force: true to start it anyway.", BlockedStart.Refusal("T-1", open));
        Assert.Equal("left out 1 blocked: T-1 (blocked: waits on the release)", BlockedStart.LeftOut([("T-1", open)]));

        var q = new CardQueue { Name = "q", Cards = ["T-1", "T-2"], Paused = false };
        var step = QueueRun.Next(q, id => index.GetValueOrDefault(id), _ => QueueAgent.None, index);
        Assert.Equal(new QueueStep.Start("T-2"), step);
        QueueRun.Started(q, "T-2");
        index["T-2"] = index["T-2"] with { Done = true };
        Assert.IsType<QueueStep.Wait>(QueueRun.Next(q, id => index.GetValueOrDefault(id), _ => QueueAgent.None, index));

        // a card agent started anyway is told about it
        var lines = BlockedStart.PromptLines(open, _ => null);
        Assert.StartsWith("This card is marked blocked: waits on the release (until 2026-12-06).", lines[0]);
        Assert.DoesNotContain(lines, l => l.Contains("Blocked by line"));
    }

    [Fact]
    public void The_installed_copy_is_found_by_the_commit_in_its_version_and_git_says_whether_it_holds_one()
    {
        var repo = Directory.CreateDirectory(Path.Combine(_root, "repo")).FullName;
        string Git(params string[] args)
        {
            return BoundedGit.Git(repo, args).Output.Trim();
        }
        Git("init", "-q");
        Git("-c", "user.email=t@example.com", "-c", "user.name=t", "commit", "-q", "--allow-empty", "-m", "one");
        var first = Git("rev-parse", "HEAD");
        Git("-c", "user.email=t@example.com", "-c", "user.name=t", "commit", "-q", "--allow-empty", "-m", "two");
        var second = Git("rev-parse", "HEAD");

        Assert.True(InstalledCopy.Contains(repo, second, first[..7]));
        Assert.False(InstalledCopy.Contains(repo, first, second[..7]));
        Assert.Null(InstalledCopy.Contains(repo, second, "0123456789abcdef0123456789abcdef01234567"));

        // a folder with no Darg in it has no build to tell of
        Assert.Null(InstalledCopy.Build(_root));
        Assert.Null(InstalledCopy.Since(first, [repo], _root));
    }

    [Fact]
    public void A_copy_not_running_from_the_install_folder_finds_it_by_the_record_or_the_shortcut()
    {
        // WOR-0248's QA: the live copy (no source.txt beside it) found no installed copy in D:/Apps/Darg, so an installed wait
        // was only ever checked by the installed copy itself
        var (record, shortcuts, standard) = (InstalledCopy.RecordFile, InstalledCopy.ShortcutFolders, InstalledCopy.StandardFolder);
        var dargInstall = Environment.GetEnvironmentVariable("DARG_INSTALL");
        try
        {
            Environment.SetEnvironmentVariable("DARG_INSTALL", null);
            var links = Directory.CreateDirectory(Path.Combine(_root, "Start Menu")).FullName;
            InstalledCopy.RecordFile = Path.Combine(_root, "local", "Darg", "installed-copy.txt");
            InstalledCopy.ShortcutFolders = [links];
            InstalledCopy.StandardFolder = Path.Combine(_root, "Programs", "Darg");
            var inst = Directory.CreateDirectory(Path.Combine(_root, "Apps", "Darg")).FullName;
            File.Copy(typeof(InstalledCopy).Assembly.Location, Path.Combine(inst, "Darg.Desktop.dll"));
            File.WriteAllText(Path.Combine(inst, "Darg.Desktop.exe"), "");
            Assert.Null(InstalledCopy.Folder()); // this test's own folder isn't a published copy, and nothing names one

            // a Darg with no source.txt beside it (a debug build) isn't the installed copy, and doesn't note itself
            Assert.False(InstalledCopy.NoteThisCopy(inst));
            Assert.False(File.Exists(InstalledCopy.RecordFile));
            Directory.CreateDirectory(Path.GetDirectoryName(InstalledCopy.RecordFile)!);
            File.WriteAllText(InstalledCopy.RecordFile, inst);
            Assert.Null(InstalledCopy.Folder());
            File.Delete(InstalledCopy.RecordFile);

            // published: it notes itself as it starts (once), and any copy then finds it
            File.WriteAllText(Path.Combine(inst, Updater.SourceFile), _root);
            Assert.True(InstalledCopy.NoteThisCopy(inst + Path.DirectorySeparatorChar));
            Assert.Equal(inst, File.ReadAllText(InstalledCopy.RecordFile).Trim());
            Assert.False(InstalledCopy.NoteThisCopy(inst));
            Assert.Equal(inst, InstalledCopy.Folder());

            // a record naming a folder that has gone is passed over
            File.WriteAllText(InstalledCopy.RecordFile, Path.Combine(_root, "gone"));
            Assert.Null(InstalledCopy.Folder());
            File.Delete(InstalledCopy.RecordFile);

            // installed before the record existed: publish.ps1's Darg.lnk shortcut says where
            if (!OperatingSystem.IsWindows()) return;
            var lnk = Path.Combine(links, "Darg.lnk");
            dynamic shell = Activator.CreateInstance(Type.GetTypeFromProgID("WScript.Shell")!)!;
            var link = shell.CreateShortcut(lnk);
            link.TargetPath = Path.Combine(inst, "Darg.Desktop.exe");
            link.WorkingDirectory = inst;
            link.Save();
            Assert.Equal(Path.Combine(inst, "Darg.Desktop.exe"), InstalledCopy.ShortcutTarget(lnk), ignoreCase: true);
            Assert.Equal(inst, InstalledCopy.Folder(), ignoreCase: true);
            Assert.Null(InstalledCopy.ShortcutTarget(Path.Combine(inst, Updater.SourceFile))); // not a shortcut
        }
        finally
        {
            (InstalledCopy.RecordFile, InstalledCopy.ShortcutFolders, InstalledCopy.StandardFolder) = (record, shortcuts, standard);
            Environment.SetEnvironmentVariable("DARG_INSTALL", dargInstall);
        }
    }
}
