using Avalonia;
using Avalonia.Controls;
using Avalonia.Headless;
using Avalonia.Headless.XUnit;
using Avalonia.Input;
using Avalonia.VisualTree;
using Darg.Core.Platform;
using Darg.Desktop.ViewModels;
using Darg.Desktop.Views;

namespace Darg.Desktop.Tests;

public class PanelsTests
{
    static Grid PageGrid(DargApp app, string key) =>
        app.Window.GetVisualDescendants().OfType<Grid>().Single(g => Panels.GetKey(g) == key && g.IsEffectivelyVisible);

    static Control Handle(Grid g, string name) => g.Children.OfType<Control>().Single(c => c.Name == name);

    static Point Centre(Control c, TopLevel top) => c.TranslatePoint(new Point(c.Bounds.Width / 2, c.Bounds.Height / 2), top)!.Value;

    static void Drag(Control handle, double dx)
    {
        var top = TopLevel.GetTopLevel(handle)!;
        var at = Centre(handle, top);
        top.MouseMove(at);
        top.MouseDown(at, MouseButton.Left);
        top.MouseMove(at + new Point(dx / 2, 0));
        top.MouseMove(at + new Point(dx, 0));
        top.MouseUp(at + new Point(dx, 0), MouseButton.Left);
    }

    static async Task OnAgentsPage(DargApp app)
    {
        app.Window.Width = 1400; app.Window.Height = 900;
        app.Project.Section = Section.Agents;
        await app.Until(() => app.Window.GetVisualDescendants().OfType<Grid>().Any(g => Panels.GetKey(g) == "agents" && g.IsEffectivelyVisible && g.Bounds.Width > 800), "the Agents page");
        await DargApp.Settle(200);
    }

    static async Task Saved(DargApp app, Func<PanelLayout, bool> what)
    {
        await app.Until(() => what(new PanelLayout(new Darg.Core.Platform.Adapters.DiskFileStore(), app.Home)), "the layout to be written");
    }

    [AvaloniaFact]
    public async Task Dragging_the_edge_of_the_agent_list_resizes_it_and_the_width_survives_a_restart()
    {
        using var app = DargApp.Make();
        await app.Start();
        await OnAgentsPage(app);
        var grid = PageGrid(app, "agents");
        Assert.Equal(280, grid.ColumnDefinitions[0].ActualWidth);

        Drag(Handle(grid, Panels.EdgeName), 120);
        await DargApp.Settle(200);
        Assert.InRange(grid.ColumnDefinitions[0].ActualWidth, 390, 410);
        Assert.Equal(0, Panels.SideColumn(grid));
        app.Shot("panels-resized");

        Drag(Handle(grid, Panels.EdgeName), -2000);
        await DargApp.Settle(200);
        Assert.Equal(PanelLayout.MinSize, grid.ColumnDefinitions[0].ActualWidth);
        Drag(Handle(grid, Panels.EdgeName), 120 + 280 - (int)PanelLayout.MinSize);
        await Saved(app, l => l.Get("agents").Size is > 390 and < 410);

        await app.Reopen();
        await OnAgentsPage(app);
        var reopened = PageGrid(app, "agents");
        Assert.InRange(reopened.ColumnDefinitions[0].ActualWidth, 390, 410);
        Assert.Equal("", app.Crashes());
    }

    [AvaloniaFact]
    public async Task A_double_click_on_the_edge_puts_the_usual_width_back()
    {
        using var app = DargApp.Make();
        await app.Start();
        await OnAgentsPage(app);
        var grid = PageGrid(app, "agents");
        Drag(Handle(grid, Panels.EdgeName), 100);
        Assert.InRange(grid.ColumnDefinitions[0].ActualWidth, 370, 390);

        var top = TopLevel.GetTopLevel(grid)!;
        var at = Centre(Handle(grid, Panels.EdgeName), top);
        top.MouseDown(at, MouseButton.Left); top.MouseUp(at, MouseButton.Left);
        top.MouseDown(at, MouseButton.Left); top.MouseUp(at, MouseButton.Left);
        await DargApp.Settle(200);
        Assert.Equal(280, grid.ColumnDefinitions[0].ActualWidth);
    }

    [AvaloniaFact]
    public async Task Dragging_the_grip_moves_the_agent_list_to_the_other_side_and_it_stays_there_after_a_restart()
    {
        using var app = DargApp.Make();
        await app.Start();
        await OnAgentsPage(app);
        var grid = PageGrid(app, "agents");
        var list = grid.Children.OfType<Border>().First(b => Grid.GetColumn(b) == 0 && b.Name != Panels.EdgeName && b.Name != Panels.GripName);
        var detail = grid.Children.OfType<Control>().First(c => c is Grid && Grid.GetColumn(c) == 1);

        Drag(Handle(grid, Panels.GripName), grid.Bounds.Width - 200);
        await DargApp.Settle(200);
        Assert.Equal(1, Grid.GetColumn(list));
        Assert.Equal(0, Grid.GetColumn(detail));
        Assert.Equal(1, Panels.SideColumn(grid));
        Assert.True(list.TranslatePoint(default, grid)!.Value.X > detail.TranslatePoint(default, grid)!.Value.X, "the list is now to the right of the agent");
        Assert.Equal(280, grid.ColumnDefinitions[1].ActualWidth);
        app.Shot("panels-moved");

        Drag(Handle(grid, Panels.EdgeName), -80);
        await DargApp.Settle(200);
        Assert.InRange(grid.ColumnDefinitions[1].ActualWidth, 350, 370);
        await Saved(app, l => l.Get("agents").Flipped && l.Get("agents").Size is > 350 and < 370);

        await app.Reopen();
        await OnAgentsPage(app);
        var reopened = PageGrid(app, "agents");
        Assert.Equal(1, Panels.SideColumn(reopened));
        Assert.InRange(reopened.ColumnDefinitions[1].ActualWidth, 350, 370);

        Drag(Handle(reopened, Panels.GripName), -(reopened.Bounds.Width - 200));
        await DargApp.Settle(200);
        Assert.Equal(0, Panels.SideColumn(reopened));
        Assert.Equal("", app.Crashes());
    }

    [AvaloniaFact]
    public async Task A_moved_and_resized_page_goes_back_to_its_own_layout_when_the_window_turns_to_portrait_and_returns()
    {
        using var app = DargApp.Make();
        await app.Start();
        await OnAgentsPage(app);
        var grid = PageGrid(app, "agents");
        Drag(Handle(grid, Panels.GripName), grid.Bounds.Width - 200);
        Drag(Handle(grid, Panels.EdgeName), -60);
        await DargApp.Settle(200);
        Assert.Equal(1, Panels.SideColumn(grid));

        app.Window.Width = 520; app.Window.Height = 900;
        await app.Until(() => Portrait.GetIsPortrait(app.Window), "the window to count as narrow");
        await DargApp.Settle(300);
        Assert.Single(grid.ColumnDefinitions);
        Assert.False(Handle(grid, Panels.EdgeName).IsVisible);

        app.Window.Width = 1400; app.Window.Height = 900;
        await app.Until(() => !Portrait.GetIsPortrait(app.Window), "the window to count as wide again");
        await DargApp.Settle(300);
        Assert.Equal(1, Panels.SideColumn(grid));
        Assert.InRange(grid.ColumnDefinitions[1].ActualWidth, 330, 350);
        Assert.Equal("", app.Crashes());
    }

    [AvaloniaTheory]
    [InlineData(Section.Agents, "agents")]
    [InlineData(Section.Code, "code")]
    [InlineData(Section.Design, "design")]
    [InlineData(Section.Docs, "docs")]
    [InlineData(Section.Flows, "flows")]
    [InlineData(Section.Reports, "reports")]
    [InlineData(Section.Artifacts, "artifacts")]
    [InlineData(Section.Mistakes, "mistakes")]
    [InlineData(Section.Context, "context")]
    [InlineData(Section.TestRunner, "testrunner")]
    public async Task Every_two_pane_page_has_an_edge_and_a_grip_that_resize_and_move_its_side_pane(Section section, string key)
    {
        using var app = DargApp.Make();
        await app.Start();
        app.Window.Width = 1400; app.Window.Height = 900;
        app.Project.Section = section;
        await app.Until(() => app.Window.GetVisualDescendants().OfType<Grid>().Any(g => Panels.GetKey(g) == key && g.IsEffectivelyVisible && g.Bounds.Width > 800), $"the {section} page");
        await DargApp.Settle(200);
        var grid = PageGrid(app, key);
        var before = grid.ColumnDefinitions[0].ActualWidth;

        Drag(Handle(grid, Panels.EdgeName), 60);
        await DargApp.Settle(100);
        Assert.InRange(grid.ColumnDefinitions[0].ActualWidth, before + 55, before + 65);

        Drag(Handle(grid, Panels.GripName), grid.Bounds.Width - 100);
        await DargApp.Settle(100);
        Assert.Equal(1, Panels.SideColumn(grid));
        Assert.InRange(grid.ColumnDefinitions[1].ActualWidth, before + 55, before + 65);
        Assert.Equal("", app.Crashes());
    }

    [AvaloniaFact]
    public async Task Fettles_box_is_widened_by_its_left_edge_and_keeps_its_width_and_its_place_after_a_restart()
    {
        using var app = DargApp.Make();
        await app.Start();
        var window = app.Window;
        window.Width = 1400; window.Height = 900;
        await app.Until(() => !Portrait.GetIsPortrait(window), "the window to count as wide");
        app.Main.Mascot.Open = true;
        await DargApp.Settle(300);
        var bubble = window.FindControl<Border>("MascotBubble")!;
        Assert.Equal(400, bubble.Bounds.Width);
        var edge = bubble.GetVisualDescendants().OfType<Border>().Single(b => b.Name == "FettleEdge");

        Drag(edge, -150);
        await DargApp.Settle(200);
        Assert.InRange(bubble.Bounds.Width, 545, 555);

        var header = window.FindControl<Control>("MascotHeader")!;
        var top = TopLevel.GetTopLevel(header)!;
        var grab = header.TranslatePoint(new Point(20, 6), top)!.Value;
        top.MouseMove(grab); top.MouseDown(grab, MouseButton.Left);
        top.MouseMove(grab + new Point(-60, -40)); top.MouseMove(grab + new Point(-120, -80));
        top.MouseUp(grab + new Point(-120, -80), MouseButton.Left);
        await Saved(app, l => l.Get("fettle-bubble").Size is > 545 and < 555 && l.Get("fettle-bubble").X is < -100);

        await app.Reopen();
        app.Window.Width = 1400; app.Window.Height = 900;
        app.Main.Mascot.Open = true;
        await DargApp.Settle(400);
        var again = app.Window.FindControl<Border>("MascotBubble")!;
        Assert.InRange(again.Bounds.Width, 545, 555);
        Assert.Equal(-120, ((Avalonia.Media.TranslateTransform)again.RenderTransform!).X, 1);
        Assert.Equal("", app.Crashes());
    }

    static Border BarOf(DargApp app, string key) =>
        app.Window.GetVisualDescendants().OfType<Border>().Single(b => Panels.GetBarKey(b) == key);

    static void DragDown(Control handle, double dy)
    {
        var top = TopLevel.GetTopLevel(handle)!;
        var at = Centre(handle, top);
        top.MouseMove(at);
        top.MouseDown(at, MouseButton.Left);
        top.MouseMove(at + new Point(0, dy / 2));
        top.MouseMove(at + new Point(0, dy));
        top.MouseUp(at + new Point(0, dy), MouseButton.Left);
    }

    [AvaloniaFact]
    public async Task Dragging_the_bottom_edge_of_the_top_bar_and_the_top_edge_of_the_footer_resizes_them_and_the_heights_survive_a_restart()
    {
        using var app = DargApp.Make();
        await app.Start();
        app.Window.Width = 1400; app.Window.Height = 900;
        await DargApp.Settle(300);
        var top = BarOf(app, "top");
        var footer = BarOf(app, "footer");
        var topBefore = top.Bounds.Height;
        var footerBefore = footer.Bounds.Height;

        DragDown(((Grid)top.Parent!).Children.OfType<Border>().Single(b => b.Name == Panels.BarEdgeName && Grid.GetRow(b) == 0), 40);
        DragDown(((Grid)footer.Parent!).Children.OfType<Border>().Single(b => b.Name == Panels.BarEdgeName && Grid.GetRow(b) == 3), -30);
        await DargApp.Settle(200);
        Assert.InRange(top.Bounds.Height, topBefore + 35, topBefore + 45);
        Assert.InRange(footer.Bounds.Height, footerBefore + 25, footerBefore + 35);
        await Saved(app, l => l.Get("bar-top").Size > 70 && l.Get("bar-footer").Size > 40);

        await app.Reopen();
        app.Window.Width = 1400; app.Window.Height = 900;
        await DargApp.Settle(300);
        Assert.InRange(BarOf(app, "top").Bounds.Height, topBefore + 35, topBefore + 45);
        Assert.InRange(BarOf(app, "footer").Bounds.Height, footerBefore + 25, footerBefore + 35);
        Assert.Equal("", app.Crashes());
    }}
