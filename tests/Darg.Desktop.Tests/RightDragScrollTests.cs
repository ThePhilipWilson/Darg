using Avalonia;
using Avalonia.Controls;
using Avalonia.Headless;
using Avalonia.Headless.XUnit;
using Avalonia.Input;
using Darg.Desktop.Views;

namespace Darg.Desktop.Tests;

/// <summary>WOR-0250: dragging with the right button scrolls the view under the pointer, and a plain right-click
/// still opens its context menu.</summary>
public class RightDragScrollTests
{
    static (Window win, ScrollViewer scroll, Border content, Func<int> menus) Make()
    {
        var content = new Border { Height = 2000, Width = 300, Background = Avalonia.Media.Brushes.Gray };
        var scroll = new ScrollViewer { Content = content, Height = 300, Width = 300 };
        var menus = 0;
        var menu = new ContextMenu();
        content.ContextRequested += (_, _) => menus++;
        _ = menu;
        var win = new Window { Width = 400, Height = 400, Content = scroll };
        RightDragScroll.Attach(win);
        win.Show();
        return (win, scroll, content, () => menus);
    }

    [AvaloniaFact]
    public void Dragging_with_the_right_button_scrolls_the_content_with_the_pointer()
    {
        var (win, scroll, _, menus) = Make();
        HeadlessWindowExtensions.MouseDown(win, new Point(100, 200), MouseButton.Right);
        HeadlessWindowExtensions.MouseMove(win, new Point(100, 150), RawInputModifiers.RightMouseButton);
        HeadlessWindowExtensions.MouseMove(win, new Point(100, 100), RawInputModifiers.RightMouseButton);
        HeadlessWindowExtensions.MouseUp(win, new Point(100, 100), MouseButton.Right);

        Assert.Equal(100, scroll.Offset.Y, 1);
        Assert.Equal(0, menus());
    }

    [AvaloniaFact]
    public void Dragging_past_the_top_stops_at_the_top()
    {
        var (win, scroll, _, _) = Make();
        HeadlessWindowExtensions.MouseDown(win, new Point(100, 100), MouseButton.Right);
        HeadlessWindowExtensions.MouseMove(win, new Point(100, 250), RawInputModifiers.RightMouseButton);
        HeadlessWindowExtensions.MouseUp(win, new Point(100, 250), MouseButton.Right);
        Assert.Equal(0, scroll.Offset.Y);
    }

    [AvaloniaFact]
    public void The_left_button_does_not_scroll()
    {
        var (win, scroll, _, _) = Make();
        HeadlessWindowExtensions.MouseDown(win, new Point(100, 200), MouseButton.Left);
        HeadlessWindowExtensions.MouseMove(win, new Point(100, 100), RawInputModifiers.LeftMouseButton);
        HeadlessWindowExtensions.MouseUp(win, new Point(100, 100), MouseButton.Left);
        Assert.Equal(0, scroll.Offset.Y);
    }

    [AvaloniaFact]
    public void A_plain_right_click_still_asks_for_its_context_menu()
    {
        var (win, scroll, _, menus) = Make();
        HeadlessWindowExtensions.MouseDown(win, new Point(100, 200), MouseButton.Right);
        HeadlessWindowExtensions.MouseUp(win, new Point(100, 200), MouseButton.Right);
        Assert.Equal(0, scroll.Offset.Y);
        Assert.Equal(1, menus());
    }

    /// <summary>What Philip found in QA: a transcript at its very bottom (following its newest line) snapped back
    /// to the end after every step of a right-drag, since each step moves the offset a few pixels and
    /// StickToBottom took anything within 40 px of the end as "at the bottom, follow". A move up is the person's.</summary>
    [AvaloniaFact]
    public void A_transcript_at_its_bottom_scrolls_up_with_a_drag_in_small_steps()
    {
        var content = new Border { Height = 2000, Width = 300, Background = Avalonia.Media.Brushes.Gray };
        var scroll = new ScrollViewer { Content = content, Height = 300, Width = 300 };
        var win = new Window { Width = 400, Height = 400, Content = scroll };
        _ = new StickToBottom(scroll);
        RightDragScroll.Attach(win);
        win.Show();
        Avalonia.Threading.Dispatcher.UIThread.RunJobs();
        Assert.Equal(1700, scroll.Offset.Y, 1); // following: at the end

        HeadlessWindowExtensions.MouseDown(win, new Point(100, 100), MouseButton.Right);
        for (var y = 103; y <= 160; y += 3)
        {
            HeadlessWindowExtensions.MouseMove(win, new Point(100, y), RawInputModifiers.RightMouseButton);
            Avalonia.Threading.Dispatcher.UIThread.RunJobs();
        }
        HeadlessWindowExtensions.MouseUp(win, new Point(100, 160), MouseButton.Right);
        Avalonia.Threading.Dispatcher.UIThread.RunJobs();
        Assert.Equal(1700 - 60, scroll.Offset.Y, 1); // the content followed the pointer down 60 px

        // and it stays there, no longer following: content growing doesn't throw it back to the end
        content.Height = 2010;
        Avalonia.Threading.Dispatcher.UIThread.RunJobs();
        Assert.Equal(1700 - 60, scroll.Offset.Y, 1);
    }

    /// <summary>The same in the app itself: an agent's transcript open at its newest entry, dragged with the right
    /// button a few pixels at a time, follows the pointer and shows the go-to-newest button.</summary>
    [AvaloniaFact]
    public async Task An_agent_transcript_at_its_newest_entry_scrolls_with_a_right_drag()
    {
        using var app = DargApp.Make();
        await app.Start();
        await app.Api("show", new { project = "proj", section = "Agents" });
        await app.Api("start-agent", new { project = "proj", prompt = "hello" });
        var agent = Assert.Single(app.Agents.Agents);
        await app.Until(() => agent.State == Darg.Desktop.ViewModels.AgentState.Idle, "the agent's turn to end");
        for (var i = 0; i < 300; i++) agent.Items.Insert(0, new Darg.Desktop.ViewModels.NoteItem($"earlier note {i}", false));
        await app.Api("show", new { project = "proj", agent = agent.Id });
        await DargApp.Settle(200);

        var list = Avalonia.VisualTree.VisualExtensions.GetVisualDescendants(app.Window).OfType<ItemsControl>()
            .First(c => Avalonia.Automation.AutomationProperties.GetName(c) == "Transcript");
        var sv = Avalonia.VisualTree.VisualExtensions.GetVisualAncestors(list).OfType<ScrollViewer>().First();
        var button = Avalonia.VisualTree.VisualExtensions.GetVisualDescendants(app.Window).OfType<GoToBottom>().First(b => b.Name == "ToBottom");
        double End() => sv.Extent.Height - sv.Viewport.Height;
        await app.Until(() => sv.Offset.Y >= End() - 0.5, "the transcript to open at its newest entry");
        var bottom = sv.Offset.Y;

        var at = sv.TranslatePoint(new Point(sv.Bounds.Width / 2, sv.Bounds.Height / 3), app.Window)!.Value;
        app.Window.MouseMove(at);
        app.Window.MouseDown(at, MouseButton.Right);
        for (var dy = 3; dy <= 60; dy += 3)
        {
            app.Window.MouseMove(at + new Point(0, dy), RawInputModifiers.RightMouseButton);
            await DargApp.Settle(10);
        }
        app.Window.MouseUp(at + new Point(0, 60), MouseButton.Right);
        await DargApp.Settle(200);

        Assert.True(sv.Offset.Y < bottom - 50, $"the drag didn't move it: offset {sv.Offset.Y:0}, was {bottom:0}");
        await app.Until(() => button.IsEffectivelyVisible, "the go-to-newest button once dragged up");
        Assert.Equal("", app.Crashes());
    }
}
