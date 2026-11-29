using System.Collections.Specialized;
using System.Runtime.CompilerServices;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Layout;
using Avalonia.VisualTree;

namespace Darg.Desktop.Views;

/// <summary>The panel of every transcript (the Agents view, Fettle, a planner's chat; WOR-0230): builds only the
/// entries on screen and a half screen either side, as Avalonia's VirtualizingStackPanel does, but places each entry
/// by the heights of the entries above it, measured ones as measured and the rest guessed, so the first entry is
/// always at the top of the list. VirtualizingStackPanel keeps the positions it guessed and walks up from them by
/// measured heights, so in a transcript of short replies and tall tool results, scrolling up to the start reached the
/// first entry with blank space above it (226,513 px of it in the test), then threw the view forward.
/// Each entry's height is kept against the entry itself (for the width it was measured at), so a guess is replaced
/// once and an agent shown again starts from its known heights. When a guess above the view is replaced, everything
/// below moves; the scroll presenter's anchoring (the entries on screen are its candidates, as with
/// VirtualizingStackPanel) moves the offset with it, so what is on screen stays put.</summary>
public sealed class TranscriptPanel : VirtualizingPanel
{
    const double Guess = 60; // an entry's height before any has been measured
    const double Buffer = 0.5; // screens built above and below the view

    static readonly object OwnContainer = new();
    static readonly AttachedProperty<object?> RecycleKeyProperty =
        AvaloniaProperty.RegisterAttached<TranscriptPanel, Control, object?>("RecycleKey");

    sealed class Measured { public double Width, Height; }
    readonly ConditionalWeakTable<object, Measured> _heights = new();
    readonly Dictionary<object, Stack<Control>> _pool = new();
    List<Control?> _built = new(); // entries _first.. in order; null: to build again (its item was replaced)
    readonly List<double> _tops = new(); // each built entry's top, as of the last measure
    int _first;
    double _builtTop, _builtBottom; // the span the built entries cover
    Rect _viewport;
    IScrollAnchorProvider? _anchors;

    public TranscriptPanel()
    {
        EffectiveViewportChanged += OnViewportChanged;
        LayoutUpdated += (_, _) => Placing = false;
    }

    /// <summary>True from a transcript placing its entries until that layout pass ends: a change of the scroll
    /// offset meanwhile is the scroll presenter keeping what is on screen in place, not the person scrolling
    /// (<see cref="StickToBottom"/>). UI thread only.</summary>
    public static bool Placing { get; private set; }

    protected override void OnAttachedToVisualTree(VisualTreeAttachmentEventArgs e)
    {
        base.OnAttachedToVisualTree(e);
        _anchors = this.FindAncestorOfType<IScrollAnchorProvider>();
    }

    protected override void OnDetachedFromVisualTree(VisualTreeAttachmentEventArgs e)
    {
        base.OnDetachedFromVisualTree(e);
        _anchors = null;
    }

    void OnViewportChanged(object? sender, EffectiveViewportChangedEventArgs e)
    {
        var vp = e.EffectiveViewport.Intersect(new Rect(Bounds.Size));
        if (vp.Width <= 0 || vp.Height <= 0) return; // hidden or scrolled off: keep what is built for when it shows again
        var taller = vp.Height > _viewport.Height + 1;
        _viewport = vp;
        var n = Items.Count;
        if (_built.Count == 0 || taller
            || vp.Top < _builtTop - 0.5 && _first > 0
            || vp.Bottom > _builtBottom + 0.5 && _first + _built.Count < n
            || vp.Bottom < _builtTop || vp.Top > _builtBottom)
            InvalidateMeasure();
    }

    protected override Size MeasureOverride(Size availableSize)
    {
        var items = Items;
        var n = items.Count;
        if (n == 0)
        {
            RecycleAll(removed: false);
            _builtTop = _builtBottom = 0;
            return default;
        }
        var width = availableSize.Width;

        // every entry's height: measured at this width, else measured at another, else the average of the measured
        var heights = new double[n];
        double sum = 0, staleSum = 0;
        int count = 0, staleCount = 0;
        for (var i = 0; i < n; i++)
        {
            if (items[i] is { } item && !item.GetType().IsValueType && _heights.TryGetValue(item, out var m))
            {
                heights[i] = m.Height;
                if (m.Width == width) { sum += m.Height; count++; }
                else { staleSum += m.Height; staleCount++; }
            }
            else heights[i] = double.NaN;
        }
        var guess = count > 0 ? sum / count : staleCount > 0 ? staleSum / staleCount : Guess;
        if (guess <= 0) guess = Guess;

        // the extended view: half a screen either side (just the top entry before the view is known)
        var start = Math.Max(0, _viewport.Top - _viewport.Height * Buffer);
        var end = _viewport.Height > 0 ? _viewport.Bottom + _viewport.Height * Buffer : start;

        var old = _built;
        var oldFirst = _first;
        double widest = 0;
        Control Build(int index)
        {
            var k = index - oldFirst;
            Control? e = null;
            if (k >= 0 && k < old.Count && old[k] is { } kept) { e = kept; old[k] = null; }
            e ??= Make(items[index], index);
            e.Measure(new Size(width, double.PositiveInfinity));
            var h = e.DesiredSize.Height;
            if (items[index] is { } item && !item.GetType().IsValueType)
            {
                var m = _heights.GetOrCreateValue(item);
                m.Width = width;
                m.Height = h;
            }
            heights[index] = h;
            widest = Math.Max(widest, e.DesiredSize.Width);
            return e;
        }

        // What to build is chosen in the frame the entries were last drawn in: from an entry on screen, by measured
        // heights both ways. Guessed heights above it would move with every measure (a pixel off the average is
        // 490 px at 490 entries), so the stretch picked by them and the screen would part, and the entry the scroll
        // presenter anchors on could be recycled, throwing the view. With nothing built on screen (shown afresh,
        // or the thumb dragged far) it goes by the heights above, guesses and all.
        var anchor = -1;
        double anchorTop = 0;
        for (var k = 0; k < old.Count && k < _tops.Count; k++)
        {
            if (old[k] is not { } c || oldFirst + k >= n) continue;
            if (_tops[k] + c.DesiredSize.Height > _viewport.Top && _tops[k] < _viewport.Bottom && _viewport.Height > 0)
            {
                anchor = oldFirst + k;
                anchorTop = _tops[k];
                break;
            }
        }

        var built = new List<Control?>();
        int first, last;
        if (anchor >= 0)
        {
            var u = anchorTop;
            var index = anchor;
            do { var e = Build(index); built.Add(e); u += e.DesiredSize.Height; index++; } while (u < end && index < n);
            last = index - 1;
            u = anchorTop;
            index = anchor - 1;
            var above = new List<Control?>();
            while (u > start && index >= 0) { var e = Build(index); above.Add(e); u -= e.DesiredSize.Height; index--; }
            first = index + 1;
            above.Reverse();
            built.InsertRange(0, above);
        }
        else
        {
            first = 0;
            double top = 0;
            while (first < n - 1)
            {
                var h = double.IsNaN(heights[first]) ? guess : heights[first];
                if (top + h > start) break;
                top += h;
                first++;
            }
            for (var k = 0; k < old.Count && oldFirst + k < first; k++) // free them first, to be reused below
                if (old[k] is { } c) { Recycle(c, removed: false); old[k] = null; }
            var u = top;
            var index = first;
            do { var e = Build(index); built.Add(e); u += e.DesiredSize.Height; index++; } while (u < end && index < n);
            last = index - 1;
        }

        foreach (var c in old)
            if (c is not null) Recycle(c, removed: false);
        _built = built;
        _first = first;

        // then placed from the top of the list, so the first entry is always at 0: what was built moves by however
        // far the guesses above it were out, all together, and the presenter's anchoring moves the offset with it
        double y = 0;
        for (var i = 0; i < first; i++) y += double.IsNaN(heights[i]) ? guess : heights[i];
        _builtTop = y;
        _tops.Clear();
        for (var i = first; i <= last; i++)
        {
            _tops.Add(y);
            y += heights[i];
        }
        _builtBottom = y;
        for (var i = last + 1; i < n; i++) y += double.IsNaN(heights[i]) ? guess : heights[i];
        return new Size(widest, y);
    }

    protected override Size ArrangeOverride(Size finalSize)
    {
        Placing = true;
        for (var k = 0; k < _built.Count; k++)
        {
            if (_built[k] is not { } e) continue;
            var rect = new Rect(0, _tops[k], finalSize.Width, e.DesiredSize.Height);
            e.Arrange(rect);
            // every built entry is a candidate, not just those in the view as last known: the view has often moved
            // since (a page up), and with no candidate on screen the presenter wouldn't follow the entries as the
            // guesses above them are replaced. The presenter itself picks the one on screen nearest the top.
            try { _anchors?.RegisterAnchorCandidate(e); }
            catch (InvalidOperationException) { } // not under the scroll presenter (being moved)
        }
        return finalSize;
    }

    protected override void OnItemsChanged(IReadOnlyList<object?> items, NotifyCollectionChangedEventArgs e)
    {
        InvalidateMeasure();
        var count = _built.Count;
        if (count == 0) return;
        switch (e.Action)
        {
            case NotifyCollectionChangedAction.Add when e.NewStartingIndex >= _first + count:
                break; // after what is built: a transcript growing
            case NotifyCollectionChangedAction.Add when e.NewStartingIndex <= _first:
                Shift(e.NewItems!.Count);
                break;
            case NotifyCollectionChangedAction.Remove when e.OldStartingIndex >= _first + count:
                break;
            case NotifyCollectionChangedAction.Remove when e.OldStartingIndex + e.OldItems!.Count <= _first:
                Shift(-e.OldItems!.Count);
                break;
            case NotifyCollectionChangedAction.Replace: // a streamed reply replaced by the whole message
                for (var i = e.OldStartingIndex; i < e.OldStartingIndex + e.OldItems!.Count; i++)
                {
                    var k = i - _first;
                    if (k >= 0 && k < count && _built[k] is { } c) { Recycle(c, removed: true); _built[k] = null; }
                }
                break;
            default:
                RecycleAll(removed: true);
                break;
        }
    }

    void Shift(int by)
    {
        _first += by;
        var gen = ItemContainerGenerator;
        for (var k = 0; k < _built.Count; k++)
            if (_built[k] is { } c) gen?.ItemContainerIndexChanged(c, _first + k - by, _first + k);
    }

    void RecycleAll(bool removed)
    {
        foreach (var c in _built)
            if (c is not null) Recycle(c, removed);
        _built = new();
        _tops.Clear();
        _first = 0;
    }

    Control Make(object? item, int index)
    {
        var gen = ItemContainerGenerator!;
        if (!gen.NeedsContainer(item, index, out var key))
        {
            var own = (Control)item!;
            if (!own.IsSet(RecycleKeyProperty))
            {
                gen.PrepareItemContainer(own, own, index);
                AddInternalChild(own);
                own.SetValue(RecycleKeyProperty, OwnContainer);
                gen.ItemContainerPrepared(own, item, index);
            }
            own.SetCurrentValue(IsVisibleProperty, true);
            return own;
        }
        if (key is not null && _pool.TryGetValue(key, out var stack) && stack.Count > 0)
        {
            var reused = stack.Pop();
            reused.SetCurrentValue(IsVisibleProperty, true);
            gen.PrepareItemContainer(reused, item, index);
            AddInternalChild(reused);
            gen.ItemContainerPrepared(reused, item, index);
            return reused;
        }
        var made = gen.CreateContainer(item, index, key);
        made.SetValue(RecycleKeyProperty, key);
        gen.PrepareItemContainer(made, item, index);
        AddInternalChild(made);
        gen.ItemContainerPrepared(made, item, index);
        return made;
    }

    void Recycle(Control c, bool removed)
    {
        _anchors?.UnregisterAnchorCandidate(c);
        var gen = ItemContainerGenerator;
        var key = c.GetValue(RecycleKeyProperty);
        if (key == OwnContainer)
        {
            if (removed) RemoveInternalChild(c);
            else c.SetCurrentValue(IsVisibleProperty, false);
            return;
        }
        gen?.ClearItemContainer(c);
        if (key is not null)
        {
            if (!_pool.TryGetValue(key, out var stack)) _pool[key] = stack = new();
            stack.Push(c);
            c.SetCurrentValue(IsVisibleProperty, false);
        }
        if (ItemsControl is not null) RemoveInternalChild(c);
    }

    protected override Control? ScrollIntoView(int index)
    {
        if (ContainerFromIndex(index) is { } c) { c.BringIntoView(); return c; }
        var items = Items;
        if (index < 0 || index >= items.Count) return null;
        // by the known and guessed heights above it; the measure that follows builds it
        double top = 0, h = Guess;
        for (var i = 0; i <= index; i++)
        {
            h = items[i] is { } item && !item.GetType().IsValueType && _heights.TryGetValue(item, out var m) ? m.Height : Guess;
            if (i < index) top += h;
        }
        this.BringIntoView(new Rect(0, top, Bounds.Width, h));
        return null;
    }

    protected override Control? ContainerFromIndex(int index)
    {
        var k = index - _first;
        return k >= 0 && k < _built.Count ? _built[k] : null;
    }

    protected override int IndexFromContainer(Control container)
    {
        var k = _built.IndexOf(container);
        return k < 0 ? -1 : _first + k;
    }

    protected override IEnumerable<Control>? GetRealizedContainers() => _built.OfType<Control>();

    protected override IInputElement? GetControl(NavigationDirection direction, IInputElement? from, bool wrap) => null;
}
