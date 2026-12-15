using Avalonia;
using Avalonia.Controls;
using Avalonia.Headless;
using Avalonia.Headless.XUnit;
using Avalonia.Input;
using Avalonia.Threading;
using Avalonia.VisualTree;
using Darg.Core;
using Darg.Desktop.ViewModels;

namespace Darg.Desktop.Tests;

/// <summary>WOR-0257: a column's right edge drags it wider or narrower, kept for that list, and its cards show more
/// (the description's first lines) or less (no labels, icon buttons) to suit.</summary>
public class ColumnWidthTests
{
    static Point Middle(Visual v, Visual top) => v.TranslatePoint(new Point(v.Bounds.Width / 2, v.Bounds.Height / 2), top)!.Value;

    static Border Grip(DargApp app, ListViewModel list) => app.Window.GetVisualDescendants().OfType<Border>()
        .Single(b => b.Classes.Contains("colgrip") && b.Tag == list);

    static Border Tile(DargApp app, string id) => app.Window.GetVisualDescendants().OfType<Border>()
        .Single(b => b.Classes.Contains("tile") && b.DataContext is CardViewModel c && c.Id == id && b.IsEffectivelyVisible);

    static void Drag(DargApp app, Visual grip, double dx)
    {
        var top = app.Window;
        var at = Middle(grip, top);
        top.MouseMove(at);
        top.MouseDown(at, MouseButton.Left);
        top.MouseMove(at + new Point(dx / 2, 0));
        top.MouseMove(at + new Point(dx, 0));
        top.MouseUp(at + new Point(dx, 0), MouseButton.Left);
        Dispatcher.UIThread.RunJobs();
    }

    [AvaloniaFact]
    public async Task A_dragged_column_keeps_its_width_and_its_cards_show_more_or_less()
    {
        using var app = DargApp.Make();
        var made = BoardStore.Create(DiskFileStore.Instance, app.BoardFolder, "Resize the board's columns", "Philip wants **wide** columns to show this line.",
            labels: ["ui"]);
        BoardStore.Move(DiskFileStore.Instance, app.BoardFolder, made.Id, app.ColumnId("To Do"));
        app.Card("a card in another column", "In Progress");
        await app.Start();
        await app.Api("show", new { project = "proj", section = "Board" });
        await DargApp.Settle(300);

        var board = app.Board;
        ListViewModel Todo() => board.Lists.Single(l => l.Name == "To Do");
        var other = board.Lists.Single(l => l.Name == "In Progress");
        CardViewModel Card() => (CardViewModel)Tile(app, made.Id).DataContext!;
        TextBlock Excerpt() => Tile(app, made.Id).GetVisualDescendants().OfType<TextBlock>().Single(t => t.Text == "Philip wants wide columns to show this line.");
        ItemsControl Labels() => Tile(app, made.Id).GetVisualDescendants().OfType<ItemsControl>().Single(i => i.ItemsSource is IReadOnlyList<string> { Count: 1 } l && l[0] == "ui");
        Button WorkOn() => Tile(app, made.Id).GetVisualDescendants().OfType<Button>().Single(b => b.Command == Card().WorkOnCommand);

        Assert.Equal(ColumnWidths.Default, Todo().Width);
        Assert.Equal(TileDetail.Normal, Card().Detail);
        Assert.False(Excerpt().IsEffectivelyVisible);
        Assert.True(Labels().IsEffectivelyVisible);
        Assert.Equal("▶ Work on", WorkOn().Content);

        // wider: the tile shows the description's first lines and how long it has sat there
        Drag(app, Grip(app, Todo()), 200);
        await DargApp.Settle(100);
        Assert.Equal(ColumnWidths.Default + 200, Todo().Width, 1);
        var column = Tile(app, made.Id).GetVisualAncestors().OfType<Border>().First(b => b.Classes.Contains("list") && b.DataContext is ListViewModel);
        Assert.Equal(ColumnWidths.Default + 200, column.Bounds.Width, 1);
        Assert.Equal(ColumnWidths.Default + 200, ColumnWidths.Load("proj", DiskFileStore.Instance, instanceFolder: app.Home)[Todo().Key], 1);
        Assert.Equal(TileDetail.Full, Card().Detail);
        Assert.True(Excerpt().IsEffectivelyVisible);
        Assert.Equal(ColumnWidths.Default, other.Width); // only the one dragged
        app.Shot("wide");

        // narrow as it goes: compact, no labels, Work on an icon
        Drag(app, Grip(app, Todo()), -600);
        await DargApp.Settle(100);
        Assert.Equal(ColumnWidths.Min, Todo().Width);
        Assert.Equal(TileDetail.Compact, Card().Detail);
        Assert.False(Labels().IsEffectivelyVisible);
        Assert.False(Excerpt().IsEffectivelyVisible);
        Assert.Equal("▶", WorkOn().Content);
        Assert.True(Tile(app, made.Id).Bounds.Width < ColumnWidths.CompactBelow);
        app.Shot("narrow");

        // kept when the app opens again
        await app.Reopen();
        await app.Api("show", new { project = "proj", section = "Board" });
        await DargApp.Settle(300);
        board = app.Board;
        Assert.Equal(ColumnWidths.Min, Todo().Width);
        Assert.Equal(TileDetail.Compact, Card().Detail);

        // split by state, the sub-columns set its width: no edge to drag
        board.ActiveSplit = true;
        await DargApp.Settle(100);
        Assert.False(Grip(app, Todo()).IsEffectivelyVisible);
        board.ActiveSplit = false;
        await DargApp.Settle(100);
        Assert.Equal(ColumnWidths.Min, Todo().Width);

        // a double-click on the edge puts it back (the headless pointer never counts a second click, so its command)
        Todo().ResetWidthCommand.Execute(null);
        await DargApp.Settle(100);
        Assert.Equal(ColumnWidths.Default, Todo().Width);
        Assert.False(ColumnWidths.Load("proj", DiskFileStore.Instance, instanceFolder: app.Home).ContainsKey(Todo().Key));
        Assert.Equal(TileDetail.Normal, Card().Detail);
        Assert.Equal("", app.Crashes());
    }
}
