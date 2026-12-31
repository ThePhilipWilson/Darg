using System;
using System.Collections.Generic;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Layout;

namespace Darg.Desktop.Views;

public sealed class PortraitFlow : Panel
{
    public static readonly StyledProperty<double> SpacingProperty =
        AvaloniaProperty.Register<PortraitFlow, double>(nameof(Spacing));
    public static readonly StyledProperty<double> LineSpacingProperty =
        AvaloniaProperty.Register<PortraitFlow, double>(nameof(LineSpacing));
    public static readonly StyledProperty<double> LineHeightProperty =
        AvaloniaProperty.Register<PortraitFlow, double>(nameof(LineHeight), double.NaN);

    public static readonly StyledProperty<bool> FillWidthProperty =
        AvaloniaProperty.Register<PortraitFlow, bool>(nameof(FillWidth));
    public bool FillWidth { get => GetValue(FillWidthProperty); set => SetValue(FillWidthProperty, value); }

    public static readonly StyledProperty<double> ItemWidthProperty =
        AvaloniaProperty.Register<PortraitFlow, double>(nameof(ItemWidth), double.NaN);
    public double ItemWidth { get => GetValue(ItemWidthProperty); set => SetValue(ItemWidthProperty, value); }

    public double Spacing { get => GetValue(SpacingProperty); set => SetValue(SpacingProperty, value); }
    public double LineSpacing { get => GetValue(LineSpacingProperty); set => SetValue(LineSpacingProperty, value); }
    public double LineHeight { get => GetValue(LineHeightProperty); set => SetValue(LineHeightProperty, value); }

    static PortraitFlow()
    {
        AffectsMeasure<PortraitFlow>(ItemWidthProperty, FillWidthProperty, SpacingProperty, LineSpacingProperty, LineHeightProperty, Portrait.IsPortraitProperty);
        AffectsArrange<PortraitFlow>(SpacingProperty, LineSpacingProperty, LineHeightProperty);
    }

    bool Wraps => Portrait.GetIsPortrait(this);

    readonly List<(int From, int To, double Height)> _lines = new();

    protected override Size MeasureOverride(Size availableSize)
    {
        _lines.Clear();
        var kids = Children;
        if (!Wraps || double.IsInfinity(availableSize.Width))
        {
            double w = 0, h = 0; int shown = 0;
            foreach (var c in kids)
            {
                if (!c.IsVisible) continue;
                c.Measure(new Size(double.PositiveInfinity, availableSize.Height));
                w += c.DesiredSize.Width + (shown++ > 0 ? Spacing : 0);
                h = Math.Max(h, c.DesiredSize.Height);
            }
            _lines.Add((0, kids.Count, h));
            return new Size(w, h);
        }

        double maxW = availableSize.Width, lineW = 0, lineH = 0, total = 0, widest = 0;
        int start = 0, inLine = 0;
        double height = double.IsNaN(LineHeight) ? availableSize.Height : LineHeight;
        void Close(int end)
        {
            if (inLine == 0) return;
            double h = double.IsNaN(LineHeight) ? lineH : LineHeight;
            _lines.Add((start, end, h));
            total += (total > 0 ? LineSpacing : 0) + h;
            widest = Math.Max(widest, lineW);
            lineW = 0; lineH = 0; inLine = 0;
        }
        for (int i = 0; i < kids.Count; i++)
        {
            var c = kids[i];
            if (!c.IsVisible) continue;
            c.Measure(new Size(double.IsNaN(ItemWidth) ? maxW : Math.Min(ItemWidth, maxW), double.IsNaN(LineHeight) ? double.PositiveInfinity : height));
            double w = FillWidth ? maxW : double.IsNaN(ItemWidth) ? Math.Min(c.DesiredSize.Width, maxW) : Math.Min(ItemWidth, maxW);
            if (inLine > 0 && lineW + Spacing + w > maxW + 0.5) { Close(i); start = i; }
            if (inLine == 0) start = i;
            lineW += (inLine > 0 ? Spacing : 0) + w;
            lineH = Math.Max(lineH, c.DesiredSize.Height);
            inLine++;
        }
        Close(kids.Count);
        return new Size(Math.Min(maxW, widest), total);
    }

    protected override Size ArrangeOverride(Size finalSize)
    {
        var kids = Children;
        if (!Wraps)
        {
            double x = 0; bool first = true;
            foreach (var c in kids)
            {
                if (!c.IsVisible) continue;
                if (!first) x += Spacing;
                first = false;
                c.Arrange(new Rect(x, 0, c.DesiredSize.Width, finalSize.Height));
                x += c.DesiredSize.Width;
            }
            return finalSize;
        }

        double y = 0;
        foreach (var (from, to, h) in _lines)
        {
            double x = 0;
            for (int i = from; i < to && i < kids.Count; i++)
            {
                var c = kids[i];
                if (!c.IsVisible) continue;
                double w = FillWidth ? finalSize.Width : double.IsNaN(ItemWidth) ? Math.Min(c.DesiredSize.Width, finalSize.Width) : Math.Min(ItemWidth, finalSize.Width);
                c.Arrange(new Rect(x, y, w, h));
                x += w + Spacing;
            }
            y += h + LineSpacing;
        }
        return finalSize;
    }
}
