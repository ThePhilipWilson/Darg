using Avalonia;
using Avalonia.Controls;
using Darg.Desktop.ViewModels;
using Avalonia.Controls.Shapes;
using Avalonia.Input;
using Avalonia.Interactivity;
using Avalonia.Media;
using Avalonia.Threading;

namespace Darg.Desktop.Views;

/// <summary>WOR-0310: a browser's middle-click autoscroll on a chat's scroll viewer. A middle click marks the point;
/// moving the pointer above or below it scrolls that way, faster the further it is (<see cref="Speed"/>), and any
/// click, Escape, the wheel or the window losing focus ends it. Pressing the middle button, dragging and letting go
/// away from the point scrolls only while held, as in a browser. Scrolling moves the viewer's offset as the person's
/// own scroll does, so <see cref="StickToBottom"/> stops following on the way up and follows again at the end.
/// Everything it hooks onto the window comes off as it ends, and it ends when the viewer leaves the window.</summary>
public sealed class MiddleScroll
{
    /// <summary>Pixels about the point that don't scroll.</summary>
    public const double DeadZone = 12;
    /// <summary>The fastest it scrolls, pixels a second.</summary>
    public const double MaxSpeed = 8000;
    /// <summary>A middle press let go this far from the point (or further) was a drag: letting go ends it.</summary>
    const double DragEnds = 16;

    readonly ScrollViewer _sv;
    readonly IUiTimer _timer;
    readonly TimeProvider _clock;
    long _frameAt;
    TopLevel? _top;
    Point _origin, _pointer;
    bool _pressed; // the middle button that started it is still down
    Cursor? _oldCursor;
    Control? _marker;

    static readonly System.Runtime.CompilerServices.ConditionalWeakTable<ScrollViewer, MiddleScroll> All = new();

    /// <summary>The autoscroll on this viewer, if it has one (for the tests).</summary>
    public static MiddleScroll? Of(ScrollViewer sv) => All.TryGetValue(sv, out var m) ? m : null;

    /// <summary>Gives a viewer middle-click autoscroll (once; a second call returns the first).</summary>
    public static MiddleScroll On(ScrollViewer sv, IUiTimers? timers = null, TimeProvider? clock = null) =>
        All.GetValue(sv, v => new MiddleScroll(v, timers ?? UiTimers.Real, clock ?? TimeProvider.System));

    MiddleScroll(ScrollViewer sv, IUiTimers timers, TimeProvider clock)
    {
        _sv = sv;
        _clock = clock;
        // made stopped: the constructor that takes a callback starts the timer at once, which kept every chat ticking
        // 66 times a second and its window alive after closing (QA, WOR-0310); it runs only between Start and Stop
        _timer = timers.Create(TimeSpan.FromMilliseconds(15), Tick, render: true);
        sv.AddHandler(InputElement.PointerPressedEvent, Pressed, RoutingStrategies.Tunnel, handledEventsToo: true);
        sv.DetachedFromVisualTree += (_, _) => Stop(); // WOR-0335: the viewer leaving the window (or the window closing) ends it, timer and all
    }

    /// <summary>Whether it is scrolling (or waiting at the point for the pointer to move).</summary>
    public bool Active => _top is not null;

    /// <summary>Whether its frame timer runs: only while <see cref="Active"/>, so an idle chat costs nothing and holds nothing.</summary>
    public bool Ticking => _timer.IsEnabled;

    /// <summary>The point it scrolls from, in the viewer's coordinates.</summary>
    public Point Origin => _origin;

    /// <summary>Pixels a second for a pointer this far below the point (negative: above, scrolling up): nothing within
    /// <see cref="DeadZone"/>, then growing faster than the distance, so a little way off reads and further off flies,
    /// up to <see cref="MaxSpeed"/>.</summary>
    public static double Speed(double offset)
    {
        var past = Math.Abs(offset) - DeadZone;
        if (past <= 0) return 0;
        return Math.Sign(offset) * Math.Min(MaxSpeed, 4 * past + 0.02 * past * past);
    }

    void Pressed(object? sender, PointerPressedEventArgs e)
    {
        if (Active || e.Handled) return; // the window's own handler ends it (and handles that press, so it doesn't start again here)
        var point = e.GetCurrentPoint(_sv);
        if (point.Properties.PointerUpdateKind != PointerUpdateKind.MiddleButtonPressed) return;
        if (_sv.Extent.Height <= _sv.Viewport.Height + 0.5) return; // nothing to scroll
        if (TopLevel.GetTopLevel(_sv) is not { } top) return;
        e.Handled = true;
        Start(top, point.Position);
    }

    void Start(TopLevel top, Point at)
    {
        _top = top;
        _origin = _pointer = at;
        _pressed = true;
        // after this press has finished its route, so it doesn't end what it started
        Dispatcher.UIThread.Post(() =>
        {
            if (_top != top) return;
            top.AddHandler(InputElement.PointerPressedEvent, AnyPress, RoutingStrategies.Tunnel, handledEventsToo: true);
        });
        top.AddHandler(InputElement.PointerMovedEvent, Moved, RoutingStrategies.Tunnel, handledEventsToo: true);
        top.AddHandler(InputElement.PointerReleasedEvent, Released, RoutingStrategies.Tunnel, handledEventsToo: true);
        top.AddHandler(InputElement.PointerWheelChangedEvent, Wheel, RoutingStrategies.Tunnel, handledEventsToo: true);
        top.AddHandler(InputElement.KeyDownEvent, Key, RoutingStrategies.Tunnel, handledEventsToo: true);
        if (top is WindowBase w) w.Deactivated += Deactivated;
        top.Closed += TopClosed; // WOR-0335: a running timer is rooted by the dispatcher, and its Tick holds this, the viewer and the window
        _oldCursor = _sv.Cursor;
        _sv.Cursor = new Cursor(StandardCursorType.SizeNorthSouth);
        ShowMarker(true);
        _frameAt = _clock.GetTimestamp();
        _timer.Start();
    }

    /// <summary>Ends it, putting back what it changed. Safe to call when not running.</summary>
    public void Stop()
    {
        if (_top is not { } top) return;
        _top = null;
        _timer.Stop();
        top.RemoveHandler(InputElement.PointerPressedEvent, AnyPress);
        top.RemoveHandler(InputElement.PointerMovedEvent, Moved);
        top.RemoveHandler(InputElement.PointerReleasedEvent, Released);
        top.RemoveHandler(InputElement.PointerWheelChangedEvent, Wheel);
        top.RemoveHandler(InputElement.KeyDownEvent, Key);
        if (top is WindowBase w) w.Deactivated -= Deactivated;
        top.Closed -= TopClosed;
        _sv.Cursor = _oldCursor;
        _oldCursor = null;
        ShowMarker(false);
    }

    void AnyPress(object? sender, PointerPressedEventArgs e)
    {
        // a click ends it and does nothing else (as in a browser: it doesn't press what it landed on)
        e.Handled = true;
        Stop();
    }

    void Moved(object? sender, PointerEventArgs e) => _pointer = e.GetPosition(_sv);

    void Released(object? sender, PointerReleasedEventArgs e)
    {
        if (e.InitialPressMouseButton != MouseButton.Middle || !_pressed) return;
        _pressed = false;
        if (Math.Abs(e.GetPosition(_sv).Y - _origin.Y) >= DragEnds) Stop(); // held and dragged: scrolls only while held
    }

    void Wheel(object? sender, PointerWheelEventArgs e) => Stop(); // the wheel scrolls as it would

    void Key(object? sender, KeyEventArgs e)
    {
        if (e.Key == Avalonia.Input.Key.Escape) e.Handled = true;
        Stop();
    }

    void Deactivated(object? sender, EventArgs e) => Stop();

    void TopClosed(object? sender, EventArgs e) => Stop();

    void Tick()
    {
        var seconds = Math.Min(0.1, _clock.GetElapsedTime(_frameAt).TotalSeconds); // a stalled frame doesn't jump the view
        _frameAt = _clock.GetTimestamp();
        var speed = Speed(_pointer.Y - _origin.Y);
        if (speed == 0) return;
        var max = Math.Max(0, _sv.Extent.Height - _sv.Viewport.Height);
        var y = Math.Clamp(_sv.Offset.Y + speed * seconds, 0, max);
        if (Math.Abs(y - _sv.Offset.Y) > 0.01) _sv.Offset = new Vector(_sv.Offset.X, y);
    }

    /// <summary>The mark at the point, as a browser draws one: a ring with an arrow up and down.</summary>
    void ShowMarker(bool show)
    {
        var layer = Avalonia.Controls.Primitives.AdornerLayer.GetAdornerLayer(_sv);
        if (layer is null) return;
        if (!show)
        {
            if (_marker is not null) layer.Children.Remove(_marker);
            _marker = null;
            return;
        }
        var ink = ThemeManager.Brush("Ink");
        var ring = new Grid { Width = 28, Height = 28, IsHitTestVisible = false };
        ring.Children.Add(new Ellipse { Fill = ThemeManager.Brush("Panel"), Stroke = ink, StrokeThickness = 1.5, Opacity = 0.9 });
        ring.Children.Add(new Avalonia.Controls.Shapes.Path
        {
            Data = Geometry.Parse("M14,5 L18,10 L10,10 Z M14,23 L18,18 L10,18 Z M12.5,12.5 L15.5,12.5 L15.5,15.5 L12.5,15.5 Z"),
            Fill = ink,
        });
        var canvas = new Canvas { IsHitTestVisible = false, Name = "MiddleScrollMarker" };
        Canvas.SetLeft(ring, _origin.X - 14);
        Canvas.SetTop(ring, _origin.Y - 14);
        canvas.Children.Add(ring);
        Avalonia.Controls.Primitives.AdornerLayer.SetAdornedElement(canvas, _sv);
        layer.Children.Add(canvas);
        _marker = canvas;
    }
}
