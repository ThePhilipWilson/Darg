using Avalonia.Headless.XUnit;
using Darg.Core;

namespace Darg.Desktop.Tests;

/// <summary>MER-0003: a card's place in its column is the Rank line in its own file, not board.json's order, so a drag on the
/// board, and the phone's move-card with a before id, land where they were dropped and stay there after a reload.</summary>
public class CardRankTests
{
    static string Ids(DargApp app, string column) =>
        string.Join(" ", app.Board.Lists.Single(l => l.Name == column).Cards.Select(c => c.Id));

    /// <summary>board.json without its order: what is left must come from the cards' own files.</summary>
    static void DropOrder(DargApp app)
    {
        var path = Path.Combine(app.BoardFolder, "board.json");
        var json = System.Text.Json.Nodes.JsonNode.Parse(File.ReadAllText(path))!.AsObject();
        json.Remove("order");
        File.WriteAllText(path, json.ToJsonString());
    }

    [AvaloniaFact]
    public async Task A_card_dragged_between_two_others_shows_there_after_a_reload()
    {
        using var app = DargApp.Make();
        var a = app.Card("first", "To Do");
        var b = app.Card("second", "To Do");
        var c = app.Card("third", "To Do");
        await app.Start();
        await app.Until(() => app.Board.Passes > 0, "the board's first read");
        Assert.Equal($"{a.Id} {b.Id} {c.Id}", Ids(app, "To Do"));

        var list = app.Board.Lists.Single(l => l.Name == "To Do");
        app.Board.Drop([list.Cards.Single(x => x.Id == c.Id)], list, b.Id);
        Assert.Equal($"{a.Id} {c.Id} {b.Id}", Ids(app, "To Do"));
        Assert.NotNull(app.Read(c.Id).Rank);

        DropOrder(app);
        app.Board.Reload();
        await app.Until(() => Ids(app, "To Do") == $"{a.Id} {c.Id} {b.Id}", "the dragged card in its new place after a reload");
        Assert.Equal("", app.Crashes());
    }

    [AvaloniaFact]
    public async Task The_phones_move_before_a_card_lands_where_a_drag_does()
    {
        using var app = DargApp.Make();
        var a = app.Card("first", "To Do");
        var b = app.Card("second", "To Do");
        var c = app.Card("doing", "In Progress");
        await app.Start();
        await app.Until(() => app.Board.Passes > 0, "the board's first read");

        await app.Api("move-card", new { project = "proj", card = c.Id, column = "To Do", before = b.Id });

        DropOrder(app);
        app.Board.Reload();
        await app.Until(() => Ids(app, "To Do") == $"{a.Id} {c.Id} {b.Id}", "the phone's move between the two");
        Assert.Equal("", app.Crashes());
    }
}
