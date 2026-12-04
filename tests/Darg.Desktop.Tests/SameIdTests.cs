using System.Text.Json.Nodes;
using Avalonia.Headless.XUnit;
using Darg.Core;
using Darg.Desktop.ViewModels;

namespace Darg.Desktop.Tests;

/// <summary>MER-0008: two card files with one id (made by hand, by another board app, by an agent picking an id) are chipped
/// on their tiles, said once in the status line, flagged by the API, and the newer one's panel renumbers it.</summary>
public class SameIdTests
{
    static IEnumerable<CardViewModel> Tiles(BoardViewModel board, string id) =>
        board.Rows.SelectMany(r => r.Lists).SelectMany(l => l.Cards).Where(c => c.Id == id);

    [AvaloniaFact]
    public async Task A_second_card_with_one_id_is_chipped_and_the_newer_renumbers()
    {
        using var app = DargApp.Make();
        for (var i = 1; i <= 4; i++) app.Card($"filler {i}");
        var first = app.Card("the first one", "To Do");
        Assert.Equal("T-0005", first.Id);
        File.SetCreationTimeUtc(Path.Combine(app.BoardFolder, "items", first.File), DateTime.UtcNow.AddHours(-2));
        var blocked = app.Card("waits on the first");
        BoardStore.SetBlockedBy(app.BoardFolder, blocked.Id, ["T-0005"]);
        // a second T-0005, written by hand (as another board app or an agent would)
        var second = Path.Combine(app.BoardFolder, "items", "T-0005 - made by hand.md");
        File.WriteAllText(second, $"# T-0005: made by hand\n\n- **Status:** Backlog\n- **Priority:**\n- **Type:** Task\n- **Labels:**\n- **Created:** {DateTime.Now:yyyy-MM-dd}\n- **Done:**\n\n## Description\n\nT-0005 was written by hand.\n");
        await app.Start();
        await app.Until(() => Tiles(app.Board, "T-0005").Count(t => t.HasSameId) == 2, "both T-0005 tiles chipped");

        var tiles = Tiles(app.Board, "T-0005").ToList();
        Assert.Contains(tiles, t => t.Title == "the first one" && t.SameIdChips.Single().Chip == "same id as \"made by hand\"");
        Assert.Contains(tiles, t => t.Title == "made by hand" && t.SameIdChips.Single().Chip == "same id as \"the first one\"");
        Assert.Contains("T-0005 is in 2 card files", app.Board.Status);
        Assert.Single(System.Text.RegularExpressions.Regex.Matches(app.Board.Status, "T-0005 is in"));
        app.Project.Section = Section.Board;
        app.Shot("chipped");

        // the API flags both, and says which is the newer
        var cards = JsonNode.Parse(await app.Api("cards", new { project = "proj" }))!.AsArray();
        Assert.Equal(2, cards.Count(c => (string?)c!["id"] == "T-0005" && (bool?)c["duplicate"] == true));
        Assert.All(cards.Where(c => (string?)c!["id"] != "T-0005"), c => Assert.False((bool?)c!["duplicate"]));
        var one = JsonNode.Parse(await app.Api("card", new { project = "proj", id = "T-0005" }))!;
        Assert.True((bool?)one["duplicate"]);
        Assert.Single(one["sameId"]!.AsArray());

        // the older card's panel names the other and offers no Renumber
        app.Board.Open(tiles.Single(t => t.Title == "the first one"));
        Assert.True(app.Board.Editor!.HasSameId);
        Assert.False(app.Board.Editor.CanRenumber);
        Assert.Contains("\"made by hand\"", app.Board.Editor.SameIdText);

        // the newer one's renumbers it to the next free id
        app.Board.Open(tiles.Single(t => t.Title == "made by hand"));
        var editor = app.Board.Editor!;
        Assert.True(editor.CanRenumber);
        Assert.Equal("Renumber to T-0007", editor.RenumberText);
        await DargApp.Settle();
        app.Shot("panel");
        editor.RenumberCommand.Execute(null);
        await app.Until(() => Tiles(app.Board, "T-0007").Any() && !Tiles(app.Board, "T-0005").Any(t => t.HasSameId), "renumbered, chips gone");

        Assert.Null(app.Board.Editor);
        Assert.Equal("made by hand", Tiles(app.Board, "T-0007").Single().Title);
        Assert.Equal("the first one", Tiles(app.Board, "T-0005").Single().Title);
        Assert.False(File.Exists(second));
        var text = File.ReadAllText(Path.Combine(app.BoardFolder, "items", "T-0007 - made by hand.md"));
        Assert.StartsWith("# T-0007: made by hand", text);
        Assert.Contains("- **Renumbered from:** T-0005", text);
        Assert.Contains("T-0007 was written by hand.", text);
        // what pointed at T-0005 still means the older card, which keeps the id
        Assert.Equal(["T-0005"], app.Read(blocked.Id).BlockedBy);
        Assert.DoesNotContain("card files", app.Board.Status);
        Assert.Contains("T-0005 renumbered to T-0007", app.Board.Status);
        var after = JsonNode.Parse(await app.Api("cards", new { project = "proj" }))!.AsArray();
        Assert.All(after, c => Assert.False((bool?)c!["duplicate"]));
        app.Shot("renumbered");
    }

    [AvaloniaFact]
    public async Task A_card_on_another_board_with_the_same_id_names_that_board()
    {
        using var app = DargApp.Make();
        var mine = app.Card("on main");
        var other = BoardStore.CreateBoard(app.Boards, "Story two", ["To Do", "Done"], "S");
        Directory.CreateDirectory(Path.Combine(other, "items"));
        File.WriteAllText(Path.Combine(other, "items", $"{mine.Id} - picked by an agent.md"),
            $"# {mine.Id}: picked by an agent\n\n- **Status:** To Do\n- **Type:** Task\n\n## Description\n\nNo Created line.\n");
        await app.Start();
        await app.Until(() => Tiles(app.Board, mine.Id).Any(t => t.HasSameId), "the main board's tile chipped");
        Assert.Equal("same id as \"picked by an agent\" on Story two", Tiles(app.Board, mine.Id).Single().SameIdChips.Single().Chip);
        Assert.Contains($"{mine.Id} is in 2 card files", app.Board.Status);
        // the other card has no Created line, so it counts as the newer: this one's panel offers nothing
        app.Board.Open(Tiles(app.Board, mine.Id).Single());
        Assert.False(app.Board.Editor!.CanRenumber);
    }

    [AvaloniaFact]
    public async Task The_notice_lines_Fix_renumbers_every_newer_card_and_the_line_clears()
    {
        // WOR-0274: a story board whose cards took ids the main board already had (as on the real boards before MER-0001),
        // its cards waiting on each other, and a hand-made copy on the main board too
        using var app = DargApp.Make();
        var a = app.Card("main a");
        var b = app.Card("main b");
        var waitsOnMain = app.Card("waits on main a");
        BoardStore.SetBlockedBy(app.BoardFolder, waitsOnMain.Id, [a.Id]);
        var story = BoardStore.CreateBoard(app.Boards, "Story", ["To Do", "Done"], "T");
        string Write(string folder, string id, string title, string created, string extra = "")
        {
            var file = Path.Combine(folder, "items", $"{id} - {title}.md");
            Directory.CreateDirectory(Path.GetDirectoryName(file)!);
            File.WriteAllText(file, $"# {id}: {title}\n\n- **Status:** To Do\n- **Type:** Task\n- **Created:** {created}\n{extra}- **Done:**\n\n## Description\n\n");
            return file;
        }
        var tomorrow = DateTime.Now.AddDays(1).ToString("yyyy-MM-dd");
        Write(story, a.Id, "story a", tomorrow);
        Write(story, "T-0009", "story c", tomorrow, $"- **Blocked by:** {a.Id}\n");
        Write(app.BoardFolder, b.Id, "copy of b", tomorrow);
        await app.Start();
        await app.Until(() => app.Board.ShowsFixSameIds, "the duplicate ids said, with Fix");
        Assert.Contains($"{a.Id} is in 2 card files", app.Board.Status);
        Assert.Contains($"{b.Id} is in 2 card files", app.Board.Status);
        Assert.Contains("Fix gives each newer one the next free id", app.Board.Status);
        app.Project.Section = Section.Board;
        await DargApp.Settle();
        app.Shot("fix-offered");

        app.Board.FixSameIdsCommand.Execute(null);
        await app.Until(() => !app.Board.ShowsFixSameIds && !Tiles(app.Board, a.Id).Any(t => t.HasSameId) && !Tiles(app.Board, b.Id).Any(t => t.HasSameId),
            "renumbered, the line and chips gone");

        Assert.Contains("Renumbered:", app.Board.Status);
        Assert.DoesNotContain("card files", app.Board.Status);
        var all = CardIndex.Read(app.Boards);
        Assert.Empty(CardIndex.Duplicates(all));
        var storyA = all.Single(c => c.Card.Title == "story a");
        var copyB = all.Single(c => c.Card.Title == "copy of b");
        Assert.Equal(("T-0010", "T-0011"), (storyA.Card.Id, copyB.Card.Id));
        Assert.Equal(a.Id, all.Single(c => c.Card.Title == "main a").Card.Id);
        Assert.Equal(b.Id, all.Single(c => c.Card.Title == "main b").Card.Id);
        // the story board's card waited on its own board's card, which now has the new id; the main board's still waits on main a
        Assert.Equal(["T-0010"], all.Single(c => c.Card.Title == "story c").Card.BlockedBy);
        Assert.Equal([a.Id], app.Read(waitsOnMain.Id).BlockedBy);
        app.Shot("fixed");
    }
}
