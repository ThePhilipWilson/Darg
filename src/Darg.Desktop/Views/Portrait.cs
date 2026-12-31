using System;
using System.Collections.Generic;
using System.Linq;
using System.Runtime.CompilerServices;
using Avalonia;
using System.Linq;
using Avalonia.Controls;
using Avalonia.Controls.Primitives;
using Avalonia.Layout;
using Avalonia.Reactive;

namespace Darg.Desktop.Views;

public static class Portrait
{
    public static readonly AttachedProperty<bool> IsPortraitProperty =
        AvaloniaProperty.RegisterAttached<Control, Control, bool>("IsPortrait", false, inherits: true);

    public static readonly AttachedProperty<bool> ReflowProperty =
        AvaloniaProperty.RegisterAttached<Grid, Grid, bool>("Reflow", false);

    public static readonly AttachedProperty<GridLength> PaneHeightProperty =
        AvaloniaProperty.RegisterAttached<Grid, Grid, GridLength>("PaneHeight", new GridLength(1, GridUnitType.Star));

    public static readonly AttachedProperty<bool> BelowProperty =
        AvaloniaProperty.RegisterAttached<Grid, Grid, bool>("Below", false);
    public static bool GetBelow(Grid g) => g.GetValue(BelowProperty);
    public static void SetBelow(Grid g, bool v) => g.SetValue(BelowProperty, v);

    public const double ListsMinHeight = 300;

    sealed class SavedBelow
    {
        public ColumnDefinitions Columns = new();
        public RowDefinitions Rows = new();
        public List<(Control Child, int Column, double Width, double MaxHeight, Thickness Border)> Places = new();
        public bool Moved;
        public EventHandler<AvaloniaPropertyChangedEventArgs>? Watch;
    }
    static readonly ConditionalWeakTable<Grid, SavedBelow> KeptBelow = new();

    static void ApplyBelow(Grid g)
    {
        bool want = GetBelow(g) && GetIsPortrait(g);
        var s = KeptBelow.GetOrCreateValue(g);
        if (want && !s.Moved)
        {
            s.Columns = Copy(g.ColumnDefinitions); s.Rows = Copy(g.RowDefinitions); s.Places.Clear();
            foreach (var c in g.Children.OfType<Control>())
                if (Grid.GetColumn(c) == 1 && c is Border b)
                {
                    s.Places.Add((b, 1, b.Width, b.MaxHeight, b.BorderThickness));
                    b.Width = double.NaN; Grid.SetColumn(b, 0); Grid.SetRow(b, 1);
                    b.BorderThickness = new Thickness(0, b.BorderThickness.Left, 0, 0);
                }
            g.ColumnDefinitions = new ColumnDefinitions { new ColumnDefinition(GridLength.Star) };
            g.RowDefinitions = new RowDefinitions { new RowDefinition(GridLength.Star) { MinHeight = ListsMinHeight }, new RowDefinition(GridLength.Auto) };
            s.Watch = (_, e) => { if (e.Property == Visual.BoundsProperty) CapBelow(g, s); };
            g.PropertyChanged += s.Watch;
            s.Moved = true;
            CapBelow(g, s);
        }
        else if (!want && s.Moved)
        {
            if (s.Watch is not null) g.PropertyChanged -= s.Watch;
            g.ColumnDefinitions = Copy(s.Columns); g.RowDefinitions = Copy(s.Rows);
            foreach (var (c, col, w, max, t) in s.Places)
            {
                Grid.SetColumn(c, col); Grid.SetRow(c, 0);
                if (c is Border b) { b.Width = w; b.MaxHeight = max; b.BorderThickness = t; }
            }
            s.Places.Clear(); s.Moved = false;
        }
    }

    static void CapBelow(Grid g, SavedBelow s)
    {
        var cap = g.Bounds.Height > 0 ? Math.Max(0, Math.Min(g.Bounds.Height * 0.55, g.Bounds.Height - ListsMinHeight)) : double.PositiveInfinity;
        foreach (var (c, _, _, _, _) in s.Places) if (c is Border b) b.MaxHeight = cap;
    }

    public static bool GetIsPortrait(Control c) => c.GetValue(IsPortraitProperty);
    public static void SetIsPortrait(Control c, bool v) => c.SetValue(IsPortraitProperty, v);
    public static bool GetReflow(Grid g) => g.GetValue(ReflowProperty);
    public static void SetReflow(Grid g, bool v) => g.SetValue(ReflowProperty, v);
    public static GridLength GetPaneHeight(Grid g) => g.GetValue(PaneHeightProperty);
    public static void SetPaneHeight(Grid g, GridLength v) => g.SetValue(PaneHeightProperty, v);

<<<<<<< HEAD
    public const double Margin = 0.06;

    public static bool Is(Size size, bool current)
    {
        if (size.Width <= 0) return false;
        if (size.Height > size.Width * (1 + Margin)) return true;
        if (size.Height < size.Width * (1 - Margin)) return false;
        return current;
    }
=======
    public const double NarrowBelow = 700;

    public static bool Is(Size size) => size.Width > 0 && (size.Height > size.Width || size.Width < NarrowBelow);
>>>>>>> 4e2957e (WOR-0601: compact layout also for a window narrower than 700 px (Portrait.NarrowBelow); window minimum width 360 so it can get there)

    sealed class Saved
    {
        public ColumnDefinitions Columns = new();
        public RowDefinitions Rows = new();
        public List<(Control Child, int Column, int Row, int ColumnSpan, int RowSpan, Thickness? Border)> Places = new();
        public bool Stacked;
        public List<(Layoutable Child, double Width)> Widths = new();
        public List<System.IDisposable> Watched = new();
    }

    static readonly System.Collections.Generic.List<System.IDisposable> Subscriptions = [];
    static readonly ConditionalWeakTable<Grid, Saved> Kept = new();

    static Portrait()
    {
        Subscriptions.Add(IsPortraitProperty.Changed.AddClassHandler<Grid>((g, _) => Apply(g)));
        Subscriptions.Add(IsPortraitProperty.Changed.AddClassHandler<Grid>((g, _) => ApplyBelow(g)));
        Subscriptions.Add(BelowProperty.Changed.AddClassHandler<Grid>((g, _) => ApplyBelow(g)));
        Subscriptions.Add(IsPortraitProperty.Changed.AddClassHandler<Control>((c, _) => ApplyFits(c)));
        Subscriptions.Add(FitsWidthProperty.Changed.AddClassHandler<Control>((c, _) => ApplyFits(c)));
        Subscriptions.Add(ReflowProperty.Changed.AddClassHandler<Grid>((g, _) => Apply(g)));
        Subscriptions.Add(PaneHeightProperty.Changed.AddClassHandler<Grid>((g, _) => { if (Kept.TryGetValue(g, out var s) && s.Stacked) { Unstack(g, s); Stack(g, s); } }));
    }

    public static readonly AttachedProperty<bool> FitsWidthProperty =
        AvaloniaProperty.RegisterAttached<Control, Control, bool>("FitsWidth", false);
    public static bool GetFitsWidth(Control c) => c.GetValue(FitsWidthProperty);
    public static void SetFitsWidth(Control c, bool v) => c.SetValue(FitsWidthProperty, v);

    sealed class SavedScroll
    {
        public ScrollBarVisibility Horizontal, Vertical;
        public bool Applied;
    }
    static readonly ConditionalWeakTable<Control, SavedScroll> KeptScroll = new();

    static void ApplyFits(Control c)
    {
        bool want = GetFitsWidth(c) && GetIsPortrait(c);
        var s = KeptScroll.GetOrCreateValue(c);
        if (want && !s.Applied)
        {
            s.Horizontal = ScrollViewer.GetHorizontalScrollBarVisibility(c);
            s.Vertical = ScrollViewer.GetVerticalScrollBarVisibility(c);
            ScrollViewer.SetHorizontalScrollBarVisibility(c, ScrollBarVisibility.Disabled);
            if (c is ScrollViewer) ScrollViewer.SetVerticalScrollBarVisibility(c, ScrollBarVisibility.Auto);
            s.Applied = true;
        }
        else if (!want && s.Applied)
        {
            ScrollViewer.SetHorizontalScrollBarVisibility(c, s.Horizontal);
            ScrollViewer.SetVerticalScrollBarVisibility(c, s.Vertical);
            s.Applied = false;
        }
    }

    static void Apply(Grid g)
    {
        bool want = GetReflow(g) && GetIsPortrait(g);
        var s = Kept.GetOrCreateValue(g);
        if (want && !s.Stacked) Stack(g, s);
        else if (!want && s.Stacked) Unstack(g, s);
    }

    static void Stack(Grid g, Saved s)
    {
        s.Columns = Copy(g.ColumnDefinitions);
        s.Rows = Copy(g.RowDefinitions);
        s.Places.Clear();
        s.Widths.Clear();
        int rows = System.Math.Max(1, s.Rows.Count);

        var pane = new List<Control>();
        var colsIn = new Dictionary<int, SortedSet<int>>();
        foreach (var child in g.Children)
        {
            if (child is not Control c) continue;
            var thickness = c is Border b ? b.BorderThickness : (Thickness?)null;
            s.Places.Add((c, Grid.GetColumn(c), Grid.GetRow(c), Grid.GetColumnSpan(c), Grid.GetRowSpan(c), thickness));
            if (Grid.GetColumn(c) == 0 && Grid.GetColumnSpan(c) == 1) pane.Add(c);
            else if (Spreads(c))
            {
                if (!colsIn.TryGetValue(Grid.GetRow(c), out var set)) colsIn[Grid.GetRow(c)] = set = new SortedSet<int>();
                set.Add(Grid.GetColumn(c));
            }
        }
        if (pane.Count == 0) return;
        int at = rows;
        foreach (var c in pane) at = System.Math.Min(at, Grid.GetRow(c));

        int Extra(int r) => colsIn.TryGetValue(r, out var set) ? System.Math.Max(0, set.Count - 1) : 0;
        int NewRow(int r) { int n = r + (r >= at ? 1 : 0); for (int q = 0; q < r; q++) n += Extra(q); return n; }
        int Rank(Control c) => colsIn.TryGetValue(Grid.GetRow(c), out var set) ? set.TakeWhile(x => x < Grid.GetColumn(c)).Count() : 0;
        bool Shown(int r, int rank) => s.Places.Any(p => Spreads(p.Child) && p.Row == r && Rank(p.Child) == rank && p.Child.IsVisible);

        var newRows = new RowDefinitions();
        for (int r = 0; r < rows; r++)
        {
            if (r == at) newRows.Add(new RowDefinition(GetPaneHeight(g)));
            var original = s.Rows.Count > r ? s.Rows[r].Height : new GridLength(1, GridUnitType.Star);
            var height = original.IsStar ? new GridLength(original.Value * 2, GridUnitType.Star) : original;
            newRows.Add(new RowDefinition(height));
            for (int k = 1; k <= Extra(r); k++)
                newRows.Add(new RowDefinition(Shown(r, k) ? height : GridLength.Auto));
        }
        g.RowDefinitions = newRows;
        g.ColumnDefinitions = new ColumnDefinitions { new ColumnDefinition(GridLength.Star) };

        foreach (var (c, _, row, _, rowSpan, _) in s.Places)
        {
            if (pane.Contains(c))
            {
                Grid.SetColumn(c, 0); Grid.SetRow(c, at); Grid.SetRowSpan(c, 1);
                if (c is Border b && b.BorderThickness.Right > 0 && b.BorderThickness.Bottom == 0)
                    b.BorderThickness = new Thickness(0, 0, 0, b.BorderThickness.Right);
                continue;
            }
            bool spreads = Spreads(c);
            int top = NewRow(row) + (spreads ? Rank(c) : 0);
            int last = row + System.Math.Max(1, rowSpan) - 1;
            int bottom = spreads ? top : NewRow(last) + Extra(last);
            Grid.SetColumn(c, 0); Grid.SetColumnSpan(c, 1);
            Grid.SetRow(c, top); Grid.SetRowSpan(c, System.Math.Max(1, bottom - top + 1));
            if (spreads)
            {
                if (c is Border b && b.BorderThickness.Left > 0 && b.BorderThickness.Top == 0 && b.BorderThickness.Right == 0)
                    b.BorderThickness = new Thickness(0, b.BorderThickness.Left, 0, 0);
                if (c is Layoutable l && !double.IsNaN(l.Width)) { s.Widths.Add((l, l.Width)); l.Width = double.NaN; }
                if (Rank(c) > 0 || colsIn[row].Count > 1)
                    s.Watched.Add(c.GetObservable(Visual.IsVisibleProperty).Subscribe(new Watcher(() => { if (s.Stacked) { Unstack(g, s); Stack(g, s); } })));
            }
        }
        s.Stacked = true;
        g.InvalidateMeasure();
    }

    static bool Spreads(Control c) => Grid.GetColumn(c) > 0 && Grid.GetColumnSpan(c) == 1 && Grid.GetRowSpan(c) == 1;

    sealed class Watcher(System.Action then) : System.IObserver<bool>
    {
        bool _first = true;
        public void OnNext(bool value) { if (_first) { _first = false; return; } then(); }
        public void OnError(System.Exception error) { }
        public void OnCompleted() { }
    }
    static ColumnDefinitions Copy(ColumnDefinitions d)
    {
        var copy = new ColumnDefinitions();
        foreach (var c in d) copy.Add(new ColumnDefinition(c.Width) { MinWidth = c.MinWidth, MaxWidth = c.MaxWidth });
        return copy;
    }

    static RowDefinitions Copy(RowDefinitions d)
    {
        var copy = new RowDefinitions();
        foreach (var r in d) copy.Add(new RowDefinition(r.Height) { MinHeight = r.MinHeight, MaxHeight = r.MaxHeight });
        return copy;
    }

    static void Unstack(Grid g, Saved s)
    {
        g.ColumnDefinitions = Copy(s.Columns);
        g.RowDefinitions = Copy(s.Rows);
        foreach (var (c, col, row, colSpan, rowSpan, border) in s.Places)
        {
            Grid.SetColumn(c, col); Grid.SetRow(c, row);
            Grid.SetColumnSpan(c, colSpan); Grid.SetRowSpan(c, rowSpan);
            if (border is { } t && c is Border b) b.BorderThickness = t;
        }
        foreach (var (l, w) in s.Widths) l.Width = w;
        s.Widths.Clear();
        foreach (var d in s.Watched) d.Dispose();
        s.Watched.Clear();
        s.Places.Clear();
        s.Stacked = false;
        g.InvalidateMeasure();
    }
}
