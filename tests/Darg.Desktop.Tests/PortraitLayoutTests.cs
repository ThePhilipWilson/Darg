using Avalonia;
using Avalonia.Controls;
using Avalonia.Headless.XUnit;
using Avalonia.VisualTree;
using Darg.Desktop.Views;

namespace Darg.Desktop.Tests;

public sealed class PortraitLayoutTests
{
    static Rect In(Control c, Control root) => new(c.TranslatePoint(default, root) ?? default, c.Bounds.Size);

    [AvaloniaFact]
    public async Task A_window_taller_than_wide_stacks_the_pane_over_the_content_and_wide_puts_it_back()
    {
        using var app = DargApp.Make();
        await app.Start();
        app.Project.OpenCommand.Execute("Docs");
        await DargApp.Settle();
        var window = app.Window;
        var docs = window.GetVisualDescendants().OfType<DocsView>().First();
        var grid = docs.GetVisualDescendants().OfType<Grid>().First(g => Portrait.GetReflow(g));
        var pane = grid.Children.OfType<Border>().First();
        var content = grid.Children.OfType<Border>().Last();
        var project = window.GetVisualDescendants().OfType<ProjectView>().First(p => p.IsVisible);
        var rail = project.FindControl<StackPanel>("Rail")!;

        window.Width = 1400; window.Height = 900;
        await DargApp.Settle();
        Assert.False(Portrait.GetIsPortrait(window));
        var wide = In(pane, window);
        Assert.Equal(Avalonia.Layout.Orientation.Vertical, rail.Orientation);
        Assert.True(wide.Right <= In(grid.Children.OfType<Control>().First(c => c != pane && c.IsVisible && Grid.GetColumn(c) == 1), window).X + 1);
        app.Shot("portrait-wide");

        window.Width = 900; window.Height = 1300;
        await DargApp.Settle();
        await app.Until(() => Portrait.GetIsPortrait(window), "the window to count as portrait");
        await DargApp.Settle();
        var stackedPane = In(pane, window);
        var stackedBody = In(grid.Children.OfType<Control>().First(c => Grid.GetRow(c) == 1 && c.IsVisible && c != pane), window);
        Assert.Equal(Avalonia.Layout.Orientation.Horizontal, rail.Orientation);
        Assert.True(stackedPane.Bottom <= stackedBody.Y + 1, $"pane {stackedPane} above body {stackedBody}");
        Assert.True(stackedPane.Width > 800 && grid.ColumnDefinitions.Count == 1 && grid.RowDefinitions.Count == 3, $"the pane spans the width: {stackedPane}");
        Assert.True(stackedPane.Height > 100);
        Assert.True(In(rail, window).Bottom <= stackedPane.Y + 1, "the rail lies above the pane");
        app.Shot("portrait-tall");

        window.Width = 1400; window.Height = 900;
        await DargApp.Settle();
        await app.Until(() => !Portrait.GetIsPortrait(window), "the window to count as wide again");
        await DargApp.Settle(300);
        window.UpdateLayout();
        var pg = project.GetVisualDescendants().OfType<Grid>().First(g => Portrait.GetReflow(g));
        Assert.True(wide == In(pane, window), $"{wide} vs {In(pane, window)}; project grid cols {pg.ColumnDefinitions.Count} rows {pg.RowDefinitions.Count}; docs cols {grid.ColumnDefinitions.Count} rows {grid.RowDefinitions.Count}; "+string.Join(" | ", pg.Children.OfType<Control>().Select(c => $"{c.GetType().Name} c{Grid.GetColumn(c)} r{Grid.GetRow(c)} {c.Bounds}"))+" | grid "+pg.Bounds+" ports "+Portrait.GetIsPortrait(window));
        Assert.Equal(Avalonia.Layout.Orientation.Vertical, rail.Orientation);
    }
}
