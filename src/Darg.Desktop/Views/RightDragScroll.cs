using System;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Interactivity;
using Avalonia.VisualTree;

namespace Darg.Desktop.Views;

/// <summary>WOR-0250: hold the right button and drag to scroll the view under the pointer, the content following
/// the pointer as a touch drag does. Attached once to the window and caught on the way down, so every
/// ScrollViewer in the app gets it. The press is left alone (a right-click still reaches whatever it reached);
/// only when the pointer has moved <see cref="Threshold"/> does it count as a drag, and then the release is
/// swallowed so no context menu opens at the end of a scroll.</summary>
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
                dragged = true; // the part of the move before the threshold isn't lost: last is still where it began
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
            if (dragged) e.Handled = true; // a drag isn't a click: no context menu
            target = null; dragged = false;
        }, RoutingStrategies.Tunnel, handledEventsToo: true);
    }

    /// <summary>The innermost scroll viewer above <paramref name="v"/> that has somewhere to scroll.</summary>
    static ScrollViewer? ScrollableUnder(Visual? v)
    {
        for (var s = v?.FindAncestorOfType<ScrollViewer>(true); s != null; s = s.FindAncestorOfType<ScrollViewer>(false))
            if (s.Extent.Height > s.Viewport.Height + 0.5 || s.Extent.Width > s.Viewport.Width + 0.5) return s;
        return null;
    }
}
