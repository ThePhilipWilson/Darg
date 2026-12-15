using Darg.Core;

namespace Darg.Core.Tests;

public sealed class CreateCardTests : IDisposable
{
    // a board inside a project's boards folder, as on disk: Create looks at the boards beside it
    readonly string _root = Directory.CreateTempSubdirectory("wb-create-").FullName;
    readonly string _dir;

    public CreateCardTests()
    {
        _dir = Directory.CreateDirectory(Path.Combine(_root, "Main")).FullName;
        File.WriteAllText(Path.Combine(_dir, "board.json"), """{"columns":[{"id":"c1","name":"To Do"}],"prefix":"VOT","nextId":3,"order":{"backlog":["VOT-0001"]}}""");
        Directory.CreateDirectory(Path.Combine(_dir, "items"));
        File.WriteAllText(Path.Combine(_dir, "items", "VOT-0007 - Old.md"), "# VOT-0007: Old\n\n- **Status:** Backlog\n");
    }

    [Fact]
    public void Numbers_past_every_id_in_use_and_lands_last_in_the_backlog()
    {
        var c = BoardStore.Create(DiskFileStore.Instance, _dir, "Pause: menu?", "Esc opens it.", ["ui", "UI ", "input"]);
        Assert.Equal("VOT-0008", c.Id);
        Assert.Equal("VOT-0008 - Pause menu.md", c.File);
        Assert.Equal(["ui", "input"], c.Labels);
        var b = BoardStore.Load(DiskFileStore.Instance, _dir);
        Assert.Equal("Esc opens it.", b.Lists[Board.Backlog].Single(x => x.Id == "VOT-0008").Description);
        var json = File.ReadAllText(Path.Combine(_dir, "board.json"));
        Assert.Contains("\"nextId\": 9", json);
        // last in the backlog, by its Rank (MER-0003); VOT-0007, in no order, showed first and is ranked before it, and
        // board.json's order mirrors the backlog as it shows (VOT-0001 names no card, so it goes)
        Assert.Equal(["VOT-0007", "VOT-0008"], b.Lists[Board.Backlog].Select(x => x.Id));
        Assert.NotNull(c.Rank);
        Assert.Matches("\"backlog\": \\[\\s*\"VOT-0007\",\\s*\"VOT-0008\"\\s*\\]", json);
    }

    [Theory] // as Tatty names files (real examples from the Alpha board)
    [InlineData("Outpaint Cat uncommons/rares; holo masks for apex, cream-dream", "Outpaint Cat uncommons rares; holo masks for apex, cream-dre")]
    [InlineData("Pause: menu?", "Pause menu")]
    [InlineData("Draw Bimbo's final figure (decide flatter, inked style)", "Draw Bimbo's final figure (decide flatter, inked style)")]
    public void File_titles_follow_tattys_rule(string title, string expected) => Assert.Equal(expected, BoardStore.FileTitle(title));

    [Fact]
    public void A_blank_title_is_refused() => Assert.Throws<ArgumentException>(() => BoardStore.Create(DiskFileStore.Instance, _dir, "  \n "));

    [Fact]
    public void Update_changes_only_what_it_is_given_and_keeps_other_sections()
    {
        var c = BoardStore.Create(DiskFileStore.Instance, _dir, "First go", "Old text.", ["a"]);
        var path = Path.Combine(_dir, "items", c.File);
        File.AppendAllText(path, "\n## Notes\n\nKeep me.\n");
        var u = BoardStore.Update(DiskFileStore.Instance, _dir, c.Id, title: "Second go", description: "New text.\n\nTwo paragraphs.", priority: "High");
        Assert.Equal("VOT-0008 - Second go.md", u.File);
        Assert.False(File.Exists(path));
        var text = File.ReadAllText(Path.Combine(_dir, "items", u.File));
        Assert.Contains("# VOT-0008: Second go\n", text);
        Assert.Contains("- **Priority:** High\n", text);
        Assert.Contains("- **Labels:** a\n", text);
        Assert.Contains("## Description\n\nNew text.\n\nTwo paragraphs.\n\n## Notes\n\nKeep me.\n", text);
        Assert.Equal("New text.\n\nTwo paragraphs.", u.Description);
    }

    [Fact]
    public void A_card_is_a_task_unless_made_a_bug_and_its_type_can_change()
    {
        var c = BoardStore.Create(DiskFileStore.Instance, _dir, "Plain");
        Assert.Equal(("Task", false), (c.Kind, c.IsBug));
        var b = BoardStore.Create(DiskFileStore.Instance, _dir, "Broken", type: CardTypes.Bug);
        Assert.Contains("- **Type:** Bug\n", File.ReadAllText(Path.Combine(_dir, "items", b.File)));
        Assert.True(b.IsBug);
        var u = BoardStore.Update(DiskFileStore.Instance, _dir, c.Id, type: "Bug");
        Assert.True(u.IsBug);
        Assert.Contains("- **Type:** Bug\n", File.ReadAllText(Path.Combine(_dir, "items", u.File)));
        Assert.Equal("Task", BoardStore.Update(DiskFileStore.Instance, _dir, c.Id, type: "").Kind); // blank means Task
    }

    [Fact]
    public void A_card_without_a_type_line_reads_as_a_task_and_gets_one_when_set()
    {
        var old = BoardStore.ReadCards(DiskFileStore.Instance, _dir).Single(x => x.Id == "VOT-0007");
        Assert.Equal("Task", old.Kind);
        BoardStore.Update(DiskFileStore.Instance, _dir, "VOT-0007", type: "Bug");
        Assert.Equal("# VOT-0007: Old\n\n- **Status:** Backlog\n- **Type:** Bug\n", File.ReadAllText(Path.Combine(_dir, "items", "VOT-0007 - Old.md")));
    }

    [Theory] // words people write when the thing is a bug, and ones that only mention one
    [InlineData("Bug forgetting an agent doesn't refresh the board", null, "Bug")]
    [InlineData("bug: drag drops on the wrong column", null, "Bug")]
    [InlineData("[BUG] crash on open", null, "Bug")]
    [InlineData("Bugs in the wall archive", null, "Bug")]
    [InlineData("- bug - toasts open the wrong agent", null, "Bug")]
    [InlineData("Crash on open", "bug", "Bug")]
    [InlineData("Crash on open", "type: bug", "Bug")]
    [InlineData("Crash on open", "Type/Bug", "Bug")]
    [InlineData("got a bug with lots of overlapping text at the top of the agent bar", null, "Bug")]
    [InlineData("had a bug where I created a postit and then had it make a ticket", null, "Bug")]
    [InlineData("there's a bug in the wall archive", null, "Bug")]
    [InlineData("the bug where toasts open the wrong agent", null, "Bug")]
    [InlineData("fix logo aliasing", null, "Bug")]
    [InlineData("Fix write it down text being white on postits", null, "Bug")]
    [InlineData("the update button is broken", null, "Bug")]
    [InlineData("app crashes when a board has no columns", null, "Bug")]
    [InlineData("doc links don't work", null, "Bug")]
    [InlineData("cross repo links aren't working", null, "Bug")]
    [InlineData("drag stopped working after the rename", null, "Bug")]
    [InlineData("toasts open the wrong agent", null, "Bug")]
    [InlineData("fettle pip is cut off so not full circle", null, "Bug")]
    [InlineData("performance issues. noticeable hanging when starting tickets", null, "Bug")]
    [InlineData("ticket types, task and bug for now", null, "Task")]
    [InlineData("Debugger attach button", null, "Task")]
    [InlineData("bugbear art pass", null, "Task")]
    [InlineData("fixed-width column option", null, "Task")]
    [InlineData("don't need a notification for every task that finishes", null, "Task")]
    [InlineData("documentation links need to work", null, "Task")]
    [InlineData("Board polish", "debugging", "Task")]
    public void Guesses_bug_from_the_words_or_labels(string text, string? label, string expected) =>
        Assert.Equal(expected, CardTypes.Guess(text, label is null ? null : [label]));

    [Fact]
    public void A_note_that_opens_with_bug_becomes_a_bug_card()
    {
        var notes = Directory.CreateDirectory(Path.Combine(_root, "notes")).FullName;
        var n = NoteStore.Save(notes, new Note(NoteStore.NewId(), "Bug: the wall forgets its scroll", "Loose", "yellow", [], "", ""), Darg.Core.Platform.Adapters.DiskFileStore.Instance);
        Assert.True(NoteStore.MakeTicket(notes, n, _dir, Darg.Core.Platform.Adapters.DiskFileStore.Instance).Card.IsBug);
    }

    public void Dispose() => Directory.Delete(_root, true);
}

public sealed class NoteStoreTests : IDisposable
{
    readonly string _dir = Directory.CreateTempSubdirectory("wb-notes-").FullName;

    [Fact]
    public void Saves_and_reads_back_with_obsidian_properties()
    {
        var n = NoteStore.Save(_dir, new Note(NoteStore.NewId(), "Homewrecker as its own deity\nmirror of Rivals", "Thinking about", "pink", ["ideas", "design"], "", ""), Darg.Core.Platform.Adapters.DiskFileStore.Instance);
        var text = File.ReadAllText(Path.Combine(_dir, n.Id + ".md"));
        Assert.StartsWith("---\ncolumn: Thinking about\ncolour: pink\ntags: [ideas, design]\n", text);
        var back = Assert.Single(NoteStore.List(_dir, Darg.Core.Platform.Adapters.DiskFileStore.Instance));
        Assert.Equal((n.Id, n.Text, n.Column, n.Colour, n.Created), (back.Id, back.Text, back.Column, back.Colour, back.Created));
        Assert.Equal(["ideas", "design"], back.Tags);
        Assert.Equal("Homewrecker as its own deity", back.FirstLine);
    }

    [Fact]
    public void Organise_prompt_lists_the_loose_notes_columns_and_tags_but_not_ticketed_ones()
    {
        var a = NoteStore.Save(_dir, new Note("a1", "Fettle should blink\nmore often", "Loose", "yellow", ["ui"], "", ""), Darg.Core.Platform.Adapters.DiskFileStore.Instance);
        var b = NoteStore.Save(_dir, new Note("b2", "Done already", "Loose", "pink", ["ops"], "", "WOR-0001"), Darg.Core.Platform.Adapters.DiskFileStore.Instance);
        var prompt = NoteStore.OrganisePrompt(_dir, [a, b], ["Loose", "Parked"], Darg.Core.Platform.Adapters.DiskFileStore.Instance)!;
        Assert.Contains("1 post-it in", prompt);
        Assert.Contains("\"Loose\", \"Parked\"", prompt);
        Assert.Contains("Tags already in use: ops, ui.", prompt);
        Assert.Contains("- a1.md [Loose; yellow; ui]: Fettle should blink / more often", prompt);
        Assert.DoesNotContain("b2.md", prompt);
        Assert.Null(NoteStore.OrganisePrompt(_dir, [b], ["Loose"], Darg.Core.Platform.Adapters.DiskFileStore.Instance));
    }

    [Fact]
    public void A_note_without_properties_is_a_loose_yellow_note()
    {
        File.WriteAllText(Path.Combine(_dir, "hand.md"), "Written in Obsidian\n");
        var n = Assert.Single(NoteStore.List(_dir, Darg.Core.Platform.Adapters.DiskFileStore.Instance));
        Assert.Equal(("Loose", "yellow", "Written in Obsidian"), (n.Column, n.Colour, n.Text));
    }

    [Fact]
    public void Delete_moves_the_note_aside()
    {
        var n = NoteStore.Save(_dir, new Note("x1", "gone", "Loose", "yellow", [], "", ""), Darg.Core.Platform.Adapters.DiskFileStore.Instance);
        NoteStore.Delete(_dir, n.Id, Darg.Core.Platform.Adapters.DiskFileStore.Instance);
        Assert.Empty(NoteStore.List(_dir, Darg.Core.Platform.Adapters.DiskFileStore.Instance));
        Assert.True(File.Exists(Path.Combine(_dir, ".deleted", "x1.md")));
    }

    [Fact]
    public void Make_it_a_ticket_creates_the_card_and_marks_the_note()
    {
        var board = Directory.CreateDirectory(Path.Combine(_dir, "board")).FullName;
        File.WriteAllText(Path.Combine(board, "board.json"), """{"columns":[],"prefix":"T","nextId":1,"order":{}}""");
        var n = NoteStore.Save(_dir, new Note("n1", "Cow: the pail\nfills across the run", "Loose", "green", ["design"], "", ""), Darg.Core.Platform.Adapters.DiskFileStore.Instance);
        var (note, card) = NoteStore.MakeTicket(_dir, n, board, Darg.Core.Platform.Adapters.DiskFileStore.Instance);
        Assert.Equal("T-0001", card.Id);
        Assert.Equal("Cow: the pail", card.Title);
        Assert.StartsWith("fills across the run", card.Description);
        Assert.Equal(["design"], card.Labels);
        Assert.Equal("T-0001", note.Ticket);
        Assert.Equal("T-0001", NoteStore.List(_dir, Darg.Core.Platform.Adapters.DiskFileStore.Instance).Single(x => x.Id == "n1").Ticket);
    }

    [Theory] // WOR-0082: real post-its whose words past character 70 were lost
    [InlineData("finished agent reports. when a task has been viewed as done by an agent it should mark the ticket done.",
        "finished agent reports", "when a task has been viewed as done by an agent it should mark the ticket done.")]
    [InlineData("a top bar that isn't the windows bar. got darg twice at the top, would rather have our own top bar",
        "a top bar that isn't the windows bar", "got darg twice at the top, would rather have our own top bar")]
    [InlineData("Commit and push rules should be per repo, not one rule for all of Workbench. Fettle is told \"Never commit\" everywhere.",
        "Commit and push rules should be per repo, not one rule for all of Workbench", "Fettle is told \"Never commit\" everywhere.")]
    [InlineData("why does the wall forget its scroll when a note is ticketed and the board reloads? it jumps to the top",
        "why does the wall forget its scroll when a note is ticketed and the board reloads?", "it jumps to the top")]
    [InlineData("multi-agent flows, e.g. designer, engineer and qa handing work on to each other until the qa passes it",
        "multi-agent flows, e.g. designer, engineer and qa handing work on to…",
        "multi-agent flows, e.g. designer, engineer and qa handing work on to each other until the qa passes it")]
    [InlineData("not particularly easy to create new boards, would really like a Smart Generate boards that figures out how best to organise the backlog",
        "not particularly easy to create new boards, would really like a Smart…",
        "not particularly easy to create new boards, would really like a Smart Generate boards that figures out how best to organise the backlog")]
    [InlineData("Cow: the pail\nfills across the run", "Cow: the pail", "fills across the run")]
    [InlineData("I want a restart and update button.", "I want a restart and update button.", "")]
    public void A_long_first_line_gives_a_short_title_and_keeps_every_word(string text, string title, string body)
    {
        Assert.Equal((title, body), NoteStore.TicketText(text));
        Assert.True(title.TrimEnd('…').Length <= NoteStore.TitleMax || !title.EndsWith('…'));
        var words = (string s) => s.Replace("…", " ").Split((char[])[' ', '\n'], StringSplitOptions.RemoveEmptyEntries).Select(w => w.TrimEnd('.'));
        Assert.Empty(words(text).Except(words(title + " " + body)));
    }

    [Fact]
    public void A_long_note_becomes_a_card_with_the_rest_in_its_description_and_a_type()
    {
        var board = Directory.CreateDirectory(Path.Combine(_dir, "board")).FullName;
        File.WriteAllText(Path.Combine(board, "board.json"), """{"columns":[],"prefix":"T","nextId":1,"order":{}}""");
        var n = NoteStore.Save(_dir, new Note("n1", "had a bug where I created a postit and then had it make a ticket but when I clicked the ticket link it wouldn't open it. leaving and coming back it opened\nso not refreshed?", "Loose", "yellow", [], "", ""), Darg.Core.Platform.Adapters.DiskFileStore.Instance);
        var (_, card) = NoteStore.MakeTicket(_dir, n, board, Darg.Core.Platform.Adapters.DiskFileStore.Instance);
        Assert.Equal("had a bug where I created a postit and then had it make a ticket but…", card.Title);
        Assert.StartsWith("had a bug where I created a postit and then had it make a ticket but when I clicked the ticket link it wouldn't open it. leaving and coming back it opened\n\nso not refreshed?\n\nFrom a note on the wall (n1).", card.Description);
        Assert.True(card.IsBug);
    }

    [Fact]
    public void Many_notes_become_tickets_oldest_first_skipping_ones_that_have_one()
    {
        var board = Directory.CreateDirectory(Path.Combine(_dir, "board")).FullName;
        File.WriteAllText(Path.Combine(board, "board.json"), """{"columns":[],"prefix":"T","nextId":1,"order":{}}""");
        var newer = NoteStore.Save(_dir, new Note("b", "newer", "Loose", "yellow", [], "2026-11-16 12:00", ""), Darg.Core.Platform.Adapters.DiskFileStore.Instance);
        var older = NoteStore.Save(_dir, new Note("a", "older", "Loose", "yellow", [], "2026-11-15 09:00", ""), Darg.Core.Platform.Adapters.DiskFileStore.Instance);
        var done = NoteStore.Save(_dir, new Note("c", "done", "Loose", "yellow", [], "2026-11-14 09:00", "T-0099"), Darg.Core.Platform.Adapters.DiskFileStore.Instance);
        var cards = NoteStore.MakeTickets(_dir, [newer, done, older], board, Darg.Core.Platform.Adapters.DiskFileStore.Instance);
        Assert.Equal(["older", "newer"], cards.Select(c => c.Title));
        Assert.Equal(["T-0001", "T-0002"], cards.Select(c => c.Id));
        var notes = NoteStore.List(_dir, Darg.Core.Platform.Adapters.DiskFileStore.Instance).ToDictionary(n => n.Id, n => n.Ticket);
        Assert.Equal("T-0001", notes["a"]);
        Assert.Equal("T-0002", notes["b"]);
        Assert.Equal("T-0099", notes["c"]);
    }

    [Fact]
    public void A_note_goes_to_the_archive_when_its_ticket_is_completed_and_back_when_it_reopens()
    {
        var boards = Directory.CreateDirectory(Path.Combine(_dir, "tasks")).FullName;
        var board = Directory.CreateDirectory(Path.Combine(boards, "Main")).FullName;
        File.WriteAllText(Path.Combine(board, "board.json"), """{"columns":[{"id":"c1","name":"In Progress"}],"prefix":"T","nextId":1,"order":{}}""");
        var notes = Directory.CreateDirectory(Path.Combine(_dir, "notes")).FullName;
        var n = NoteStore.Save(notes, new Note("n1", "ship it", "Loose", "yellow", [], "", ""), Darg.Core.Platform.Adapters.DiskFileStore.Instance);
        var (_, card) = NoteStore.MakeTicket(notes, n, board, Darg.Core.Platform.Adapters.DiskFileStore.Instance);
        NoteStore.Save(notes, new Note("n2", "lost ticket", "Loose", "yellow", [], "", "T-0099"), Darg.Core.Platform.Adapters.DiskFileStore.Instance);
        NoteStore.Save(notes, new Note("n3", "no ticket", "Loose", "yellow", [], "", ""), Darg.Core.Platform.Adapters.DiskFileStore.Instance);

        Assert.Equal((0, 0), NoteStore.SyncArchive(notes, NoteStore.TicketStatuses(boards, Darg.Core.Platform.Adapters.DiskFileStore.Instance), Darg.Core.Platform.Adapters.DiskFileStore.Instance));
        Assert.Equal("Backlog", NoteStore.TicketStatuses(boards, Darg.Core.Platform.Adapters.DiskFileStore.Instance)[card.Id]);

        BoardStore.Move(DiskFileStore.Instance, board, card.Id, Board.Completed);
        Assert.Equal((1, 0), NoteStore.SyncArchive(notes, NoteStore.TicketStatuses(boards, Darg.Core.Platform.Adapters.DiskFileStore.Instance), Darg.Core.Platform.Adapters.DiskFileStore.Instance));
        Assert.Equal(["n2", "n3"], NoteStore.List(notes, Darg.Core.Platform.Adapters.DiskFileStore.Instance).Select(x => x.Id).Order());
        Assert.Equal("n1", NoteStore.Archived(notes, Darg.Core.Platform.Adapters.DiskFileStore.Instance).Single().Id);

        BoardStore.Move(DiskFileStore.Instance, board, card.Id, "c1");
        Assert.Equal((0, 1), NoteStore.SyncArchive(notes, NoteStore.TicketStatuses(boards, Darg.Core.Platform.Adapters.DiskFileStore.Instance), Darg.Core.Platform.Adapters.DiskFileStore.Instance));
        Assert.Empty(NoteStore.Archived(notes, Darg.Core.Platform.Adapters.DiskFileStore.Instance));
        Assert.Equal(3, NoteStore.List(notes, Darg.Core.Platform.Adapters.DiskFileStore.Instance).Count);
    }

    [Fact] // WOR-0231: the wall reads its tickets' cards alone, not every card on every board
    public void Ticket_statuses_open_only_the_wanted_cards_files()
    {
        var boards = Directory.CreateDirectory(Path.Combine(_dir, "tasks")).FullName;
        var board = Directory.CreateDirectory(Path.Combine(boards, "Main")).FullName;
        File.WriteAllText(Path.Combine(board, "board.json"), """{"columns":[{"id":"c1","name":"In Progress"}],"prefix":"T","nextId":1,"order":{}}""");
        var wanted = BoardStore.Create(DiskFileStore.Instance, board, "the one a note names");
        var other = BoardStore.Create(DiskFileStore.Instance, board, "nobody's ticket");
        BoardStore.Move(DiskFileStore.Instance, board, wanted.Id, "c1");
        // a card file named for no ID is still found when a wanted ID has no file named for it
        var odd = BoardStore.Create(DiskFileStore.Instance, board, "renamed by hand");
        File.Move(Path.Combine(board, "items", odd.File), Path.Combine(board, "items", "renamed.md"));

        // the other card's file held open with no sharing: reading every card, as before, fails on it
        using (new FileStream(Path.Combine(board, "items", other.File), FileMode.Open, FileAccess.Read, FileShare.None))
        {
            Assert.ThrowsAny<IOException>(() => NoteStore.TicketStatuses(boards, Darg.Core.Platform.Adapters.DiskFileStore.Instance));
            var statuses = NoteStore.TicketStatuses(boards, Darg.Core.Platform.Adapters.DiskFileStore.Instance, [wanted.Id, odd.Id, "T-0099", ""]);
            Assert.Equal(2, statuses.Count);
            Assert.Equal("In Progress", statuses[wanted.Id]);
            Assert.Equal("Backlog", statuses[odd.Id]);
        }
        Assert.Empty(NoteStore.TicketStatuses(boards, Darg.Core.Platform.Adapters.DiskFileStore.Instance, []));
        Assert.Empty(NoteStore.TicketStatuses(null, Darg.Core.Platform.Adapters.DiskFileStore.Instance, [wanted.Id]));
    }

    [Theory]
    [InlineData("WOR-0231 - Reload Artifacts and Notes.md", "WOR-0231")] [InlineData("T-0001.md", "T-0001")]
    [InlineData("renamed.md", null)] [InlineData("WOR-0231 notes.md", null)] [InlineData("WOR-0231 - x.txt", null)]
    public void A_card_files_id_is_the_start_of_its_name(string file, string? id) => Assert.Equal(id, NoteStore.CardFileId(file));

    [Fact] // WOR-0231: the whole wall in one read, so the app can read it off the UI thread and show it at once
    public void Read_wall_syncs_the_archive_and_gives_the_wall_as_it_is_after()
    {
        var boards = Directory.CreateDirectory(Path.Combine(_dir, "tasks")).FullName;
        var board = Directory.CreateDirectory(Path.Combine(boards, "Main")).FullName;
        File.WriteAllText(Path.Combine(board, "board.json"), """{"columns":[{"id":"c1","name":"In Progress"}],"prefix":"T","nextId":1,"order":{}}""");
        var notes = Directory.CreateDirectory(Path.Combine(_dir, "notes")).FullName;
        var (_, done) = NoteStore.MakeTicket(notes, NoteStore.Save(notes, new Note("n1", "ship it", "Loose", "yellow", [], "2026-11-01 10:00", ""), Darg.Core.Platform.Adapters.DiskFileStore.Instance), board, Darg.Core.Platform.Adapters.DiskFileStore.Instance);
        var (_, open) = NoteStore.MakeTicket(notes, NoteStore.Save(notes, new Note("n2", "fix it", "Loose", "yellow", [], "2026-11-02 10:00", ""), Darg.Core.Platform.Adapters.DiskFileStore.Instance), board, Darg.Core.Platform.Adapters.DiskFileStore.Instance);
        NoteStore.Save(notes, new Note("n3", "loose", "Parked", "pink", [], "2026-11-03 10:00", ""), Darg.Core.Platform.Adapters.DiskFileStore.Instance);
        NoteStore.Save(NoteStore.ArchiveFolder(notes), new Note("n0", "reopened", "Loose", "yellow", [], "2026-10-01 10:00", open.Id), Darg.Core.Platform.Adapters.DiskFileStore.Instance);
        BoardStore.Move(DiskFileStore.Instance, board, done.Id, Board.Completed);

        var read = NoteStore.ReadWall(notes, boards, Darg.Core.Platform.Adapters.DiskFileStore.Instance);

        Assert.Equal((1, 1), (read.ArchivedNow, read.Restored));
        Assert.Equal(["n3", "n2", "n0"], read.Notes.Select(n => n.Id)); // newest first, as List gives them
        Assert.Equal(["n1"], read.Archived.Select(n => n.Id));
        Assert.Equal(read.Notes.Select(n => n.Id).Order(), NoteStore.List(notes, Darg.Core.Platform.Adapters.DiskFileStore.Instance).Select(n => n.Id).Order());
        Assert.Equal(["n1"], NoteStore.Archived(notes, Darg.Core.Platform.Adapters.DiskFileStore.Instance).Select(n => n.Id));
        Assert.Equal(new HashSet<string> { done.Id, open.Id }, read.Tickets());
        Assert.Equal(2, read.Statuses.Count);
        Assert.Equal(NoteStore.Columns(notes, Darg.Core.Platform.Adapters.DiskFileStore.Instance), read.Columns);
        Assert.Equal(NoteStore.DefaultWidth, read.Width);
        Assert.Equal((0, 0), (NoteStore.ReadWall(notes, boards, Darg.Core.Platform.Adapters.DiskFileStore.Instance).ArchivedNow, NoteStore.ReadWall(notes, boards, Darg.Core.Platform.Adapters.DiskFileStore.Instance).Restored));
    }

    [Theory] // a board that ends in its own Done column never uses Completed
    [InlineData("Completed", true)] [InlineData("completed", true)] [InlineData("Done", true)] [InlineData(" done ", true)]
    [InlineData("In Progress", false)] [InlineData("", false)] [InlineData("Backlog", false)] [InlineData("Done-ish", false)]
    public void Completed_means_the_completed_list_or_a_done_column(string status, bool done) =>
        Assert.Equal(done, NoteStore.IsCompleted(status));

    public void Dispose() => Directory.Delete(_dir, true);
}

public sealed class WallColumnTests : IDisposable
{
    readonly string _dir = Directory.CreateTempSubdirectory("wb-wallcols-").FullName;

    Note Put(string id, string column, string ticket = "") => NoteStore.Save(_dir, new Note(id, "text " + id, column, "yellow", [], "2026-11-16 10:00", ticket), Darg.Core.Platform.Adapters.DiskFileStore.Instance);

    [Fact]
    public void Column_width_defaults_clamps_and_survives_column_edits()
    {
        Assert.Equal(NoteStore.DefaultWidth, NoteStore.ColumnWidth(_dir, Darg.Core.Platform.Adapters.DiskFileStore.Instance));
        NoteStore.SetColumnWidth(_dir, 400, Darg.Core.Platform.Adapters.DiskFileStore.Instance);
        Assert.Equal(400, NoteStore.ColumnWidth(_dir, Darg.Core.Platform.Adapters.DiskFileStore.Instance));
        NoteStore.AddColumn(_dir, Darg.Core.Platform.Adapters.DiskFileStore.Instance);
        Assert.Equal(400, NoteStore.ColumnWidth(_dir, Darg.Core.Platform.Adapters.DiskFileStore.Instance));
        NoteStore.SetColumnWidth(_dir, 5000, Darg.Core.Platform.Adapters.DiskFileStore.Instance);
        Assert.Equal(NoteStore.MaxWidth, NoteStore.ColumnWidth(_dir, Darg.Core.Platform.Adapters.DiskFileStore.Instance));
        File.WriteAllText(Path.Combine(_dir, "wall.json"), "{\"width\":\"wide\"}");
        Assert.Equal(NoteStore.DefaultWidth, NoteStore.ColumnWidth(_dir, Darg.Core.Platform.Adapters.DiskFileStore.Instance));
    }

    [Fact]
    public void Adding_starts_from_the_default_columns_and_numbers_new_ones()
    {
        Assert.Equal("New column", NoteStore.AddColumn(_dir, Darg.Core.Platform.Adapters.DiskFileStore.Instance));
        Assert.Equal("New column 2", NoteStore.AddColumn(_dir, Darg.Core.Platform.Adapters.DiskFileStore.Instance));
        Assert.Equal([.. NoteStore.DefaultColumns, "New column", "New column 2"], NoteStore.Columns(_dir, Darg.Core.Platform.Adapters.DiskFileStore.Instance));
    }

    [Fact]
    public void Renaming_moves_its_notes_with_it_archived_ones_too_and_keeps_other_wall_settings()
    {
        File.WriteAllText(Path.Combine(_dir, "wall.json"), """{"columns":["Loose","Ideas"],"other":1}""");
        Put("a", "Ideas"); Put("b", "Loose");
        NoteStore.Save(NoteStore.ArchiveFolder(_dir), new Note("c", "old", "Ideas", "yellow", [], "2026-11-16 10:00", "WOR-0001"), Darg.Core.Platform.Adapters.DiskFileStore.Instance);
        NoteStore.RenameColumn(_dir, "Ideas", "  Someday   maybe ", Darg.Core.Platform.Adapters.DiskFileStore.Instance);
        Assert.Equal(["Loose", "Someday maybe"], NoteStore.Columns(_dir, Darg.Core.Platform.Adapters.DiskFileStore.Instance));
        Assert.Equal("Someday maybe", NoteStore.List(_dir, Darg.Core.Platform.Adapters.DiskFileStore.Instance).Single(n => n.Id == "a").Column);
        Assert.Equal("Loose", NoteStore.List(_dir, Darg.Core.Platform.Adapters.DiskFileStore.Instance).Single(n => n.Id == "b").Column);
        Assert.Equal("Someday maybe", NoteStore.Archived(_dir, Darg.Core.Platform.Adapters.DiskFileStore.Instance).Single().Column);
        Assert.Contains("\"other\": 1", File.ReadAllText(Path.Combine(_dir, "wall.json")));
    }

    [Theory]
    [InlineData("")]
    [InlineData("Ticketed")]
    [InlineData("archive")]
    [InlineData("parked")] // another column's name, in any case
    public void Bad_names_are_refused(string name) =>
        Assert.Throws<InvalidOperationException>(() => NoteStore.RenameColumn(_dir, "Loose", name, Darg.Core.Platform.Adapters.DiskFileStore.Instance));

    [Fact]
    public void A_case_only_rename_is_allowed()
    {
        NoteStore.RenameColumn(_dir, "Loose", "loose", Darg.Core.Platform.Adapters.DiskFileStore.Instance);
        Assert.Equal("loose", NoteStore.Columns(_dir, Darg.Core.Platform.Adapters.DiskFileStore.Instance)[0]);
    }

    [Fact]
    public void A_column_only_notes_name_joins_the_wall_when_renamed()
    {
        Put("a", "Stray");
        NoteStore.RenameColumn(_dir, "Stray", "Kept", Darg.Core.Platform.Adapters.DiskFileStore.Instance);
        Assert.Equal([.. NoteStore.DefaultColumns, "Kept"], NoteStore.Columns(_dir, Darg.Core.Platform.Adapters.DiskFileStore.Instance));
        Assert.Equal("Kept", NoteStore.List(_dir, Darg.Core.Platform.Adapters.DiskFileStore.Instance).Single().Column);
    }

    [Fact]
    public void Removing_sends_its_loose_notes_to_the_first_column_and_the_last_one_stays()
    {
        Put("a", "Thinking about"); Put("b", "Thinking about", "WOR-0002"); Put("c", "Loose");
        Assert.Equal(1, NoteStore.RemoveColumn(_dir, "Thinking about", Darg.Core.Platform.Adapters.DiskFileStore.Instance)); // the ticketed one moves but isn't counted: it shows in Ticketed
        Assert.Equal(["Loose", "Parked"], NoteStore.Columns(_dir, Darg.Core.Platform.Adapters.DiskFileStore.Instance));
        Assert.All(NoteStore.List(_dir, Darg.Core.Platform.Adapters.DiskFileStore.Instance), n => Assert.Equal("Loose", n.Column));
        NoteStore.RemoveColumn(_dir, "Loose", Darg.Core.Platform.Adapters.DiskFileStore.Instance);
        Assert.Equal("Parked", NoteStore.List(_dir, Darg.Core.Platform.Adapters.DiskFileStore.Instance).Single(n => n.Id == "c").Column);
        Assert.Throws<InvalidOperationException>(() => NoteStore.RemoveColumn(_dir, "Parked", Darg.Core.Platform.Adapters.DiskFileStore.Instance));
    }

    [Fact]
    public void Shifting_swaps_with_a_neighbour_and_stops_at_the_ends()
    {
        NoteStore.ShiftColumn(_dir, "Parked", -1, Darg.Core.Platform.Adapters.DiskFileStore.Instance);
        Assert.Equal(["Loose", "Parked", "Thinking about"], NoteStore.Columns(_dir, Darg.Core.Platform.Adapters.DiskFileStore.Instance));
        NoteStore.ShiftColumn(_dir, "Loose", -1, Darg.Core.Platform.Adapters.DiskFileStore.Instance);
        NoteStore.ShiftColumn(_dir, "Thinking about", 1, Darg.Core.Platform.Adapters.DiskFileStore.Instance);
        Assert.Equal(["Loose", "Parked", "Thinking about"], NoteStore.Columns(_dir, Darg.Core.Platform.Adapters.DiskFileStore.Instance));
    }

    [Fact]
    public void Moving_a_column_puts_it_before_another_or_last()
    {
        var start = NoteStore.Columns(_dir, Darg.Core.Platform.Adapters.DiskFileStore.Instance).ToList();
        Assert.Equal(3, start.Count);
        NoteStore.MoveColumn(_dir, start[2], start[0], Darg.Core.Platform.Adapters.DiskFileStore.Instance);
        Assert.Equal([start[2], start[0], start[1]], NoteStore.Columns(_dir, Darg.Core.Platform.Adapters.DiskFileStore.Instance));
        NoteStore.MoveColumn(_dir, start[2], null, Darg.Core.Platform.Adapters.DiskFileStore.Instance);
        Assert.Equal([start[0], start[1], start[2]], NoteStore.Columns(_dir, Darg.Core.Platform.Adapters.DiskFileStore.Instance));
        NoteStore.MoveColumn(_dir, "no such column", start[0], Darg.Core.Platform.Adapters.DiskFileStore.Instance);
        Assert.Equal(start, NoteStore.Columns(_dir, Darg.Core.Platform.Adapters.DiskFileStore.Instance));
    }

    public void Dispose() => Directory.Delete(_dir, true);
}

public sealed class PictureTests : IDisposable
{
    readonly string _dir = Directory.CreateTempSubdirectory("wb-pic-").FullName;
    public void Dispose() => Directory.Delete(_dir, true);

    string Png(string name)
    {
        var p = Path.Combine(_dir, name);
        File.WriteAllBytes(p, [0x89, 0x50, 0x4E, 0x47]);
        return p;
    }

    [Fact]
    public void Add_copies_in_and_never_overwrites()
    {
        var notes = Directory.CreateDirectory(Path.Combine(_dir, "notes")).FullName;
        var src = Png("My Shot (1).PNG");
        Assert.Equal("images/My-Shot-1.png", Pictures.Add(notes, src, DiskFileStore.Instance));
        Assert.Equal("images/My-Shot-1-2.png", Pictures.Add(notes, src, DiskFileStore.Instance));
        Assert.True(File.Exists(Path.Combine(notes, "images", "My-Shot-1.png")));
        Assert.Throws<InvalidOperationException>(() => Pictures.Add(notes, Path.Combine(_dir, "x.txt"), DiskFileStore.Instance));
    }

    [Fact]
    public void A_note_keeps_its_image_through_save_and_parse()
    {
        var notes = Directory.CreateDirectory(Path.Combine(_dir, "notes")).FullName;
        var n = NoteStore.Save(notes, new Note("n1", "holiday", "Loose", "pink", [], "", "", "images/a.png"), Darg.Core.Platform.Adapters.DiskFileStore.Instance);
        Assert.Equal("images/a.png", NoteStore.List(notes, Darg.Core.Platform.Adapters.DiskFileStore.Instance).Single().Image);
        Assert.Equal("", NoteStore.Parse(NoteStore.Render(n with { Image = "" }), "n1")!.Image);
    }

    [Fact]
    public void A_ticket_made_from_a_picture_note_carries_the_picture()
    {
        var boards = Directory.CreateDirectory(Path.Combine(_dir, "tasks")).FullName;
        var board = Directory.CreateDirectory(Path.Combine(boards, "Main")).FullName;
        File.WriteAllText(Path.Combine(board, "board.json"), """{"columns":[{"id":"c1","name":"In Progress"}],"prefix":"T","nextId":1,"order":{}}""");
        var notes = Directory.CreateDirectory(Path.Combine(_dir, "notes")).FullName;
        var img = Pictures.Add(notes, Png("shot.png"), DiskFileStore.Instance);
        var n = NoteStore.Save(notes, new Note("n1", "fix this look", "Loose", "yellow", [], "", "", img), DiskFileStore.Instance);
        var (_, card) = NoteStore.MakeTicket(notes, n, board, DiskFileStore.Instance);
        Assert.Contains("![](images/shot.png)", card.Description);
        Assert.Single(Pictures.InDescription(board, card.Description, DiskFileStore.Instance));
    }

    [Fact]
    public void Description_images_that_are_missing_or_not_pictures_are_skipped()
    {
        var board = Directory.CreateDirectory(Path.Combine(_dir, "b")).FullName;
        var ok = Pictures.Add(board, Png("a b.png"), DiskFileStore.Instance);
        var found = Pictures.InDescription(board, $"x\n\n![]({ok})\n![](images/gone.png)\n![t](https://x.test/a.png)\n![](notes.md)", DiskFileStore.Instance);
        Assert.Single(found);
    }
}
