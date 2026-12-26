using Avalonia;
using Avalonia.Controls;
using Darg.Desktop.ViewModels;
using Avalonia.Controls.Shapes;
using Avalonia.Input;
using Avalonia.Interactivity;
using Avalonia.Media;
using Avalonia.Threading;

namespace Darg.Desktop.Views;

public sealed class MiddleScroll
{
    public const double DeadZone = 12;
    public const double MaxSpeed = 8000;
    const double DragEnds = 16;

    readonly ScrollViewer _sv;
    readonly IUiTimer _timer;
    readonly TimeProvider _clock;
    readonly IUiThread _ui;
    long _frameAt;
    TopLevel? _top;
    Point _origin, _pointer;
    bool _pressed;
    Cursor? _oldCursor;
    Control? _marker;

    static readonly System.Runtime.CompilerServices.ConditionalWeakTable<ScrollViewer, MiddleScroll> All = new();

    public static MiddleScroll? Of(ScrollViewer sv) => All.TryGetValue(sv, out var m) ? m : null;

    public static MiddleScroll On(ScrollViewer sv, IUiTimers? timers = null, TimeProvider? clock = null, IUiThread? ui = null) =>
        All.GetValue(sv, v => new MiddleScroll(v, timers ?? UiTimers.Real, clock ?? TimeProvider.System, ui ?? UiThreads.Real));

    MiddleScroll(ScrollViewer sv, IUiTimers timers, TimeProvider clock, IUiThread ui)
    {
        _ui = ui;
        _sv = sv;
        _clock = clock;
        _timer = timers.Create(TimeSpan.FromMilliseconds(15), Tick, render: true);
        sv.AddHandler(InputElement.PointerPressedEvent, Pressed, RoutingStrategies.Tunnel, handledEventsToo: true);
        sv.DetachedFromVisualTree += (_, _) => Stop();
    }

    public bool Active => _top is not null;

    public bool Ticking => _timer.IsEnabled;

    public Point Origin => _origin;

    public static double Speed(double offset)
    {
        var past = Math.Abs(offset) - DeadZone;
        if (past <= 0) return 0;
        return Math.Sign(offset) * Math.Min(MaxSpeed, 4 * past + 0.02 * past * past);
    }

    void Pressed(object? sender, PointerPressedEventArgs e)
    {
        if (Active || e.Handled) return;
        var point = e.GetCurrentPoint(_sv);
        if (point.Properties.PointerUpdateKind != PointerUpdateKind.MiddleButtonPressed) return;
        if (_sv.Extent.Height <= _sv.Viewport.Height + 0.5) return;
        if (TopLevel.GetTopLevel(_sv) is not { } top) return;
        e.Handled = true;
        Start(top, point.Position);
    }

    void Start(TopLevel top, Point at)
    {
        _top = top;
        _origin = _pointer = at;
        _pressed = true;
        _ui.Post(() =>
        {
            if (_top != top) return;
            top.AddHandler(InputElement.PointerPressedEvent, AnyPress, RoutingStrategies.Tunnel, handledEventsToo: true);
        });
        top.AddHandler(InputElement.PointerMovedEvent, Moved, RoutingStrategies.Tunnel, handledEventsToo: true);
        top.AddHandler(InputElement.PointerReleasedEvent, Released, RoutingStrategies.Tunnel, handledEventsToo: true);
        top.AddHandler(InputElement.PointerWheelChangedEvent, Wheel, RoutingStrategies.Tunnel, handledEventsToo: true);
        top.AddHandler(InputElement.KeyDownEvent, Key, RoutingStrategies.Tunnel, handledEventsToo: true);
        if (top is WindowBase w) w.Deactivated += Deactivated;
        top.Closed += TopClosed;
        _oldCursor = _sv.Cursor;
        _sv.Cursor = new Cursor(StandardCursorType.SizeNorthSouth);
        ShowMarker(true);
        _frameAt = _clock.GetTimestamp();
        _timer.Start();
    }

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
        e.Handled = true;
        Stop();
    }

    void Moved(object? sender, PointerEventArgs e) => _pointer = e.GetPosition(_sv);

    void Released(object? sender, PointerReleasedEventArgs e)
    {
        if (e.InitialPressMouseButton != MouseButton.Middle || !_pressed) return;
        _pressed = false;
        if (Math.Abs(e.GetPosition(_sv).Y - _origin.Y) >= DragEnds) Stop();
    }

    void Wheel(object? sender, PointerWheelEventArgs e) => Stop();

    void Key(object? sender, KeyEventArgs e)
    {
        if (e.Key == Avalonia.Input.Key.Escape) e.Handled = true;
        Stop();
    }

    void Deactivated(object? sender, EventArgs e) => Stop();

    void TopClosed(object? sender, EventArgs e) => Stop();

    void Tick()
    {
        var seconds = Math.Min(0.1, _clock.GetElapsedTime(_frameAt).TotalSeconds);
        _frameAt = _clock.GetTimestamp();
        var speed = Speed(_pointer.Y - _origin.Y);
        if (speed == 0) return;
        var max = Math.Max(0, _sv.Extent.Height - _sv.Viewport.Height);
        var y = Math.Clamp(_sv.Offset.Y + speed * seconds, 0, max);
        if (Math.Abs(y - _sv.Offset.Y) > 0.01) _sv.Offset = new Vector(_sv.Offset.X, y);
    }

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
