using Darg.Core.Platform.Adapters;
using Darg.Core;

namespace Darg.Core.Tests;

/// <summary>AUT-0002: a sync conflict's <c>.mine</c> copy beside a file never reads as a second thing.</summary>
public sealed class MineCopyTests : IDisposable
{
    readonly string _dir = Directory.CreateTempSubdirectory("darg-mine-").FullName;

    /// <summary>Copy a file to its conflict copy, as the sync round leaves it (this machine's version beside the other's).</summary>
    static string Mine(string file, Func<string, string>? change = null)
    {
        var mine = MineCopy.For(file);
        var text = File.ReadAllText(file);
        File.WriteAllText(mine, change is null ? text + "\nthis machine's edit\n" : change(text));
        return mine;
    }

    [Theory]
    [InlineData("WOR-0201 - Title.mine.md", true)]
    [InlineData("wall.mine.json", true)]
    [InlineData("C:/x/.darg/tasks/Main/items/WOR-0201 - Title.MINE.md", true)]
    [InlineData("agent.mine.json", true)]
    [InlineData("notes.mine", true)]
    [InlineData("WOR-0201 - Title.mine.2.md", true)]
    [InlineData("board.mine.12.json", true)]
    [InlineData("shown-boards.mine.3", true)]
    [InlineData("WOR-0204 - Version 1.2.md", false)]
    [InlineData("WOR-0201 - Title.md", false)]
    [InlineData("WOR-0202 - Mine.md", false)]
    [InlineData("WOR-0203 - Determine it.md", false)]
    [InlineData("mine.md", false)]
    [InlineData("wall.json", false)]
    public void Tells_a_conflict_copy_from_a_file(string name, bool mine) => Assert.Equal(mine, MineCopy.Is(name));

    [Fact]
    public void Its_name_is_the_files_with_mine_before_the_extension()
    {
        Assert.Equal(Path.Combine("items", "WOR-0201 - Title.mine.md"), MineCopy.For(Path.Combine("items", "WOR-0201 - Title.md")));
        Assert.Equal("wall.mine.json", MineCopy.For("wall.json"));
        Assert.True(MineCopy.Is(MineCopy.For("x.html")));
    }

    [Fact]
    public void A_board_lists_one_card_and_the_next_id_ignores_the_copy()
    {
        var board = BoardStore.CreateBoard(DiskFileStore.Instance, Path.Combine(_dir, "tasks"), "Main", prefix: "WOR");
        var card = BoardStore.Create(DiskFileStore.Instance, board, "Keep both sides");
        Mine(Path.Combine(board, "items", card.File));
        // a copy naming a later id (as one made on the other machine would) mustn't push the next id on either
        File.WriteAllText(Path.Combine(board, "items", "WOR-0009 - Elsewhere.mine.md"), "# WOR-0009: Elsewhere\n\n- **Status:** Backlog\n");

        Assert.Equal([card.Id], BoardStore.ReadCards(DiskFileStore.Instance, board).Select(c => c.Id));
        Assert.Equal([card.Id], BoardStore.Load(DiskFileStore.Instance, board).Lists.SelectMany(l => l.Value).Select(c => c.Id));
        Assert.Equal([card.Id], CardIndex.Read(DiskFileStore.Instance, Path.Combine(_dir, "tasks")).Select(c => c.Card.Id));
        Assert.Equal("WOR-0002", BoardStore.Create(DiskFileStore.Instance, board, "The next one").Id);
    }

    [Theory]
    [InlineData("Rename wall.mine")]
    [InlineData("Rename wall.mine.2")]
    [InlineData("Gold.MINE.2023")]
    public void A_card_titled_mine_keeps_a_file_every_reader_reads(string title)
    {
        var board = BoardStore.CreateBoard(DiskFileStore.Instance, Path.Combine(_dir, "tasks"), "Main", prefix: "WOR");
        var card = BoardStore.Create(DiskFileStore.Instance, board, title);
        Assert.False(MineCopy.Is(card.File));
        Assert.Equal([card.Id], BoardStore.ReadCards(DiskFileStore.Instance, board).Select(c => c.Id));
        Assert.Equal(title, card.Title);
    }

    [Fact]
    public void The_wall_lists_one_note_and_a_tickets_status_comes_from_the_card()
    {
        var notes = Path.Combine(_dir, "notes");
        var n = NoteStore.Save(notes, new Note("n1", "Fettle should blink", "Loose", "yellow", [], "", ""), Darg.Core.Platform.Adapters.DiskFileStore.Instance);
        Mine(Path.Combine(notes, n.Id + ".md"));
        Assert.Equal(["n1"], NoteStore.List(notes, Darg.Core.Platform.Adapters.DiskFileStore.Instance).Select(x => x.Id));
        Assert.Equal(["n1"], NoteStore.ReadWall(notes, null, Darg.Core.Platform.Adapters.DiskFileStore.Instance).Notes.Select(x => x.Id));

        var tasks = Path.Combine(_dir, "tasks");
        var board = BoardStore.CreateBoard(DiskFileStore.Instance, tasks, "Main", prefix: "WOR");
        var card = BoardStore.Create(DiskFileStore.Instance, board, "Blink");
        // this machine's copy says Completed; the card itself (the other machine's) is still in the backlog
        Mine(Path.Combine(board, "items", card.File), t => t.Replace("- **Status:** Backlog", "- **Status:** Completed"));
        Assert.Equal("Backlog", NoteStore.TicketStatuses(tasks, Darg.Core.Platform.Adapters.DiskFileStore.Instance, [card.Id])[card.Id]);
    }

    [Fact]
    public void Reports_list_one_report_and_a_cards_reports_one_too()
    {
        var reports = Path.Combine(_dir, "reports");
        Directory.CreateDirectory(reports);
        var file = Path.Combine(reports, "20261201-0433-WOR-0201.md");
        File.WriteAllText(file, "---\ncard: WOR-0201\ntitle: Keep both sides\ndate: 2026-12-01 04:33\nread: false\n---\n\n## Done\n\nIt.\n");
        Mine(file, t => t.Replace("read: false", "read: true"));
        Assert.Equal([file], ReportStore.List(reports, DiskFileStore.Instance).Select(r => r.File));
        Assert.Single(CardIndex.ReportsFor(DiskFileStore.Instance, reports, "WOR-0201"));

        var story = Path.Combine(ReportArchive.Folder(reports), "Sync");
        Directory.CreateDirectory(story);
        var archived = Path.Combine(story, "20261130-0900-WOR-0200.md");
        File.WriteAllText(archived, "---\ncard: WOR-0200\ntitle: Before\ndate: 2026-11-30 09:00\nread: true\n---\n");
        Mine(archived);
        Assert.Single(ReportArchive.List(reports, DiskFileStore.Instance));
        Assert.Single(CardIndex.ReportsFor(DiskFileStore.Instance, reports, "WOR-0200"));
    }

    [Fact]
    public void Flows_list_one_flow()
    {
        var shared = Path.Combine(_dir, "flows");
        var own = Path.Combine(_dir, "own-flows");
        Directory.CreateDirectory(own); // the shared folder is left to be made, with its starters, as it's first read
        File.WriteAllText(Path.Combine(own, "build.md"), "# Build\n## Builder\nBuild it");
        Mine(Path.Combine(own, "build.md"), t => t.Replace("# Build", "# Build mine"));
        var flows = FlowStore.ForProject("p", Darg.Core.Platform.Adapters.DiskFileStore.Instance, shared, own);
        Assert.Single(flows, f => f.Project == "p");
        Assert.Single(flows, f => f.Name.StartsWith("Build", StringComparison.Ordinal));
        Assert.DoesNotContain(flows, f => f.Name.Contains("mine", StringComparison.OrdinalIgnoreCase));
        // a shared flow's copy too (the starters are written there as it's first read)
        Mine(Path.Combine(shared, FlowStore.Starters[0].File));
        Assert.Equal(FlowStore.Starters.Count, FlowStore.List(Darg.Core.Platform.Adapters.DiskFileStore.Instance, shared).Count);
    }

    [Fact]
    public void Artifacts_list_one_page()
    {
        var page = Path.Combine(ArtifactStore.AgentFolder("alpha", "a1", _dir, DiskFileStore.Instance), "review.html");
        File.WriteAllText(page, "<title>Review</title>");
        Mine(page);
        var review = Path.Combine(ArtifactStore.AgentFolder("alpha", "a1", _dir, DiskFileStore.Instance), "art" + ArtifactStore.ReviewSuffix);
        File.WriteAllText(review, "{\"title\":\"Art\",\"rows\":[]}");
        Mine(review);
        Assert.Equal(["review.html", "art" + ArtifactStore.ReviewSuffix], ArtifactStore.List("alpha", _dir, DiskFileStore.Instance).Select(a => Path.GetFileName(a.Path)).Order().Reverse());
        Assert.False(ArtifactStore.IsArtifact(MineCopy.For(page)));
    }

    [Fact]
    public void Saved_agents_and_the_mistake_log_read_only_their_own_files()
    {
        var agents = Path.Combine(_dir, "agents");
        AgentStore.Save(agents, new AgentRecord { Id = "a1", Name = "Worker" });
        AgentStore.Flush();
        var record = AgentStore.PathOf(agents, "a1");
        Mine(record, t => t.Replace("Worker", "Other"));
        Assert.Equal(["Worker"], AgentStore.List(agents).Select(r => r.Name));
        Assert.False(AgentStore.IsRecordChange(agents, MineCopy.For(record)));

        var log = Path.Combine(_dir, "mistakes", MistakeLog.FileName);
        Directory.CreateDirectory(Path.GetDirectoryName(log)!);
        File.WriteAllText(log, "# Log\n\n## Entries\n\n### 2026-12-01: One\n\n- **Caught by:** user\n");
        Mine(log, t => t + "\n### 2026-12-01: Two\n\n- **Caught by:** self\n");
        Assert.Equal(["One"], MistakeLog.Read(log, DiskFileStore.Instance).Select(m => m.Title));
    }

    public void Dispose()
    {
        try { Directory.Delete(_dir, true); } catch (Exception e) when (e is IOException or UnauthorizedAccessException) { }
    }
}
