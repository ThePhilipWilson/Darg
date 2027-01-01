using System;
using System.Linq;
using System.Runtime.CompilerServices;
using System.Threading.Tasks;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Layout;
using Avalonia.Data;using Avalonia.Media;using Avalonia.VisualTree;
using Darg.Core.Platform;

namespace Darg.Desktop.Views;

public static class Panels
{
    public static readonly AttachedProperty<PanelLayout?> LayoutProperty =
        AvaloniaProperty.RegisterAttached<Control, Control, PanelLayout?>("Layout", null, inherits: true);
    public static PanelLayout? GetLayout(Control c) => c.GetValue(LayoutProperty);
    public static void SetLayout(Control c, PanelLayout? v) => c.SetValue(LayoutProperty, v);

    public static readonly AttachedProperty<string?> KeyProperty =
        AvaloniaProperty.RegisterAttached<Grid, Grid, string?>("Key", null);
    public static string? GetKey(Grid g) => g.GetValue(KeyProperty);
    public static void SetKey(Grid g, string? v) => g.SetValue(KeyProperty, v);

    public const double EdgeWidth = 6;
    public const string EdgeName = "PanelEdge";
    public const string GripName = "PanelGrip";

    sealed class Hold
    {
        public bool Hooked, Active;
        public bool Flipped;
        public GridLength Default;
        public Border Edge = null!, Grip = null!;
        public double DragFrom, StartSize;
        public bool Sizing, Moving;
    }

    static readonly ConditionalWeakTable<Grid, Hold> Holds = new();
    static readonly System.Collections.Generic.List<IDisposable> Subscriptions = [];

    static Panels()
    {
        Subscriptions.Add(KeyProperty.Changed.AddClassHandler<Grid>((g, _) => Hook(g)));
        Subscriptions.Add(LayoutProperty.Changed.AddClassHandler<Grid>((g, _) => { if (GetKey(g) is not null) Restore(g); }));
    }

    public static int SideColumn(Grid g) => Holds.TryGetValue(g, out var h) && h.Flipped ? 1 : 0;

    public static double SideWidth(Grid g) => g.ColumnDefinitions.Count > SideColumn(g) ? g.ColumnDefinitions[SideColumn(g)].Width.Value : 0;

    static void Hook(Grid g)
    {
        var h = Holds.GetOrCreateValue(g);
        if (h.Hooked) return;
        h.Hooked = true;
        g.AttachedToVisualTree += (_, _) => Restore(g);
        if (g.IsAttachedToVisualTree()) Restore(g);
    }

    static bool Usable(Grid g) => g.ColumnDefinitions.Count >= 2 && g.ColumnDefinitions[0].Width.IsAbsolute;

    internal static void Park(Grid g)
    {
        if (!Holds.TryGetValue(g, out var h) || !h.Active) return;
        h.Active = false;
        h.Edge.IsVisible = h.Grip.IsVisible = false;
        if (h.Flipped) Flip(g, h);
        g.ColumnDefinitions[0].Width = h.Default;
        Place(g, h);
    }

    internal static void Restore(Grid g)
    {
        if (GetKey(g) is not { Length: > 0 } key || GetLayout(g) is not { } layout) return;
        if (Portrait.IsStacked(g) || !Usable(g)) return;
        var h = Holds.GetOrCreateValue(g);
        if (!h.Active && h.Edge is null)
        {
            h.Default = g.ColumnDefinitions[0].Width;
            Make(g, h);
        }
        else if (!h.Active && !h.Flipped) h.Default = g.ColumnDefinitions[0].Width;
        var state = layout.Get(key);
        if (h.Flipped != state.Flipped) Flip(g, h);
        var size = PanelLayout.Sane(state.Size);
        g.ColumnDefinitions[h.Flipped ? 1 : 0].Width = size is { } s ? new GridLength(s) : h.Default;
        h.Active = true;
        Place(g, h);
        h.Edge.IsVisible = h.Grip.IsVisible = true;
    }

    static void Make(Grid g, Hold h)
    {
        h.Edge = new Border
        {
            Name = EdgeName, Width = EdgeWidth, Background = Brushes.Transparent, Opacity = 0, Cursor = new Cursor(StandardCursorType.SizeWestEast),
            ZIndex = 50, VerticalAlignment = VerticalAlignment.Stretch,
        };
        h.Edge[!Border.BackgroundProperty] = h.Edge.GetResourceObservable("Accent").ToBinding();
        ToolTip.SetTip(h.Edge, "Drag to resize this panel; double-click for its usual width");
        Automation(h.Edge, "Resize panel");
        h.Grip = new Border
        {
            Name = GripName, Width = 44, Height = 8, CornerRadius = new CornerRadius(4), Opacity = 0.35, Cursor = new Cursor(StandardCursorType.SizeAll),
            ZIndex = 50, VerticalAlignment = VerticalAlignment.Top, Margin = new Thickness(0, 2, 0, 0),
        };
        h.Grip[!Border.BackgroundProperty] = h.Grip.GetResourceObservable("Line").ToBinding();
        ToolTip.SetTip(h.Grip, "Drag to the other side of the window to move this panel there");
        Automation(h.Grip, "Move panel");
        foreach (var b in new[] { h.Edge, h.Grip })
        {
            b.PointerEntered += (_, _) => b.Opacity = b == h.Edge ? 0.55 : 0.9;
            b.PointerExited += (_, _) => { if (!h.Sizing && !h.Moving) b.Opacity = b == h.Edge ? 0 : 0.35; };
        }
        g.Children.Add(h.Edge);
        g.Children.Add(h.Grip);

        h.Edge.PointerPressed += (_, e) =>
        {
            if (!e.GetCurrentPoint(h.Edge).Properties.IsLeftButtonPressed) return;
            if (e.ClickCount == 2) { g.ColumnDefinitions[SideColumn(g)].Width = h.Default; Commit(g, h); e.Handled = true; return; }
            h.Sizing = true; h.DragFrom = e.GetPosition(g).X; h.StartSize = g.ColumnDefinitions[SideColumn(g)].ActualWidth;
            e.Pointer.Capture(h.Edge); e.Handled = true;
        };
        h.Edge.PointerMoved += (_, e) =>
        {
            if (!h.Sizing) return;
            var dx = e.GetPosition(g).X - h.DragFrom;
            SetSize(g, h, h.StartSize + (h.Flipped ? -dx : dx));
            e.Handled = true;
        };
        h.Edge.PointerReleased += (_, e) => { if (!h.Sizing) return; h.Sizing = false; e.Pointer.Capture(null); h.Edge.Opacity = 0; Commit(g, h); e.Handled = true; };
        h.Edge.PointerCaptureLost += (_, _) => h.Sizing = false;

        h.Grip.PointerPressed += (_, e) =>
        {
            if (!e.GetCurrentPoint(h.Grip).Properties.IsLeftButtonPressed) return;
            h.Moving = true; e.Pointer.Capture(h.Grip); e.Handled = true;
        };
        h.Grip.PointerMoved += (_, e) =>
        {
            if (!h.Moving || g.Bounds.Width <= 0) return;
            var right = e.GetPosition(g).X > g.Bounds.Width / 2;
            if (right != h.Flipped) { Flip(g, h); Place(g, h); }
            e.Handled = true;
        };
        h.Grip.PointerReleased += (_, e) => { if (!h.Moving) return; h.Moving = false; e.Pointer.Capture(null); h.Grip.Opacity = 0.35; Commit(g, h); e.Handled = true; };
        h.Grip.PointerCaptureLost += (_, _) => h.Moving = false;
    }

    static void Automation(Control c, string name) => Avalonia.Automation.AutomationProperties.SetName(c, name);

    public static void SetSize(Grid g, double size)
    {
        if (Holds.TryGetValue(g, out var h)) SetSize(g, h, size);
    }

    static void SetSize(Grid g, Hold h, double size)
    {
        var max = g.Bounds.Width > 0 ? Math.Max(PanelLayout.MinSize, g.Bounds.Width - PanelLayout.MinSize * 2) : double.MaxValue;
        g.ColumnDefinitions[h.Flipped ? 1 : 0].Width = new GridLength(Math.Clamp(size, PanelLayout.MinSize, max));
    }

    public static void Move(Grid g, bool toRight)
    {
        if (!Holds.TryGetValue(g, out var h) || !h.Active || h.Flipped == toRight) return;
        Flip(g, h); Place(g, h); Commit(g, h);
    }

    static void Flip(Grid g, Hold h)
    {
        var cols = g.ColumnDefinitions;
        var swapped = new ColumnDefinitions();
        for (int i = 0; i < cols.Count; i++)
        {
            var from = i < 2 ? cols[1 - i] : cols[i];
            swapped.Add(new ColumnDefinition(from.Width) { MinWidth = from.MinWidth, MaxWidth = from.MaxWidth });
        }
        g.ColumnDefinitions = swapped;
        foreach (var c in g.Children.OfType<Control>().ToList())
        {
            if (c == h.Edge || c == h.Grip || Grid.GetColumnSpan(c) != 1 || Grid.GetColumn(c) > 1) continue;
            Grid.SetColumn(c, 1 - Grid.GetColumn(c));
            if (c is Border b && b.BorderThickness is { } t && t.Left != t.Right) b.BorderThickness = new Thickness(t.Right, t.Top, t.Left, t.Bottom);
        }
        h.Flipped = !h.Flipped;
    }

    static void Place(Grid g, Hold h)
    {
        var col = h.Flipped ? 1 : 0;
        Grid.SetColumn(h.Edge, col); Grid.SetColumn(h.Grip, col);
        Grid.SetRowSpan(h.Edge, Math.Max(1, g.RowDefinitions.Count));
        h.Edge.HorizontalAlignment = h.Flipped ? HorizontalAlignment.Left : HorizontalAlignment.Right;
        h.Edge.Margin = h.Flipped ? new Thickness(-EdgeWidth / 2, 0, 0, 0) : new Thickness(0, 0, -EdgeWidth / 2, 0);
        h.Grip.HorizontalAlignment = HorizontalAlignment.Center;
    }

    static void Commit(Grid g, Hold h)
    {
        if (GetKey(g) is not { } key || GetLayout(g) is not { } layout) return;
        var width = g.ColumnDefinitions[h.Flipped ? 1 : 0].Width;
        var size = width.IsAbsolute && Math.Abs(width.Value - h.Default.Value) > 0.5 ? width.Value : (double?)null;
        var old = layout.Get(key);
        layout.Set(key, old with { Size = size, Flipped = h.Flipped });
        SaveLater(layout);
    }

    public static void SaveLater(PanelLayout layout) => Task.Run(() => layout.Save());
}
