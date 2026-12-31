using System.Globalization;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Layout;
using Avalonia.VisualTree;
using Darg.Desktop.ViewModels;

namespace Darg.Desktop.Views;
public sealed record OverflowEntry(Control Child, string Name, int NewCount, string NewTip, bool IsShown, Action Pick);

public sealed class OverflowTabsPanel : Panel
{
    public static readonly StyledProperty<double> GapProperty = AvaloniaProperty.Register<OverflowTabsPanel, double>(nameof(Gap), 4);
    public double Gap { get => GetValue(GapProperty); set => SetValue(GapProperty, value); }

    static OverflowTabsPanel() => AffectsMeasure<OverflowTabsPanel>(GapProperty);

    readonly HashSet<BoardTab> _hooked = [];
    readonly HashSet<Control> _hookedKids = [];
    HashSet<Control> _shown = [];

    public const double MinPicked = 64;
    public double PickedWidth { get; private set; }

    public List<OverflowEntry> HiddenEntries { get; private set; } = [];
    public List<BoardTab> Hidden => HiddenEntries.Select(e => e.Child.DataContext).OfType<BoardTab>().ToList();
    OverflowEntry? EntryOf(Control c)
    {
        if (c.DataContext is BoardTab t) return new(c, t.Name, t.NewCount, t.NewTip, t.IsShown, () => t.PickCommand.Execute(null));
        if (c is ListBoxItem item && item.DataContext is ProjectViewModel p)
            return new(c, p.Name, p.Board?.NewAttention ?? 0, p.Board?.NewAttentionTip ?? "", item.IsSelected, () =>
            {
                if (item.FindAncestorOfType<ListBox>() is { } box && box.IndexFromContainer(item) is var i and >= 0) box.SelectedIndex = i;
            });
        return null;
    }

    void Hook()
    {
        var now = Children.OfType<Control>().Select(c => c.DataContext).OfType<BoardTab>().ToHashSet();
        foreach (var t in _hooked.Where(t => !now.Contains(t)).ToList()) { t.PropertyChanged -= OnTab; _hooked.Remove(t); }
        foreach (var t in now) if (_hooked.Add(t)) t.PropertyChanged += OnTab;
        var kids = Children.OfType<ListBoxItem>().ToHashSet<Control>();
        foreach (var k in _hookedKids.Where(k => !kids.Contains(k)).ToList()) { k.PropertyChanged -= OnKid; _hookedKids.Remove(k); }
        foreach (var k in kids) if (_hookedKids.Add(k)) k.PropertyChanged += OnKid;
    }

    void OnKid(object? s, AvaloniaPropertyChangedEventArgs e)
    {
        if (e.Property == ListBoxItem.IsSelectedProperty) InvalidateMeasure();
    }

    void OnTab(object? s, System.ComponentModel.PropertyChangedEventArgs e)
    {
        if (e.PropertyName is nameof(BoardTab.IsShown) or nameof(BoardTab.NewCount)) InvalidateMeasure();
    }
    protected override Size MeasureOverride(Size available)
    {
        Hook();
        var kids = Children.OfType<Control>().ToList();
        foreach (var k in kids) k.Measure(new Size(double.PositiveInfinity, available.Height));
        var total = kids.Sum(k => k.DesiredSize.Width) + Gap * Math.Max(0, kids.Count - 1);
        _shown = [];
        PickedWidth = kids.FirstOrDefault(k => EntryOf(k)?.IsShown == true)?.DesiredSize.Width ?? 0;
        if (double.IsInfinity(available.Width) || total <= available.Width)
        {
            _shown = kids.ToHashSet();
        }
        else
        {
            var used = 0.0;
            bool Take(Control k, bool force)
            {
                var need = k.DesiredSize.Width + (_shown.Count > 0 ? Gap : 0);
                if (!force && used + need > available.Width) return false;
                used += need; _shown.Add(k);
                return true;
            }
            var first = true;
            foreach (var k in kids.Where(k => EntryOf(k)?.IsShown == true))
            {
                var fits = used + k.DesiredSize.Width <= available.Width;
                if (!Take(k, first)) break;
                if (first && !fits)
                    k.Measure(new Size(Math.Max(available.Width, Math.Min(k.DesiredSize.Width, MinPicked)), available.Height));
                first = false;
            }
            foreach (var k in kids.Where(k => EntryOf(k)?.IsShown != true)) if (!Take(k, false)) break;
        }
        HiddenEntries = kids.Where(k => !_shown.Contains(k)).Select(EntryOf).OfType<OverflowEntry>().ToList();
        var shown = kids.Where(_shown.Contains).ToList();
        return new Size(shown.Sum(k => k.DesiredSize.Width) + Gap * Math.Max(0, shown.Count - 1),
            kids.Count == 0 ? 0 : kids.Max(k => k.DesiredSize.Height));
    }

    protected override Size ArrangeOverride(Size finalSize)
    {
        var x = 0.0;
        foreach (var k in Children.OfType<Control>())
        {
            if (_shown.Contains(k))
            {
                var w = Math.Min(k.DesiredSize.Width, Math.Max(0, finalSize.Width - x));
                k.IsHitTestVisible = true;
                k.Arrange(new Rect(x, 0, w, finalSize.Height));
                x += w + Gap;
            }
            else { k.IsHitTestVisible = false; k.Arrange(new Rect(-100000, 0, k.DesiredSize.Width, finalSize.Height)); }
        }
        return finalSize;
    }
}

public sealed class OverflowRow : Panel
{
    const double Gap = 6;
    const double Floor = 120;
    public static readonly StyledProperty<double> ReserveProperty = AvaloniaProperty.Register<OverflowRow, double>(nameof(Reserve), 0);
    public double Reserve { get => GetValue(ReserveProperty); set => SetValue(ReserveProperty, value); }

    string _what = "boards";
    public string What
    {
        get => _what;
        set
        {
            if (value == _what) return;
            _what = value;
            Children.Remove(More);
            More = MakeMore();
            Children.Add(More);
        }
    }

    public ItemsControl? Items { get; set; }
    public Button? Lead { get; set; }
    bool _leadIn;
    bool LeadThere => Lead is { IsVisible: true };
    public OverflowTabsPanel? TabsPanel => Items?.ItemsPanelRoot as OverflowTabsPanel;
    public Button More { get; private set; }
    readonly MenuFlyout _menu = new();

    Button MakeMore()
    {
        var more = new Button { Classes = { "chip" }, Margin = new Thickness(0), Padding = new Thickness(12, 4), FontSize = 13, VerticalAlignment = VerticalAlignment.Center, IsVisible = false };
        more.Name = "More" + char.ToUpperInvariant(_what[0]) + _what[1..];
        Avalonia.Automation.AutomationProperties.SetName(more, "More " + _what);
        more.Flyout = _menu;
        ToolTip.SetTip(more, $"The {_what} that don't fit in the row. Pick one to show it.");
        MoreText = "";
        MoreFresh = 0;
        return more;
    }

    public OverflowRow()
    {
        More = MakeMore();
        _menu.Opening += (_, _) => FillMenu();
        Children.Add(More);
    }
    void FillMenu()
    {
        var hidden = TabsPanel?.HiddenEntries ?? [];
        var lead = LeadThere && !_leadIn ? Lead : null;
        var keys = new List<object>();
        if (lead is not null) keys.Add((lead.Content as string ?? "", 0, (object?)null));
        keys.AddRange(hidden.Select(t => (object)(t.Name, t.NewCount, (object?)t.Child)));
        if (_menu.Items.OfType<MenuItem>().Select(m => m.Tag).SequenceEqual(keys)) return;
        _menu.Items.Clear();
        if (lead is not null) _menu.Items.Add(new MenuItem { Header = lead.Content as string, Tag = keys[0], Command = lead.Command });
        foreach (var tab in hidden)
        {
            object header = tab.NewCount > 0 ? WithPip(tab.Name, tab.NewCount, tab.NewTip) : tab.Name;
            var item = new MenuItem { Header = header, Tag = (tab.Name, tab.NewCount, (object?)tab.Child) };
            var pick = tab.Pick;
            item.Click += (_, _) => pick();
            _menu.Items.Add(item);
        }
    }
    static StackPanel WithPip(string text, int count, string tip)
    {
        var pip = new Border { Classes = { "freshpip" }, Child = new TextBlock { Text = count.ToString(CultureInfo.InvariantCulture) } };
        ToolTip.SetTip(pip, tip);
        return new StackPanel { Orientation = Orientation.Horizontal, Spacing = 6, Children = { new TextBlock { Text = text, VerticalAlignment = VerticalAlignment.Center }, pip } };
    }

    bool _compact;
    double _fullWidth;
    void SetMore(int n, int fresh)
    {
        var text = _compact ? $"▾ {n}" : $"▾ {n} more";
        if (text == MoreText && fresh == MoreFresh) return;
        MoreText = text;
        MoreFresh = fresh;
        More.Content = fresh > 0
            ? WithPip(MoreText, fresh, fresh == 1 ? "1 card new in For Human Attention, on a board in this list" : $"{fresh} cards new in For Human Attention, on boards in this list")
            : MoreText;
    }
    public string MoreText { get; private set; } = "";
    public int MoreFresh { get; private set; }

    protected override Size MeasureOverride(Size available)
    {
        Items ??= Children.OfType<ItemsControl>().FirstOrDefault();
        if (Lead is null && Children.OfType<Button>().FirstOrDefault(b => b != More) is { } lead)
        {
            Lead = lead;
            lead.Classes.CollectionChanged += (_, _) => InvalidateMeasure();
            lead.PropertyChanged += (_, e) => { if (e.Property == IsVisibleProperty) InvalidateMeasure(); };
        }
        if (Items is null) return default;
        var w = double.IsInfinity(available.Width) ? available.Width : Math.Max(Math.Max(0, available.Width - Reserve), Math.Min(available.Width, Floor));
        Lead?.Measure(new Size(double.PositiveInfinity, available.Height));
        _leadIn = LeadThere;
        var lw = _leadIn ? Lead!.DesiredSize.Width + Gap : 0;
        Items.Measure(new Size(Math.Max(0, w - lw), available.Height));
        var hidden = TabsPanel?.HiddenEntries.Count ?? 0;
        if (hidden == 0) { More.IsVisible = false; return new Size(lw + Items.DesiredSize.Width, Math.Max(Items.DesiredSize.Height, _leadIn ? Lead!.DesiredSize.Height : 0)); }
        if (_leadIn && !Lead!.Classes.Contains("all")) { _leadIn = false; lw = 0; }
        var extra = LeadThere && !_leadIn ? 1 : 0;
        var all = (Items.ItemsSource is System.Collections.ICollection c ? c.Count : hidden) + extra;
        More.IsVisible = true;
        SetMore(all, TabsPanel?.HiddenEntries.Sum(t => t.NewCount) ?? 0);
        More.Measure(new Size(double.PositiveInfinity, available.Height));
        if (!_compact) _fullWidth = More.DesiredSize.Width;
        var picked = TabsPanel?.PickedWidth ?? 0;
        var wantCompact = picked > w - lw - _fullWidth - Gap;
        if (wantCompact != _compact)
        {
            _compact = wantCompact;
            SetMore(all, TabsPanel?.HiddenEntries.Sum(t => t.NewCount) ?? 0);
            More.Measure(new Size(double.PositiveInfinity, available.Height));
            if (!_compact) _fullWidth = More.DesiredSize.Width;
        }
        var mw = More.DesiredSize.Width;
        Items.Measure(new Size(Math.Max(Math.Max(0, w - lw - mw - Gap), Math.Min(picked, OverflowTabsPanel.MinPicked)), available.Height));
        hidden = TabsPanel?.HiddenEntries.Count ?? hidden;
        SetMore(hidden + extra, TabsPanel?.HiddenEntries.Sum(t => t.NewCount) ?? 0);
        More.Measure(new Size(double.PositiveInfinity, available.Height));
        FillMenu();
        return new Size(lw + Items.DesiredSize.Width + Gap + More.DesiredSize.Width, Math.Max(Items.DesiredSize.Height, More.DesiredSize.Height));
    }

    protected override Size ArrangeOverride(Size finalSize)
    {
        if (Items is null) return finalSize;
        var x = 0.0;
        if (Lead is not null)
        {
            Lead.IsHitTestVisible = _leadIn;
            if (_leadIn) { Lead.Arrange(new Rect(0, 0, Lead.DesiredSize.Width, finalSize.Height)); x = Lead.DesiredSize.Width + Gap; }
            else Lead.Arrange(new Rect(-100000, 0, Lead.DesiredSize.Width, finalSize.Height));
        }
        var iw = Items.DesiredSize.Width;
        Items.Arrange(new Rect(x, 0, iw, finalSize.Height));
        if (More.IsVisible)
        {
            More.Arrange(new Rect(x + iw + Gap, 0, More.DesiredSize.Width, finalSize.Height));
        }
        else More.Arrange(default);
        return finalSize;
    }
}
