using Avalonia;
using Avalonia.Controls;
using Avalonia.Headless.XUnit;
using Avalonia.Interactivity;
using Avalonia.VisualTree;
using Darg.Core;
using Darg.Desktop.ViewModels;
using Darg.Desktop.Views;

namespace Darg.Desktop.Tests;

/// <summary>WOR-0269: the board's label chips stay on one row, ending in "… see n more" when they don't all fit, which
/// opens the bar out to every chip; a chip picked from the ones it showed filters the board as before.</summary>
public class LabelRowTests
{
    static ChipRow Row(DargApp app) => app.Window.GetVisualDescendants().OfType<ChipRow>().Single();
    static List<Button> ChipsOnRow(DargApp app) => app.Window.GetVisualDescendants().OfType<Button>()
        .Where(b => b.DataContext is LabelChip && b.IsEffectivelyVisible && b.IsHitTestVisible
                    && b.TranslatePoint(default, app.Window) is { X: >= 0 }).ToList();
    static List<string> Shown(DargApp app) => app.Board.Rows.SelectMany(r => r.Lists).SelectMany(l => l.Cards).Select(c => c.Title).ToList();

    [AvaloniaFact]
    public async Task Few_labels_show_no_control()
    {
        using var app = DargApp.Make();
        BoardStore.Create(DiskFileStore.Instance, app.BoardFolder, "Red card", labels: ["red"]);
        BoardStore.Create(DiskFileStore.Instance, app.BoardFolder, "Blue card", labels: ["blue"]);
        await app.Start();
        await app.Api("show", new { project = "proj", section = "Board" });
        app.Window.Width = 1200;
        await DargApp.Settle();

        Assert.Equal(2, app.Board.Labels.Count);
        var row = Row(app);
        Assert.False(row.More.IsVisible);
        Assert.Empty(row.ChipsPanel!.Hidden);
        Assert.Equal(2, ChipsOnRow(app).Count);
    }

    [AvaloniaFact]
    public async Task Many_labels_stay_on_one_row_and_see_more_shows_the_rest()
    {
        using var app = DargApp.Make();
        var labels = Enumerable.Range(1, 40).Select(i => $"a fairly long label {i:00}").ToList();
        foreach (var l in labels) BoardStore.Create(DiskFileStore.Instance, app.BoardFolder, "Card with " + l, labels: [l]);
        await app.Start();
        await app.Api("show", new { project = "proj", section = "Board" });
        app.Window.Width = 1200;
        await DargApp.Settle();
        Assert.Equal(40, app.Board.Labels.Count);

        // one row: every chip there sits at the same height, and the row ends in the control
        var row = Row(app);
        var onRow = ChipsOnRow(app);
        Assert.True(row.More.IsVisible, "the see more control shows");
        Assert.NotEmpty(row.ChipsPanel!.Hidden);
        Assert.InRange(onRow.Count, 1, 39);
        Assert.Equal(40, onRow.Count + row.ChipsPanel.Hidden.Count);
        Assert.Single(onRow.Select(b => b.TranslatePoint(default, app.Window)!.Value.Y).Distinct());
        Assert.Equal($"… see {row.ChipsPanel.Hidden.Count} more", row.More.Content);
        var more = row.More.TranslatePoint(default, app.Window)!.Value;
        Assert.Equal(onRow[0].TranslatePoint(default, app.Window)!.Value.Y, more.Y);
        Assert.True(more.X > onRow.Max(b => b.TranslatePoint(default, app.Window)!.Value.X), "the control ends the row");
        Assert.True(row.Bounds.Height < onRow[0].Bounds.Height * 2, $"the bar is one row high ({row.Bounds.Height})");
        app.Shot("one-row");

        // see more: every chip, on more rows, and the control reads see less
        var hidden = row.ChipsPanel.Hidden.Last();
        row.More.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
        await DargApp.Settle();
        Assert.Empty(row.ChipsPanel.Hidden);
        Assert.Equal(40, ChipsOnRow(app).Count);
        Assert.Equal("see less", row.More.Content);
        Assert.True(row.Bounds.Height > onRow[0].Bounds.Height * 2, "the bar opened out");
        app.Shot("opened-out");

        // a chip that was hidden filters the board as before
        var chip = ChipsOnRow(app).Single(b => b.DataContext == hidden);
        chip.Command!.Execute(null);
        await DargApp.Settle();
        Assert.Equal(["Card with " + hidden.Name], Shown(app));

        // see less: back to one row, the picked chip counted on the control while it is off the row
        row.More.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
        await DargApp.Settle();
        Assert.Contains(hidden, row.ChipsPanel.Hidden);
        Assert.Equal($"… see {row.ChipsPanel.Hidden.Count} more (1 on)", row.More.Content);
        Assert.Single(ChipsOnRow(app).Select(b => b.TranslatePoint(default, app.Window)!.Value.Y).Distinct());
        Assert.Equal(["Card with " + hidden.Name], Shown(app));
    }
}
