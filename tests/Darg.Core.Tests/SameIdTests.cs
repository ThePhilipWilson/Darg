using Darg.Core;

namespace Darg.Core.Tests;

/// <summary>MER-0008: card ids two card files claim across a project's boards, which of them is the newer, and renumbering
/// that one file alone.</summary>
public sealed class SameIdTests : IDisposable
{
    readonly string _dir = Directory.CreateTempSubdirectory("darg-sameid-").FullName;
    readonly string _boards;

    public SameIdTests() => _boards = Path.Combine(_dir, "tasks");

    public void Dispose()
    {
        try { Directory.Delete(_dir, true); }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException) { }
    }

    static string CardText(string id, string title, string? created, string body = "") =>
        $"# {id}: {title}\n\n- **Status:** Backlog\n- **Type:** Task\n{(created is null ? "" : $"- **Created:** {created}\n")}- **Done:**\n\n## Description\n\n{body}\n";

    string Put(string board, string id, string title, string? created, string body = "")
    {
        var folder = Path.Combine(_boards, board);
        if (!File.Exists(Path.Combine(folder, "board.json"))) BoardStore.CreateBoard(DiskFileStore.Instance, _boards, board, ["To Do", "Done"], "T");
        var file = Path.Combine(folder, "items", $"{id} - {title}.md");
        Directory.CreateDirectory(Path.GetDirectoryName(file)!);
        File.WriteAllText(file, CardText(id, title, created, body));
        return file;
    }

    [Fact]
    public void Duplicates_across_boards_are_found_and_ordered_by_created_then_file_time()
    {
        Put("Main", "T-0001", "alone", "2026-11-01");
        var older = Put("Main", "T-0002", "older", "2026-11-01");
        var newer = Put("Story", "T-0002", "newer", "2026-11-20");
        var a = Put("Main", "T-0003", "made first", "2026-11-05");
        var b = Put("Main", "T-0003", "made second", "2026-11-05");
        var noDate = Put("Story", "T-0004", "no created line", null);
        var dated = Put("Main", "T-0004", "dated", "2026-12-01");
        var times = new Dictionary<string, DateTime>(StringComparer.OrdinalIgnoreCase)
        {
            [a] = new(2026, 11, 5, 9, 0, 0), [b] = new(2026, 11, 5, 10, 0, 0),
        };

        var found = CardIndex.Duplicates(DiskFileStore.Instance, CardIndex.Read(DiskFileStore.Instance, _boards), f => times.GetValueOrDefault(Path.GetFullPath(f), DateTime.MinValue));

        Assert.Equal(["T-0002", "T-0003", "T-0004"], found.Select(d => d.Id));
        Assert.Equal(newer, found[0].Newest.File);
        Assert.True(found[0].IsNewest(newer));
        Assert.False(found[0].IsNewest(older));
        Assert.Equal("older", found[0].Others(newer).Single().Card.Title);
        Assert.Equal(b, found[1].Newest.File); // same Created: the file made later
        Assert.Equal(noDate, found[2].Newest.File); // no Created line counts as the newer
        Assert.Equal("dated", found[2].Cards[0].Card.Title);
        Assert.Equal("same id as \"older\" on Main", SameId.Chip(found[0].Cards[0], "Story"));
        Assert.Equal("same id as \"older\"", SameId.Chip(found[0].Cards[0], "Main"));
        var text = SameId.Text(found)!;
        Assert.Contains("T-0002 is in 2 card files: \"older\" (Main) and \"newer\" (Story).", text);
        Assert.Contains("Renumber each newer one", text);
        Assert.Null(SameId.Text([]));
    }

    [Fact]
    public void ApplyOne_renumbers_only_that_file_and_leaves_mentions_elsewhere()
    {
        var older = Put("Main", "T-0002", "older", "2026-11-01");
        var newer = Put("Story", "T-0002", "newer", "2026-11-20", "Mentions T-0002 and T-00021.");
        var waiting = Put("Main", "T-0003", "waits", "2026-11-02");
        BoardStore.SetBlockedBy(DiskFileStore.Instance, Path.Combine(_boards, "Main"), "T-0003", ["T-0002"]);

        var to = CardRenumber.NextFree(DiskFileStore.Instance, newer, "T-0002");
        Assert.Equal("T-0004", to);
        var done = CardRenumber.ApplyOne(Darg.Core.Platform.Adapters.DiskFileStore.Instance, newer, to, new DateTime(2026, 12, 2));

        Assert.Equal(("T-0002", "T-0004"), (done.From, done.To));
        Assert.False(File.Exists(newer));
        var moved = Path.Combine(_boards, "Story", "items", "T-0004 - newer.md");
        Assert.Equal(moved, done.File);
        var text = File.ReadAllText(moved);
        Assert.StartsWith("# T-0004: newer", text);
        Assert.Contains("- **Renumbered from:** T-0002 (2026-12-02)", text);
        Assert.Contains("Mentions T-0004 and T-00021.", text);
        Assert.Contains("# T-0002: older", File.ReadAllText(older));
        Assert.Contains("T-0002", File.ReadAllText(waiting));
        Assert.Equal("T-0002", CardRenumber.OldIdOf("T-0004"));
        Assert.Empty(CardIndex.Duplicates(DiskFileStore.Instance, CardIndex.Read(DiskFileStore.Instance, _boards)));
        Assert.Throws<ArgumentException>(() => CardRenumber.ApplyOne(Darg.Core.Platform.Adapters.DiskFileStore.Instance, older, "T-0004"));
    }

    [Fact]
    public void ApplyOne_names_a_file_whose_name_does_not_start_with_its_id()
    {
        Put("Main", "T-0001", "real", "2026-11-01");
        var odd = Path.Combine(_boards, "Main", "items", "copy of the card.md");
        File.WriteAllText(odd, CardText("T-0001", "copy", "2026-11-03"));
        var done = CardRenumber.ApplyOne(Darg.Core.Platform.Adapters.DiskFileStore.Instance, odd, "T-0009");
        Assert.Equal(Path.Combine(_boards, "Main", "items", "T-0009 - copy.md"), done.File);
        Assert.False(File.Exists(odd));
    }
}
