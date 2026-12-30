using System.Collections.Generic;
using System.Runtime.CompilerServices;
using Avalonia;
using Avalonia.Controls;

namespace Darg.Desktop.Views;

public static class Portrait
{
    public static readonly AttachedProperty<bool> IsPortraitProperty =
        AvaloniaProperty.RegisterAttached<Control, Control, bool>("IsPortrait", false, inherits: true);

    public static readonly AttachedProperty<bool> ReflowProperty =
        AvaloniaProperty.RegisterAttached<Grid, Grid, bool>("Reflow", false);

    public static readonly AttachedProperty<GridLength> PaneHeightProperty =
        AvaloniaProperty.RegisterAttached<Grid, Grid, GridLength>("PaneHeight", new GridLength(1, GridUnitType.Star));

    public static bool GetIsPortrait(Control c) => c.GetValue(IsPortraitProperty);
    public static void SetIsPortrait(Control c, bool v) => c.SetValue(IsPortraitProperty, v);
    public static bool GetReflow(Grid g) => g.GetValue(ReflowProperty);
    public static void SetReflow(Grid g, bool v) => g.SetValue(ReflowProperty, v);
    public static GridLength GetPaneHeight(Grid g) => g.GetValue(PaneHeightProperty);
    public static void SetPaneHeight(Grid g, GridLength v) => g.SetValue(PaneHeightProperty, v);

    public static bool Is(Size size) => size.Width > 0 && size.Height > size.Width;

    sealed class Saved
    {
        public ColumnDefinitions Columns = new();
        public RowDefinitions Rows = new();
        public List<(Control Child, int Column, int Row, int ColumnSpan, int RowSpan, Thickness? Border)> Places = new();
        public bool Stacked;
    }

    static readonly System.Collections.Generic.List<System.IDisposable> Subscriptions = [];
    static readonly ConditionalWeakTable<Grid, Saved> Kept = new();

    static Portrait()
    {
        Subscriptions.Add(IsPortraitProperty.Changed.AddClassHandler<Grid>((g, _) => Apply(g)));
        Subscriptions.Add(ReflowProperty.Changed.AddClassHandler<Grid>((g, _) => Apply(g)));
        Subscriptions.Add(PaneHeightProperty.Changed.AddClassHandler<Grid>((g, _) => { if (Kept.TryGetValue(g, out var s) && s.Stacked) { Unstack(g, s); Stack(g, s); } }));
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
        int rows = System.Math.Max(1, s.Rows.Count);

        var pane = new List<Control>();
        foreach (var child in g.Children)
        {
            if (child is not Control c) continue;
            var thickness = c is Border b ? b.BorderThickness : (Thickness?)null;
            s.Places.Add((c, Grid.GetColumn(c), Grid.GetRow(c), Grid.GetColumnSpan(c), Grid.GetRowSpan(c), thickness));
            if (Grid.GetColumn(c) == 0 && Grid.GetColumnSpan(c) == 1) pane.Add(c);
        }
        if (pane.Count == 0) return;
        int at = rows;
        foreach (var c in pane) at = System.Math.Min(at, Grid.GetRow(c));

        var newRows = new RowDefinitions();
        for (int r = 0; r < rows; r++)
        {
            if (r == at) newRows.Add(new RowDefinition(GetPaneHeight(g)));
            var original = s.Rows.Count > r ? s.Rows[r].Height : new GridLength(1, GridUnitType.Star);
            newRows.Add(new RowDefinition(original.IsStar ? new GridLength(original.Value * 2, GridUnitType.Star) : original));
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
            int top = row >= at ? row + 1 : row;
            int span = row < at && row + rowSpan > at ? rowSpan + 1 : rowSpan;
            Grid.SetColumn(c, 0); Grid.SetColumnSpan(c, 1);
            Grid.SetRow(c, top); Grid.SetRowSpan(c, span);
        }
        s.Stacked = true;
        g.InvalidateMeasure();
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
        s.Places.Clear();
        s.Stacked = false;
        g.InvalidateMeasure();
    }
}
