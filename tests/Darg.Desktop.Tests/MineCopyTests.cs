using Avalonia.Headless.XUnit;
using Darg.Core;
using Darg.Desktop.ViewModels;

namespace Darg.Desktop.Tests;

/// <summary>AUT-0002: a sync conflict's <c>.mine</c> copy beside a card (this machine's version, the card file holding the
/// other machine's) never shows as a second tile. Without the skip it read as the card in two files: a second tile in
/// the copy's column and the board's "is in 2 card files" notice.</summary>
public class MineCopyTests
{
    static void MineCopyOf(DargApp app, Card card, string status)
    {
        var file = Path.Combine(app.BoardFolder, "items", card.File);
        var text = File.ReadAllText(file);
        File.WriteAllText(MineCopy.For(file), System.Text.RegularExpressions.Regex.Replace(text, @"\*\*Status:\*\* .*", $"**Status:** {status}"));
    }

    static List<string> TilesOf(DargApp app, string id) =>
        app.Board.Lists.SelectMany(l => l.Cards.Where(c => c.Id == id).Select(_ => l.Name)).ToList();

    [AvaloniaFact]
    public async Task A_card_with_a_mine_copy_shows_one_tile_where_its_file_says()
    {
        using var app = DargApp.Make();
        var card = app.Card("keep both sides", "In Progress");
        var other = app.Card("one changed later", "To Do");
        MineCopyOf(app, card, "Done");
        await app.Start();
        app.Project.Section = Section.Board;

        Assert.Equal(["In Progress"], TilesOf(app, card.Id));
        Assert.DoesNotContain("2 card files", app.Board.Status);

        // a copy landing while the board shows (a pull's conflict), read by the board's own reload
        MineCopyOf(app, other, "In Progress");
        app.Board.Reload();
        await DargApp.Settle(500);
        Assert.Equal(["To Do"], TilesOf(app, other.Id));
        Assert.Equal(["In Progress"], TilesOf(app, card.Id));
        Assert.DoesNotContain("2 card files", app.Board.Status);
        Assert.False(app.Board.ShowsNotice);
        app.Shot("one-tile");
        Assert.Equal("", app.Crashes());
    }
}
