using Darg.Core;
using Xunit;

namespace Darg.Core.Tests;

/// <summary>
/// The board, card, note, plan and report stores on a <see cref="MemoryFileStore"/> (WOR-0499): no folder, no disk. What each
/// store does with its files is pinned here once; the on-disk format stays covered by the stores' own tests on real folders.
/// </summary>
public class FileStoreFeatureTests
{
    static readonly string Root = Path.Combine(Path.GetTempPath(), "darg-fake-" + Guid.NewGuid().ToString("N"));
    static string P(params string[] parts) => Path.Combine([Root, .. parts]);

    [Fact] public void A_board_is_made_filled_moved_and_deleted_without_a_disk()
    {
        var f = new MemoryFileStore();
        var boards = P("boards");
        var folder = BoardStore.CreateBoard(boards, "Main", ["To Do", "Done"], "TST", f);
        Assert.Equal(["Main"], BoardStore.List(boards, f));
        Assert.False(Directory.Exists(boards)); // nothing reached the disk

        var card = BoardStore.Create(folder, "First card", "A description", files: f);
        Assert.Equal("TST-0001", card.Id);
        Assert.Contains(BoardStore.Load(folder, f).Lists[Board.Backlog], c => c.Id == "TST-0001");

        BoardStore.Move(folder, card.Id, "c1", files: f);
        Assert.Contains(BoardStore.Load(folder, f).Lists["c1"], c => c.Id == card.Id);

        var renamed = BoardStore.Update(folder, card.Id, title: "Renamed", files: f);
        Assert.Equal("Renamed", renamed.Title);
        Assert.Contains(f.Paths, p => p.EndsWith("TST-0001 - Renamed.md", StringComparison.OrdinalIgnoreCase));

        Assert.Equal("TST-0002", BoardStore.Create(folder, "Second", files: f).Id);
        BoardStore.Delete(folder, card.Id, f);
        Assert.DoesNotContain(BoardStore.ReadCards(folder, f), c => c.Id == card.Id);
        Assert.Contains(f.Paths, p => p.Contains(".deleted", StringComparison.OrdinalIgnoreCase));
        // a deleted card's id is never handed out again
        Assert.Equal("TST-0003", BoardStore.Create(folder, "Third", files: f).Id);
    }

    [Fact] public void A_card_moves_to_another_board_keeping_its_id()
    {
        var f = new MemoryFileStore();
        var boards = P("boards");
        var a = BoardStore.CreateBoard(boards, "A", ["To Do"], "TST", f);
        var b = BoardStore.CreateBoard(boards, "B", ["To Do"], "TST", f);
        var card = BoardStore.Create(a, "Travels", files: f);
        BoardStore.Transfer(a, b, card.Id, f);
        Assert.Empty(BoardStore.ReadCards(a, f));
        Assert.Equal(card.Id, Assert.Single(BoardStore.ReadCards(b, f)).Id);
    }

    [Fact] public void Card_decisions_are_written_and_answered_in_the_card_file()
    {
        var f = new MemoryFileStore();
        var file = P("card.md");
        f.WriteAllText(file, "# TST-0001: A\n\n- **Status:** For Human Attention\n\n## Description\n\nSomething.\n");
        var decision = new CardDecision("Which?", [new("Yes", "do it", DecisionAction.Done, true), new("No", "don't", DecisionAction.Back, false)], "", "agent a1");
        decision.WriteTo(file, f);
        Assert.NotNull(CardDecision.Read(f.ReadAllText(file)));
        var answered = CardDecision.Answer(file, "Yes", "", new DateTime(2026, 12, 1, 10, 0, 0), f);
        Assert.Equal("Which?", answered?.Question);
        Assert.Contains("**Answer:** Yes", f.ReadAllText(file));
    }

    [Fact] public void The_notes_wall_saves_lists_archives_and_deletes_notes()
    {
        var f = new MemoryFileStore();
        var wall = P("notes");
        NoteStore.Save(wall, new Note("n1", "hello", "Ideas", "yellow", [], "2026-12-01 10:00", "", ""), f);
        Assert.Equal("hello", Assert.Single(NoteStore.List(wall, f)).Text);
        Assert.Equal(NoteStore.DefaultColumns, NoteStore.Columns(wall, f));

        NoteStore.AddColumn(wall, "Later", files: f);
        Assert.Contains("Later", NoteStore.Columns(wall, f));
        NoteStore.SetColumnWidth(wall, 300, f);
        Assert.Equal(300, NoteStore.ColumnWidth(wall, f));

        NoteStore.SyncArchive(wall, new Dictionary<string, string>(), f);
        NoteStore.Delete(wall, "n1", f);
        Assert.Empty(NoteStore.List(wall, f));
        Assert.Contains(f.Paths, p => p.Contains(".deleted", StringComparison.OrdinalIgnoreCase));
    }

    [Fact] public void Reports_are_read_marked_read_archived_and_restored()
    {
        var f = new MemoryFileStore();
        var folder = P("reports");
        var file = Path.Combine(folder, "20261201-1000-TST-0001.md");
        f.WriteAllText(file, "---\ncard: TST-0001\ntitle: Done\nread: false\n---\n\nBody\n");
        var listed = ReportStore.List(folder, f);
        Assert.False(Assert.Single(listed).Read);

        ReportStore.SetRead(file, true, f);
        Assert.Contains("read: true", f.ReadAllText(file));

        Assert.Equal(1, ReportArchive.Archive(folder, "Story", ReportStore.List(folder, f), f));
        Assert.Empty(ReportStore.List(folder, f));
        Assert.Single(ReportArchive.List(folder, f));
        Assert.Equal(1, ReportArchive.Restore(folder, ReportArchive.List(folder, f), f));
        Assert.Single(ReportStore.List(folder, f));
        Assert.False(f.DirectoryExists(Path.Combine(folder, "archive", "Story"))); // the emptied story folder goes
    }

    [Fact] public void QA_notes_are_added_under_their_heading()
    {
        var f = new MemoryFileStore();
        var file = P("card.md");
        f.WriteAllText(file, "# TST-0001: A\n\n- **Status:** QA\n\n## Description\n\nSomething.\n");
        QaNotes.Add(file, "It fails on Tuesdays.", new DateTime(2026, 12, 1, 9, 30, 0), f);
        var text = f.ReadAllText(file);
        Assert.Contains(QaNotes.Heading, text);
        Assert.Contains("It fails on Tuesdays.", text);
    }

    [Fact] public void A_plan_is_edited_in_place_and_cards_are_made_from_it()
    {
        var f = new MemoryFileStore();
        var plan = P("design", "plan.md");
        f.WriteAllText(plan, "---\nstatus: draft\n---\n# Plan\n\n## Goals\n\nOne.\n\n## Questions\n\n### Which?\n\n- A\n- B\n");
        Assert.True(PlanStore.SetProperty(plan, "status", "agreed", f));
        Assert.False(PlanStore.SetProperty(plan, "status", "agreed", f)); // already so: nothing written
        Assert.True(PlanStore.SetSection(plan, "Goals", "Two.", f));
        Assert.True(PlanStore.Answer(plan, "Which?", "A", "Philip", new DateTime(2026, 12, 1), f));
        var doc = PlanDoc.Load(plan, f);
        Assert.Equal("agreed", doc.Status);
        Assert.Contains("Two.", f.ReadAllText(plan));
        Assert.Single(PlanStore.List(P("design"), f));
    }

    [Fact] public void Small_per_project_files_are_written_and_read_back()
    {
        var f = new MemoryFileStore();
        var instance = P("instance");

        ArchivedBoards.Save("p", ["Old", "Another"], instance, f);
        Assert.Equal(["Another", "Old"], ArchivedBoards.Load("p", instance, f));
        ArchivedBoards.Save("p", [], instance, f); // none deletes the file
        Assert.Empty(ArchivedBoards.Load("p", instance, f));

        ColumnWidths.Save("p", new Dictionary<string, double> { ["b/c1"] = 400 }, instance, f);
        Assert.Equal(400, ColumnWidths.Load("p", instance, f)["b/c1"]);

        BoardViews.Save("p", new BoardViews.View(true, ["Main"]), instance, f);
        Assert.True(BoardViews.Load("p", instance, f).All);

        DefaultBoard.Save("p", "Inbox", instance, f);
        Assert.Equal("Inbox", DefaultBoard.Load("p", instance, f));
        DefaultBoard.Save("p", null, instance, f);
        Assert.Null(DefaultBoard.Load("p", instance, f));

        ShownBoards.Save("p", ["A", "B"], instance, f);
        Assert.Equal(["A", "B"], ShownBoards.Load("p", instance, f));
        BoardOrder.Save("p", ["B", "A"], instance, f);
        Assert.Equal(["B", "A"], BoardOrder.Load("p", instance, f));
        BoardRowHeights.Save("p", new Dictionary<string, double> { ["A"] = 250 }, instance, f);
        Assert.Equal(250, BoardRowHeights.Load("p", instance, f)["A"]);
        Assert.Empty(Directory.Exists(instance) ? Directory.GetFiles(instance, "*", SearchOption.AllDirectories) : []);
    }

    [Fact] public void The_mistake_log_is_made_once_with_its_header()
    {
        var f = new MemoryFileStore();
        var path = P("mistakes", "mistake_log.md");
        Assert.Empty(MistakeLog.Read(path, f));
        MistakeLog.Ensure(path, "Proj", f);
        var made = f.ReadAllText(path);
        MistakeLog.Ensure(path, "Other", f); // there already: left as it is
        Assert.Equal(made, f.ReadAllText(path));
        Assert.Empty(MistakeLog.Read(path, f));
    }

    [Fact] public void Queues_save_through_a_temp_file_and_load_back()
    {
        var f = new MemoryFileStore();
        var file = P("queues.json");
        Assert.Empty(QueueStore.Load(file, f));
        QueueStore.Save(file, [new CardQueue { Name = "Q1" }], f);
        Assert.Equal("Q1", Assert.Single(QueueStore.Load(file, f)).Name);
        Assert.DoesNotContain(f.Paths, p => p.EndsWith(".tmp"));
    }

    [Fact] public void New_in_attention_keeps_its_state_in_the_file_it_is_given()
    {
        var f = new MemoryFileStore();
        var file = P("attention.json");
        var folder = BoardStore.CreateBoard(P("boards"), "Main", BoardStore.DefaultColumns, "TST", f);
        var first = new NewInAttention(file, files: f);
        Assert.False(f.Exists(file)); // nothing read yet
        first.Read([BoardStore.Load(folder, f)]); // the first read only learns
        Assert.True(f.Exists(file));
        var card = BoardStore.Create(folder, "Needs a look", files: f);
        BoardStore.Move(folder, card.Id, "c3", files: f); // For Human Attention
        first.Read([BoardStore.Load(folder, f)]);
        Assert.Equal(1, first.Count);
        Assert.Equal(1, new NewInAttention(file, files: f).Count); // kept in the file it was given
    }

    [Fact] public void Flows_the_starters_are_written_once_and_a_deleted_one_stays_deleted()
    {
        var f = new MemoryFileStore();
        var folder = P("flows");
        var first = FlowStore.List(folder, f);
        Assert.NotEmpty(first);
        foreach (var path in f.Files(folder, "*.md")) f.Delete(path);
        Assert.Empty(FlowStore.List(folder, f));
    }

    [Fact] public void Doc_links_resolve_against_the_store()
    {
        var f = new MemoryFileStore();
        var docs = P("docs");
        f.WriteAllText(Path.Combine(docs, "a.md"), "# A");
        f.WriteAllText(Path.Combine(docs, "img", "pic.png"), "x");
        var list = ReadViews.DocList(docs, f);
        Assert.Contains("a.md", list);
        Assert.IsType<DocLink.Doc>(DocLinks.Resolve("a.md", null, list, docs, f));
        Assert.IsType<DocLink.External>(DocLinks.Resolve("img/pic.png", null, list, docs, f));
        Assert.IsType<DocLink.Missing>(DocLinks.Resolve("nope.md", null, list, docs, f));
    }

    [Fact] public void The_context_lists_find_claude_files_through_the_store()
    {
        var f = new MemoryFileStore();
        var home = P("home");
        var repo = P("repo", "sub");
        f.WriteAllText(Path.Combine(home, ".claude", "CLAUDE.md"), "one\ntwo");
        f.WriteAllText(Path.Combine(P("repo"), "CLAUDE.md"), "x");
        var found = DefaultContext.ClaudeFiles(repo, home, f);
        Assert.Equal(2, found.Count);
        Assert.Equal(P("repo", "CLAUDE.md"), found[1], ignoreCase: true);
    }

    [Fact] public void A_picture_is_copied_in_under_a_free_name()
    {
        var f = new MemoryFileStore();
        var src = P("shots", "pic.png");
        f.WriteAllText(src, "png");
        Assert.Equal("images/pic.png", Pictures.Add(P("board"), src, f));
        Assert.Equal("images/pic-2.png", Pictures.Add(P("board"), src, f));
        Assert.Equal(["images/pic.png"], Pictures.InDescription(P("board"), "![x](images/pic.png) ![y](images/none.png)", f)
            .Select(p => "images/" + Path.GetFileName(p)));
    }

    [Fact] public void A_projects_readme_is_found_without_regard_to_case()
    {
        var f = new MemoryFileStore();
        var docs = P("docs");
        f.WriteAllText(Path.Combine(docs, "index.md"), "hi");
        var project = new ProjectConfig { Docs = docs };
        Assert.Equal(Path.Combine(docs, "index.md"), ProjectHome.Readme(project, f), ignoreCase: true);
        f.WriteAllText(Path.Combine(docs, "ReadMe.md"), "hi");
        Assert.EndsWith("ReadMe.md", ProjectHome.Readme(project, f));
    }
}
