using System;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Interactivity;
using Avalonia.VisualTree;

namespace Darg.Desktop.Views;

public static class RightDragScroll
{
    public const double Threshold = 4;

    public static void Attach(TopLevel top)
    {
        ScrollViewer? target = null;
        Point last = default, start = default;
        var dragged = false;

        top.AddHandler(InputElement.PointerPressedEvent, (_, e) =>
        {
            target = null; dragged = false;
            var p = e.GetCurrentPoint(top);
            if (p.Properties.PointerUpdateKind != PointerUpdateKind.RightButtonPressed) return;
            target = ScrollableUnder(e.Source as Visual);
            last = start = p.Position;
        }, RoutingStrategies.Tunnel, handledEventsToo: true);

        top.AddHandler(InputElement.PointerMovedEvent, (_, e) =>
        {
            if (target == null) return;
            var p = e.GetCurrentPoint(top);
            if (!p.Properties.IsRightButtonPressed) { target = null; return; }
            if (!dragged)
            {
                if (Math.Abs(p.Position.X - start.X) < Threshold && Math.Abs(p.Position.Y - start.Y) < Threshold) return;
                dragged = true;
            }
            var d = p.Position - last;
            last = p.Position;
            var o = target.Offset;
            target.Offset = new Vector(
                Math.Clamp(o.X - d.X, 0, Math.Max(0, target.Extent.Width - target.Viewport.Width)),
                Math.Clamp(o.Y - d.Y, 0, Math.Max(0, target.Extent.Height - target.Viewport.Height)));
            e.Handled = true;
        }, RoutingStrategies.Tunnel, handledEventsToo: true);

        top.AddHandler(InputElement.PointerReleasedEvent, (_, e) =>
        {
            if (e.InitialPressMouseButton != MouseButton.Right) return;
            if (dragged) e.Handled = true;
            target = null; dragged = false;
        }, RoutingStrategies.Tunnel, handledEventsToo: true);
    }

    static ScrollViewer? ScrollableUnder(Visual? v)
    {
        for (var s = v?.FindAncestorOfType<ScrollViewer>(true); s != null; s = s.FindAncestorOfType<ScrollViewer>(false))
            if (s.Extent.Height > s.Viewport.Height + 0.5 || s.Extent.Width > s.Viewport.Width + 0.5) return s;
        return null;
    }
}
