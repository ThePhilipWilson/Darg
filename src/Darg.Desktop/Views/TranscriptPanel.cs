using System.Collections.Specialized;
using System.Runtime.CompilerServices;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Layout;
using Avalonia.VisualTree;

namespace Darg.Desktop.Views;

public sealed class TranscriptPanel : VirtualizingPanel
{
    const double Guess = 60;
    const double Buffer = 0.5;
    static readonly TimeSpan Slice = TimeSpan.FromMilliseconds(8);
    static readonly TimeSpan TakeEvery = TimeSpan.FromMilliseconds(250);

    static readonly object OwnContainer = new();
    static readonly AttachedProperty<object?> RecycleKeyProperty =
        AvaloniaProperty.RegisterAttached<TranscriptPanel, Control, object?>("RecycleKey");

    sealed class Measured { public double Width, Height; }
    readonly ConditionalWeakTable<object, Measured> _heights = new();
    readonly Dictionary<object, Stack<Control>> _pool = new();
    List<Control?> _built = new();
    readonly List<double> _tops = new();
    double[] _allTops = Array.Empty<double>();
    int _first;
    double _builtTop, _builtBottom;
    Rect _viewport;
    double _width = double.NaN;
    IScrollAnchorProvider? _anchors;
    bool _measuring;
    readonly List<(object Item, double Width, double Height)> _measured = new();
    readonly System.Diagnostics.Stopwatch _sinceTaken = new();

    IReadOnlySet<object>? _hits;
    object? _current;

    public void Mark(IReadOnlySet<object>? hits, object? current)
    {
        _hits = hits is { Count: > 0 } ? hits : null;
        _current = current;
        foreach (var c in _built)
            if (c is not null) MarkOne(c);
    }

    void MarkOne(Control c)
    {
        var item = c.DataContext ?? c;
        var hit = _hits is not null && _hits.Contains(item);
        c.Classes.Set("searchhit", hit);
        c.Classes.Set("searchcurrent", hit && ReferenceEquals(item, _current));
    }

    public int MeasuredOffScreen { get; private set; }

    public bool AllMeasured => !double.IsNaN(_width) && !_measuring && _measured.Count == 0 && Unmeasured(Items, 0) < 0;

    public TranscriptPanel()
    {
        EffectiveViewportChanged += OnViewportChanged;
        LayoutUpdated += (_, _) => Placing = false;
    }

    public static bool Placing { get; private set; }

    protected override void OnAttachedToVisualTree(VisualTreeAttachmentEventArgs e)
    {
        base.OnAttachedToVisualTree(e);
        _anchors = this.FindAncestorOfType<IScrollAnchorProvider>();
        MeasureLater();
    }

    protected override void OnDetachedFromVisualTree(VisualTreeAttachmentEventArgs e)
    {
        base.OnDetachedFromVisualTree(e);
        _anchors = null;
    }

    void OnViewportChanged(object? sender, EffectiveViewportChangedEventArgs e)
    {
        var vp = e.EffectiveViewport.Intersect(new Rect(Bounds.Size));
        if (vp.Width <= 0 || vp.Height <= 0) return;
        var taller = vp.Height > _viewport.Height + 1;
        _viewport = vp;
        var n = Items.Count;
        if (_built.Count == 0 || taller
            || vp.Top < _builtTop - 0.5 && _first > 0
            || vp.Bottom > _builtBottom + 0.5 && _first + _built.Count < n
            || vp.Bottom < _builtTop || vp.Top > _builtBottom)
            InvalidateMeasure();
        MeasureLater();
    }

    void MeasureLater()
    {
        if (_measuring || _viewport.Height <= 0 || double.IsNaN(_width) || VisualRoot is null || !IsEffectivelyVisible) return;
        if (_measured.Count == 0 && Unmeasured(Items, 0) < 0) return;
        _measuring = true;
        UiThreads.Real.Post(MeasureRest, UiPriority.Background);
    }

    int Unmeasured(IReadOnlyList<object?> items, int from)
    {
        for (var i = from; i < items.Count; i++)
        {
            if (i >= _first && i < _first + _built.Count) continue;
            if (items[i] is not { } item || item.GetType().IsValueType || item is Control) continue;
            if (_heights.TryGetValue(item, out var m) && m.Width == _width) continue;
            if (_pending.Contains(item)) continue;
            return i;
        }
        return -1;
    }

    readonly HashSet<object> _pending = new(ReferenceEqualityComparer.Instance);

    void MeasureRest()
    {
        _measuring = false;
        if (VisualRoot is null || _viewport.Height <= 0 || double.IsNaN(_width) || ItemsControl is null || !IsEffectivelyVisible) return;
        var items = Items;
        var clock = System.Diagnostics.Stopwatch.StartNew();
        if (!_sinceTaken.IsRunning) _sinceTaken.Restart();
        var i = Unmeasured(items, 0);
        while (i >= 0 && clock.Elapsed < Slice)
        {
            var item = items[i]!;
            var c = Make(item, i);
            c.Measure(new Size(_width, double.PositiveInfinity));
            _measured.Add((item, _width, c.DesiredSize.Height));
            _pending.Add(item);
            Recycle(c, removed: false);
            MeasuredOffScreen++;
            i = Unmeasured(items, i + 1);
        }
        if (_measured.Count > 0 && (i < 0 || _sinceTaken.Elapsed >= TakeEvery)) Take();
        if (i >= 0 || _measured.Count > 0) MeasureLater();
    }

    void Take()
    {
        foreach (var (item, width, height) in _measured)
        {
            if (_heights.TryGetValue(item, out var known) && known.Width == width) continue;
            var m = _heights.GetOrCreateValue(item);
            m.Width = width;
            m.Height = height;
        }
        _measured.Clear();
        _pending.Clear();
        _sinceTaken.Reset();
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
            _allTops = Array.Empty<double>();
            return default;
        }
        var width = availableSize.Width;

        if (width != _width) { _measured.Clear(); _pending.Clear(); }
        _width = width;
        var heights = new double[n];
        double sum = 0, staleSum = 0;
        int count = 0, staleCount = 0;
        var kinds = new Dictionary<Type, (double Sum, int Count)>();
        for (var i = 0; i < n; i++)
        {
            if (items[i] is { } item && !item.GetType().IsValueType && _heights.TryGetValue(item, out var m))
            {
                heights[i] = m.Height;
                if (m.Width == width) { sum += m.Height; count++; }
                else { staleSum += m.Height; staleCount++; }
                kinds.TryGetValue(item.GetType(), out var k);
                kinds[item.GetType()] = (k.Sum + m.Height, k.Count + 1);
            }
            else heights[i] = double.NaN;
        }
        var average = count > 0 ? sum / count : staleCount > 0 ? staleSum / staleCount : Guess;
        if (average <= 0) average = Guess;
        double Height(int i)
        {
            if (!double.IsNaN(heights[i])) return heights[i];
            return items[i] is { } g && kinds.TryGetValue(g.GetType(), out var k) && k.Sum > 0 ? k.Sum / k.Count : average;
        }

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
                var h = Height(first);
                if (top + h > start) break;
                top += h;
                first++;
            }
            for (var k = 0; k < old.Count && oldFirst + k < first; k++)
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

        var allTops = new double[n];
        double y = 0;
        for (var i = 0; i < first; i++) { allTops[i] = y; y += Height(i); }
        _builtTop = y;
        _tops.Clear();
        for (var i = first; i <= last; i++)
        {
            allTops[i] = y;
            _tops.Add(y);
            y += heights[i];
        }
        _builtBottom = y;
        for (var i = last + 1; i < n; i++) { allTops[i] = y; y += Height(i); }
        _allTops = allTops;
        MeasureLater();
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
            try { _anchors?.RegisterAnchorCandidate(e); }
            catch (InvalidOperationException) { }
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
                break;
            case NotifyCollectionChangedAction.Add when e.NewStartingIndex <= _first:
                Shift(e.NewItems!.Count);
                break;
            case NotifyCollectionChangedAction.Remove when e.OldStartingIndex >= _first + count:
                break;
            case NotifyCollectionChangedAction.Remove when e.OldStartingIndex + e.OldItems!.Count <= _first:
                Shift(-e.OldItems!.Count);
                break;
            case NotifyCollectionChangedAction.Replace:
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
                own.SetValue(RecycleKeyProperty, OwnContainer)?.Dispose();
                gen.ItemContainerPrepared(own, item, index);
            }
            own.SetCurrentValue(IsVisibleProperty, true);
            MarkOne(own);
            return own;
        }
        if (key is not null && _pool.TryGetValue(key, out var stack) && stack.Count > 0)
        {
            var reused = stack.Pop();
            reused.SetCurrentValue(IsVisibleProperty, true);
            gen.PrepareItemContainer(reused, item, index);
            AddInternalChild(reused);
            gen.ItemContainerPrepared(reused, item, index);
            MarkOne(reused);
            return reused;
        }
        var made = gen.CreateContainer(item, index, key);
        made.SetValue(RecycleKeyProperty, key)?.Dispose();
        gen.PrepareItemContainer(made, item, index);
        AddInternalChild(made);
        gen.ItemContainerPrepared(made, item, index);
        MarkOne(made);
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
        double top = 0, h = Guess;
        for (var i = 0; i <= index; i++)
        {
            h = items[i] is { } item && !item.GetType().IsValueType && _heights.TryGetValue(item, out var m) ? m.Height : Guess;
            if (i < index) top += h;
        }
        this.BringIntoView(new Rect(0, top, Bounds.Width, h));
        return null;
    }

    public double TopOf(int index)
    {
        if (ContainerFromIndex(index) is { IsArrangeValid: true } c && c.IsVisible) return c.Bounds.Top;
        return index >= 0 && index < _allTops.Length ? _allTops[index] : double.NaN;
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
