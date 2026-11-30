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
}
