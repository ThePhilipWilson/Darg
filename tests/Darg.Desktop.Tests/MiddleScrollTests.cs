using Avalonia;
using Avalonia.Automation;
using Avalonia.Controls;
using Avalonia.Headless;
using Avalonia.Headless.XUnit;
using Avalonia.Input;
using Avalonia.VisualTree;
using Darg.Core;
using Darg.Desktop.Views;

namespace Darg.Desktop.Tests;

/// <summary>WOR-0310: middle-clicking in an agent's chat starts a browser's autoscroll: the pointer's distance from the
/// click sets how fast and which way it scrolls, and any click, or Escape, ends it.</summary>
public class MiddleScrollTests
{
    [AvaloniaFact]
    public void Speed_grows_with_the_distance_and_follows_its_side()
    {
        Assert.Equal(0, MiddleScroll.Speed(0));
        Assert.Equal(0, MiddleScroll.Speed(MiddleScroll.DeadZone));
        Assert.Equal(0, MiddleScroll.Speed(-MiddleScroll.DeadZone));
        Assert.True(MiddleScroll.Speed(40) > 0);
        Assert.True(MiddleScroll.Speed(-40) < 0);
        Assert.Equal(MiddleScroll.Speed(40), -MiddleScroll.Speed(-40));
        Assert.True(MiddleScroll.Speed(200) > 2 * MiddleScroll.Speed(100), "further off goes more than proportionally faster");
        Assert.Equal(MiddleScroll.MaxSpeed, MiddleScroll.Speed(5000));
    }

    [AvaloniaFact]
    public async Task Middle_click_scrolls_by_the_pointer_and_a_click_or_Escape_ends_it()
    {
        using var app = DargApp.Make();
        var store = AgentStore.Folder("proj", app.Home, app.UserHomeFolder);
        AgentStore.Save(store, new AgentRecord
        {
            Id = "longchat", Name = "Long chat", Cwd = app.Repo, Project = "proj", Purpose = AgentPurposes.Chat, SessionId = "session-longchat",
            Created = DateTime.Now.AddMinutes(-30), Updated = DateTime.Now.AddMinutes(-30),
            Items = Enumerable.Range(0, 300).Select(i => new ItemRecord { Kind = i % 2 == 0 ? "user" : "note", Text = $"line {i}" }).ToList(),
        });
        await app.Start();
        await app.Api("show", new { project = "proj", section = "Agents" });
        await app.Api("show", new { project = "proj", agent = "longchat" });
        await DargApp.Settle(200);

        var list = app.Window.GetVisualDescendants().OfType<ItemsControl>().First(c => c.IsEffectivelyVisible && AutomationProperties.GetName(c) == "Transcript");
        var sv = list.GetVisualAncestors().OfType<ScrollViewer>().First();
        var auto = MiddleScroll.Of(sv);
        Assert.NotNull(auto);
        Assert.False(auto!.Ticking, "no timer runs before a middle click (a running one kept the window alive)");
        await app.Until(() => sv.Offset.Y > 0 && sv.Offset.Y >= sv.Extent.Height - sv.Viewport.Height - 2, "the chat to open at its end");

        var top = (TopLevel)app.Window;
        Point At(double dy) => sv.TranslatePoint(new Point(sv.Bounds.Width / 2, sv.Bounds.Height / 2 + dy), top)!.Value;

        // a middle click starts it; with the pointer still at the click nothing moves
        top.MouseMove(At(0));
        top.MouseDown(At(0), MouseButton.Middle);
        top.MouseUp(At(0), MouseButton.Middle);
        await DargApp.Settle(100);
        Assert.True(auto.Active, "a middle click starts autoscroll");
        Assert.True(auto.Ticking);
        var still = sv.Offset.Y;
        await DargApp.Settle(150);
        Assert.Equal(still, sv.Offset.Y, 1);
        app.Shot("middle-scroll-started");

        // the pointer above the point scrolls up, further off faster
        top.MouseMove(At(-40));
        var from = sv.Offset.Y;
        await DargApp.Settle(300);
        var slow = from - sv.Offset.Y;
        Assert.True(slow > 0, $"40 px above the point scrolls up: {from:0} to {sv.Offset.Y:0}");
        top.MouseMove(At(-200));
        from = sv.Offset.Y;
        await DargApp.Settle(300);
        var fast = from - sv.Offset.Y;
        Assert.True(fast > slow * 2, $"200 px above scrolls faster than 40 px: {fast:0} against {slow:0} px");

        // below the point scrolls down
        top.MouseMove(At(100));
        from = sv.Offset.Y;
        await DargApp.Settle(200);
        Assert.True(sv.Offset.Y > from, "below the point scrolls down");

        // a left click ends it, and the view stops where it is
        top.MouseDown(At(100), MouseButton.Left);
        top.MouseUp(At(100), MouseButton.Left);
        await DargApp.Settle(50);
        Assert.False(auto.Active, "a click ends autoscroll");
        Assert.False(auto.Ticking, "the timer stops with it");
        var stopped = sv.Offset.Y;
        await DargApp.Settle(200);
        Assert.Equal(stopped, sv.Offset.Y, 1);

        // started again, Escape ends it
        top.MouseMove(At(0));
        top.MouseDown(At(0), MouseButton.Middle);
        top.MouseUp(At(0), MouseButton.Middle);
        await DargApp.Settle(50);
        Assert.True(auto.Active);
        top.KeyPress(Key.Escape, RawInputModifiers.None, PhysicalKey.Escape, null);
        await DargApp.Settle(50);
        Assert.False(auto.Active, "Escape ends autoscroll");

        // started again, a second middle click ends it
        top.MouseDown(At(0), MouseButton.Middle);
        top.MouseUp(At(0), MouseButton.Middle);
        await DargApp.Settle(50);
        Assert.True(auto.Active);
        top.MouseDown(At(0), MouseButton.Middle);
        top.MouseUp(At(0), MouseButton.Middle);
        await DargApp.Settle(50);
        Assert.False(auto.Active, "a second middle click ends autoscroll");

        // held and dragged away, letting go ends it
        top.MouseDown(At(0), MouseButton.Middle);
        top.MouseMove(At(80));
        await DargApp.Settle(50);
        Assert.True(auto.Active);
        top.MouseUp(At(80), MouseButton.Middle);
        await DargApp.Settle(50);
        Assert.False(auto.Active, "letting go after a drag ends autoscroll");
        Assert.False(auto.Ticking);
        Assert.Equal("", app.Crashes());
    }
}
