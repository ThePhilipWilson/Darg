using Darg.Core;

namespace Darg.Core.Tests;

/// <summary>WOR-0140: the cards on a project's boards, read for the API's cards and card commands.</summary>
public sealed class CardIndexTests : IDisposable
{
    readonly string _root = Path.Combine(Path.GetTempPath(), "darg-cardindex-" + Guid.NewGuid().ToString("N")[..8]);
    readonly string _boards;

    public CardIndexTests() => _boards = Directory.CreateDirectory(Path.Combine(_root, "tasks")).FullName;
    public void Dispose() { try { Directory.Delete(_root, true); } catch (IOException) { } }

    /// <summary>WOR-0304: one card read again from its own file, placed by its Status as a full read places it (moved
    /// there by its Status line alone, as on a board in a synced .darg), and null once the file is gone.</summary>
    [Fact]
    public void Recheck_reads_one_card_from_its_file_as_a_full_read_would()
    {
        var main = BoardStore.CreateBoard(DiskFileStore.Instance, _boards, "Main", ["To Do", "QA Ready", BoardStore.AttentionName, "Done"], "T");
        BoardStore.Create(DiskFileStore.Instance, main, "the header");
        var columns = BoardStore.Load(DiskFileStore.Instance, main).Columns;
        var had = CardIndex.Read(DiskFileStore.Instance, _boards).Single();
        Assert.Equal("Backlog", had.Column);
        foreach (var (status, column, qa, attention, done) in new[]
        {
            ("QA Ready", "QA Ready", true, false, false), (BoardStore.AttentionName, BoardStore.AttentionName, false, true, false),
            ("Done", "Done", false, false, true), ("Completed", "Completed", false, false, true), ("To Do", "To Do", false, false, false),
            ("Nowhere", "Unsorted", false, false, false),
        })
        {
            File.WriteAllText(had.File, System.Text.RegularExpressions.Regex.Replace(File.ReadAllText(had.File), @"^- \*\*Status:\*\*.*$",
                $"- **Status:** {status}", System.Text.RegularExpressions.RegexOptions.Multiline));
            var now = CardIndex.Recheck(DiskFileStore.Instance, had, columns)!;
            var full = CardIndex.Read(DiskFileStore.Instance, _boards).Single();
            Assert.Equal((column, qa, attention, done), (now.Column, now.InQa, now.InAttention, now.Done));
            Assert.Equal((full.Column, full.InQa, full.InAttention, full.Done), (now.Column, now.InQa, now.InAttention, now.Done));
        }
        File.Delete(had.File);
        Assert.Null(CardIndex.Recheck(DiskFileStore.Instance, had, columns));
    }

    [Fact]
    public void Reads_every_board_and_knows_each_boards_qa_attention_and_done_lists()
    {
        var main = BoardStore.CreateBoard(DiskFileStore.Instance, _boards, "Main", ["To Do", "QA Ready", BoardStore.AttentionName, "Done"], "T");
        var story = BoardStore.CreateBoard(DiskFileStore.Instance, _boards, "Logo", ["Doing", "Review", "Shipped"], "L");
        var qa = BoardStore.Create(DiskFileStore.Instance, main, "check the header", labels: ["fettle"]);
        BoardStore.Move(DiskFileStore.Instance, main, qa.Id, BoardStore.Load(DiskFileStore.Instance, main).Columns.Single(c => c.Name == "QA Ready").Id);
        var done = BoardStore.Create(DiskFileStore.Instance, main, "all finished");
        BoardStore.Move(DiskFileStore.Instance, main, done.Id, Board.Completed);
        var review = BoardStore.Create(DiskFileStore.Instance, story, "pink or teal");
        BoardStore.Move(DiskFileStore.Instance, story, review.Id, BoardStore.Load(DiskFileStore.Instance, story).Columns.Single(c => c.Name == "Review").Id);
        var shipped = BoardStore.Create(DiskFileStore.Instance, story, "the new logo");
        BoardStore.Move(DiskFileStore.Instance, story, shipped.Id, BoardStore.Load(DiskFileStore.Instance, story).Columns.Single(c => c.Name == "Shipped").Id);
        var waiting = BoardStore.Create(DiskFileStore.Instance, main, "not yet");

        var all = CardIndex.Read(DiskFileStore.Instance, _boards);
        Assert.Equal(5, all.Count);
        Assert.Equal([review.Id, qa.Id], CardIndex.Filter(all, "qa", null, null).Select(c => c.Card.Id)); // boards in name order
        Assert.Equal([shipped.Id, done.Id], CardIndex.Filter(all, "done", null, null).Select(c => c.Card.Id));
        Assert.Equal([review.Id], CardIndex.Filter(all, "review", null, null).Select(c => c.Card.Id));
        Assert.Equal([qa.Id], CardIndex.Filter(all, null, "FETTLE", null).Select(c => c.Card.Id));
        Assert.Equal([shipped.Id], CardIndex.Filter(all, null, null, "new logo").Select(c => c.Card.Id));
        Assert.Equal("Backlog", all.Single(c => c.Card.Id == waiting.Id).Column);
        Assert.Equal("Logo", CardIndex.Find(DiskFileStore.Instance, _boards, review.Id.ToLowerInvariant())!.Board);
        Assert.True(File.Exists(CardIndex.Find(DiskFileStore.Instance, _boards, qa.Id)!.File));
    }

    [Fact]
    public void QA_notes_are_the_section_alone_and_reports_include_the_archived_ones()
    {
        var text = "# T-1: x\n\n## Description\n\nIt.\n\n## QA notes\n\n### 2026-11-18 09:00\n\ntoo loud\n\n## How to check\n\nLook.\n";
        Assert.Equal("### 2026-11-18 09:00\n\ntoo loud", CardIndex.QaNotesOf(text));
        Assert.Equal("", CardIndex.QaNotesOf("# T-1: x\n\n## Description\n\nIt.\n"));

        var reports = Directory.CreateDirectory(Path.Combine(_root, "reports")).FullName;
        File.WriteAllText(Path.Combine(reports, "20261118-0900-T-1.md"), "---\ncard: T-1\ndate: 2026-11-18 09:00\n---\n");
        File.WriteAllText(Path.Combine(reports, "20261118-0900-T-2.md"), "---\ncard: T-2\ndate: 2026-11-18 09:00\n---\n");
        Directory.CreateDirectory(Path.Combine(reports, "archive", "Logo"));
        File.WriteAllText(Path.Combine(reports, "archive", "20261117-0900-T-1-qa.md"), "---\nstatus: qa\ncard: T-1\ndate: 2026-11-17 09:00\n---\n");
        File.WriteAllText(Path.Combine(reports, "archive", "Logo", "20261116-0900-T-1.md"), "---\ncard: t-1\ndate: 2026-11-16 09:00\n---\n");
        Assert.Equal(["20261118-0900-T-1", "20261117-0900-T-1-qa", "20261116-0900-T-1"], CardIndex.ReportsFor(DiskFileStore.Instance, reports, "T-1").Select(r => r.Id));
    }
}
