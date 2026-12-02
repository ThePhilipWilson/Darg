using Avalonia;
using Avalonia.Controls;
using Avalonia.Layout;
using Darg.Desktop.ViewModels;

namespace Darg.Desktop.Views;

/// <summary>The label chips' panel (WOR-0269): one row of the chips that fit, in order, the rest left off and counted in
/// <see cref="Hidden"/>; or, <see cref="Expanded"/>, every chip, wrapped onto as many rows as they need.</summary>
public sealed class ChipRowPanel : Panel
{
    readonly HashSet<LabelChip> _hooked = [];
    HashSet<Control> _shown = [];
    bool _expanded;

    public bool Expanded { get => _expanded; set { if (_expanded == value) return; _expanded = value; InvalidateMeasure(); } }

    /// <summary>The chips left off the row at the last measure, in order.</summary>
    public List<LabelChip> Hidden { get; private set; } = [];

    /// <summary>A chip's mode changed: its owner counts the picked ones among the hidden.</summary>
    public event Action? ChipChanged;

    static LabelChip? ChipOf(Control c) => c.DataContext as LabelChip;

    void Hook()
    {
        var now = Children.OfType<Control>().Select(ChipOf).OfType<LabelChip>().ToHashSet();
        foreach (var c in _hooked.Where(c => !now.Contains(c)).ToList()) { c.PropertyChanged -= OnChip; _hooked.Remove(c); }
        foreach (var c in now) if (_hooked.Add(c)) c.PropertyChanged += OnChip;
    }

    void OnChip(object? s, System.ComponentModel.PropertyChangedEventArgs e)
    {
        if (e.PropertyName == nameof(LabelChip.Mode)) ChipChanged?.Invoke();
    }

    // Each chip's right and bottom margin (Button.chip) is its gap, so the panel adds none.
    protected override Size MeasureOverride(Size available)
    {
        Hook();
        var kids = Children.OfType<Control>().ToList();
        foreach (var k in kids) k.Measure(new Size(double.PositiveInfinity, double.PositiveInfinity));
        _shown = [];
        if (kids.Count == 0) { Hidden = []; return default; }
        double width, height;
        if (_expanded || double.IsInfinity(available.Width))
        {
            _shown = kids.ToHashSet();
            (width, height) = Wrap(kids, available.Width, null);
        }
        else
        {
            var used = 0.0;
            foreach (var k in kids)
            {
                // the first always, cut short if it must be, so the row never stands empty
                if (_shown.Count > 0 && used + k.DesiredSize.Width > available.Width) break;
                used += k.DesiredSize.Width; _shown.Add(k);
            }
            width = Math.Min(used, available.Width);
            height = _shown.Max(k => k.DesiredSize.Height);
        }
        Hidden = kids.Where(k => !_shown.Contains(k)).Select(ChipOf).OfType<LabelChip>().ToList();
        return new Size(width, height);
    }

    /// <summary>Lays the chips out left to right, a new row when one won't fit; arranges them when <paramref name="arrange"/>
    /// is set. Answers the widest row and the total height.</summary>
    static (double Width, double Height) Wrap(List<Control> kids, double room, Action<Control, Rect>? arrange)
    {
        double x = 0, y = 0, row = 0, widest = 0;
        foreach (var k in kids)
        {
            var s = k.DesiredSize;
            if (x > 0 && x + s.Width > room) { y += row; x = 0; row = 0; }
            arrange?.Invoke(k, new Rect(x, y, Math.Min(s.Width, double.IsInfinity(room) ? s.Width : room), s.Height));
            x += s.Width; row = Math.Max(row, s.Height); widest = Math.Max(widest, x);
        }
        return (double.IsInfinity(room) ? widest : Math.Min(widest, room), y + row);
    }

    protected override Size ArrangeOverride(Size finalSize)
    {
        var kids = Children.OfType<Control>().ToList();
        if (_expanded)
        {
            foreach (var k in kids) k.IsHitTestVisible = true;
            Wrap(kids, finalSize.Width, (k, r) => k.Arrange(r));
            return finalSize;
        }
        var x = 0.0;
        foreach (var k in kids)
        {
            if (_shown.Contains(k))
            {
                var w = Math.Min(k.DesiredSize.Width, Math.Max(0, finalSize.Width - x));
                k.IsHitTestVisible = true;
                k.Arrange(new Rect(x, 0, w, k.DesiredSize.Height));
                x += w;
            }
            else { k.IsHitTestVisible = false; k.Arrange(new Rect(-100000, 0, k.DesiredSize.Width, k.DesiredSize.Height)); }
        }
        return finalSize;
    }
}

/// <summary>The board's label chips on one row (WOR-0269): when they don't all fit, the row ends in a "… see n more"
/// chip that opens the bar out to every chip, wrapped, and then reads "see less". The chips themselves are the same
/// either way, so a click (any of these) and a double-click (must have) filter as before.</summary>
public sealed class ChipRow : Panel
{
    public ItemsControl? Items { get; set; }
    public ChipRowPanel? ChipsPanel => Items?.ItemsPanelRoot as ChipRowPanel;
    ChipRowPanel? _hooked;

    public Button More { get; } = new() { Classes = { "chip", "more" }, VerticalAlignment = VerticalAlignment.Top, IsVisible = false };

    /// <summary>The bar is opened out to every chip. Kept while the view lives, not saved.</summary>
    public bool Expanded { get; private set; }

    public ChipRow()
    {
        More.Name = "MoreLabels";
        Avalonia.Automation.AutomationProperties.SetName(More, "More labels");
        More.Click += (_, _) => Toggle();
        Children.Add(More);
    }

    public void Toggle()
    {
        Expanded = !Expanded;
        InvalidateMeasure();
    }

    string MoreText(int hidden, int picked) =>
        Expanded ? "see less" : picked > 0 ? $"… see {hidden} more ({picked} on)" : $"… see {hidden} more";

    protected override Size MeasureOverride(Size available)
    {
        Items ??= Children.OfType<ItemsControl>().FirstOrDefault();
        if (Items is null) return default;
        if (ChipsPanel is { } p && p != _hooked)
        {
            if (_hooked is not null) _hooked.ChipChanged -= InvalidateMeasure;
            (_hooked = p).ChipChanged += InvalidateMeasure;
        }
        var w = available.Width;
        // first, does everything fit on one row as it is? Then no control at all, opened out or not.
        if (ChipsPanel is { } first) first.Expanded = false;
        Items.Measure(new Size(w, available.Height));
        var hidden = ChipsPanel?.Hidden.Count ?? 0;
        if (hidden == 0)
        {
            More.IsVisible = false;
            return Items.DesiredSize;
        }
        // the control takes its place at the end of the row (as wide as its widest wording), the chips fit what's left
        var all = Items.ItemsSource is System.Collections.ICollection c ? c.Count : hidden;
        More.IsVisible = true;
        More.Content = MoreText(all, all);
        More.Measure(new Size(double.PositiveInfinity, available.Height));
        var room = Math.Max(0, w - More.DesiredSize.Width);
        if (ChipsPanel is { } panel) panel.Expanded = Expanded;
        Items.Measure(new Size(room, available.Height));
        var left = ChipsPanel?.Hidden ?? [];
        More.Content = MoreText(left.Count, left.Count(l => l.IsOn));
        ToolTip.SetTip(More, Expanded ? "Back to one row of labels" : "Show every label, wrapped onto more rows");
        More.Measure(new Size(double.PositiveInfinity, available.Height));
        return new Size(Items.DesiredSize.Width + More.DesiredSize.Width, Math.Max(Items.DesiredSize.Height, More.DesiredSize.Height));
    }

    protected override Size ArrangeOverride(Size finalSize)
    {
        if (Items is null) return finalSize;
        var iw = Items.DesiredSize.Width;
        Items.Arrange(new Rect(0, 0, iw, Items.DesiredSize.Height));
        if (More.IsVisible) More.Arrange(new Rect(iw, 0, More.DesiredSize.Width, More.DesiredSize.Height));
        else More.Arrange(default);
        return finalSize;
    }
}
