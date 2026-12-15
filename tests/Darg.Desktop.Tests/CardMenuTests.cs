using Avalonia;
using Avalonia.Controls;
using Avalonia.Headless.XUnit;
using Avalonia.LogicalTree;
using Avalonia.VisualTree;
using Darg.Core;
using Darg.Desktop.ViewModels;

namespace Darg.Desktop.Tests;

/// <summary>MER-0010: a card's right-click menu lists only its board's queues, has Move to state and Move to board as
/// submenus, and with several cards picked every entry acts on all of them.</summary>
public class CardMenuTests
{
    static CardViewModel? Tile(DargApp app, string id) =>
        app.Board.Rows.SelectMany(r => r.Lists).SelectMany(l => l.Cards).FirstOrDefault(c => c.Id == id) ?? app.Board.LaneTile(id);
    static MoveTarget Entry(CardViewModel tile, string label) => tile.MoveTargets.Single(m => m.Label == label);
    static MoveTarget Sub(CardViewModel tile, string menu, string label) => Entry(tile, menu).Items!.Single(m => m.Label == label);

    [AvaloniaFact]
    public async Task The_menu_offers_only_its_boards_queues_and_moves_through_submenus()
    {
        using var app = DargApp.Make();
        var android = BoardStore.CreateBoard(DiskFileStore.Instance, app.Boards, "Android", DargApp.Columns, "A");
        var m1 = app.Card("main queued");
        var m2 = app.Card("main free");
        var a1 = BoardStore.Create(DiskFileStore.Instance, android, "android queued", "");
        await app.Start();
        await app.Api("show", new { project = "proj", section = "Board" });
        app.Board.Tabs.Single(t => t.Name == "Main").PickCommand.Execute(null);
        await app.Api("queue-new", new { project = "proj", name = "Main Q", cards = m1.Id });
        await app.Api("queue-new", new { project = "proj", name = "Android Q", cards = a1.Id });
        await app.Until(() => app.Board.LaneTile(m1.Id) is not null && Tile(app, m2.Id) is not null, "the Main board's tiles");

        var tile = Tile(app, m2.Id)!;
        var labels = tile.MoveTargets.Select(m => m.Label).ToList();
        Assert.Contains("⏵ Add to queue Main Q", labels);
        Assert.DoesNotContain("⏵ Add to queue Android Q", labels); // a queue of the Android board's cards
        // no flat Move to entries: two submenus
        Assert.DoesNotContain(labels, l => l.StartsWith("Move to ", StringComparison.Ordinal) && l is not "Move to state" and not "Move to board");
        Assert.Null(Entry(tile, "Move to state").Command);
        var states = Entry(tile, "Move to state").Items!.Select(m => m.Label).ToList();
        Assert.Contains("Backlog", states);
        Assert.All(DargApp.Columns, col => Assert.Contains(col, states));
        Assert.Equal(["Android"], Entry(tile, "Move to board").Items!.Select(m => m.Label).ToList());

        // the real menu, right-clicked: its submenu opens with the lists in it
        await DargApp.Settle(200);
        var border = app.Window.GetVisualDescendants().OfType<Border>().First(b => b.Classes.Contains("tile") && b.DataContext == tile);
        var at = border.TranslatePoint(new Point(border.Bounds.Width / 2, 12), app.Window)!.Value;
        Avalonia.Headless.HeadlessWindowExtensions.MouseDown(app.Window, at, Avalonia.Input.MouseButton.Right);
        Avalonia.Headless.HeadlessWindowExtensions.MouseUp(app.Window, at, Avalonia.Input.MouseButton.Right);
        await DargApp.Settle();
        var menu = border.ContextMenu!;
        Assert.True(menu.IsOpen, "the card's menu is open");
        var items = menu.GetLogicalDescendants().OfType<MenuItem>().ToList();
        Assert.True(items.Any(m => (string?)m.Header == "Move to state"),
            $"source {(menu.ItemsSource as System.Collections.ICollection)?.Count.ToString() ?? "null"}, count {menu.ItemCount}, items: {string.Join(" | ", items.Select(m => m.Header?.ToString() ?? "(null)"))}");
        var state = items.Single(m => (string?)m.Header == "Move to state");
        Assert.DoesNotContain(menu.GetLogicalDescendants().OfType<MenuItem>(), m => (string?)m.Header == "⏵ Add to queue Android Q");
        state.Open();
        await DargApp.Settle();
        var inProgress = state.GetLogicalDescendants().OfType<MenuItem>().Single(m => (string?)m.Header == "In Progress");
        app.Shot("card-menu-move-to-state");
        inProgress.Command!.Execute(null);
        menu.Close();
        await app.Until(() => app.Read(m2.Id).Status == "In Progress", "the card in In Progress");
    }

    [AvaloniaFact]
    public async Task With_several_cards_picked_each_menu_entry_acts_on_all_of_them()
    {
        using var app = DargApp.Make();
        var android = BoardStore.CreateBoard(DiskFileStore.Instance, app.Boards, "Android", DargApp.Columns, "A");
        var a = app.Card("alpha");
        var b = app.Card("beta");
        var c = app.Card("gamma");
        var q1 = app.Card("check one", "QA Ready");
        var q2 = app.Card("check two", "QA Ready");
        var q3 = app.Card("check three", "QA Ready");
        var q4 = app.Card("check four", "QA Ready");
        await app.Start();
        await app.Api("show", new { project = "proj", section = "Board" });
        app.Board.Tabs.Single(t => t.Name == "Main").PickCommand.Execute(null);
        await app.Api("queue-new", new { project = "proj", name = "Q", cards = c.Id });
        await app.Until(() => new[] { a, b, q1, q2, q3, q4 }.All(x => Tile(app, x.Id) is not null), "tiles");
        var board = app.Board;
        void Pick(params Card[] cards) { foreach (var x in cards) { var t = Tile(app, x.Id)!; t.Board.Click(t, Avalonia.Input.KeyModifiers.Shift); } }

        // shift-pick two: the menu counts them, and Move to state moves both
        Pick(a, b);
        Assert.Equal("2 picked", board.PickedText);
        var labels = Tile(app, b.Id)!.MoveTargets.Select(m => m.Label).ToList();
        Assert.Contains("▶ Work on 2 with agents", labels);
        Assert.Contains("✦ Improve 2 (an agent each fills it out)", labels);
        Assert.Contains("⏵ New queue from these 2 cards", labels);
        Sub(Tile(app, b.Id)!, "Move to state", "In Progress").Command!.Execute(null);
        await app.Until(() => app.Read(a.Id).Status == "In Progress" && app.Read(b.Id).Status == "In Progress", "both picked cards in In Progress");
        Assert.Equal("Backlog", app.Read(c.Id).Status);

        // the queue entry adds both
        await app.Until(() => Tile(app, a.Id)?.IsPicked == true && Tile(app, b.Id)?.IsPicked == true, "the picks kept");
        Entry(Tile(app, a.Id)!, "⏵ Add to queue Q").Command!.Execute(null);
        Assert.Equal([c.Id, a.Id, b.Id], app.Project.Queues!.All.Single().Cards.OrderBy(x => x == c.Id ? 0 : 1).ThenBy(x => x).ToList());

        // Move to board takes both to the other board
        await app.Until(() => Tile(app, b.Id)?.IsPicked == true, "the picks kept");
        Sub(Tile(app, b.Id)!, "Move to board", "Android").Command!.Execute(null);
        await app.Until(() => BoardStore.ReadCards(DiskFileStore.Instance, android).Count(x => x.Id == a.Id || x.Id == b.Id) == 2, "both cards on Android");
        Assert.DoesNotContain(BoardStore.ReadCards(DiskFileStore.Instance, app.BoardFolder), x => x.Id == a.Id || x.Id == b.Id);
        board.ClearPicked();

        // Approve approves both picked cards in QA
        await app.Until(() => Tile(app, q1.Id) is not null && Tile(app, q2.Id) is not null, "the QA tiles");
        Pick(q1, q2);
        Entry(Tile(app, q1.Id)!, "✓ Approve 2: move to done").Command!.Execute(null);
        await app.Until(() => app.Read(q1.Id).Status == "Done" && app.Read(q2.Id).Status == "Done", "both approved");
        board.ClearPicked();

        // Send back opens the clicked card's panel, whose Send back sends the other back with the same notes
        await app.Until(() => Tile(app, q3.Id) is not null && Tile(app, q4.Id) is not null, "the QA tiles");
        Pick(q3, q4);
        Entry(Tile(app, q4.Id)!, "↩ Send 2 back with notes…").Command!.Execute(null);
        var editor = board.Editor!;
        Assert.Equal(q4.Id, editor.CardId);
        Assert.Equal([q3.Id], editor.SendBackAlso.Select(x => x.Id).ToList());
        Assert.Contains(q3.Id, editor.SendBackAlsoText);
        editor.SendBackNotes = "both still wrong";
        editor.SendBackCommand.Execute(null);
        foreach (var id in new[] { q3.Id, q4.Id })
        {
            var after = app.Read(id);
            Assert.Equal("In Progress", after.Status);
            Assert.Contains("both still wrong", File.ReadAllText(Path.Combine(app.BoardFolder, "items", after.File)));
        }
    }
}
