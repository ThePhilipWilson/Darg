using Span = Avalonia.Controls.Documents.Span;
using System.Collections.Specialized;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.Documents;
using Avalonia.Threading;
using Avalonia.VisualTree;

namespace Darg.Desktop.Views;

public sealed class TranscriptFind
{
    readonly ItemsControl _list;
    readonly StickToBottom? _follow;
    SelectableTextBlock? _selected;
    bool _refreshing;
    int _showing;

    public TranscriptSearch Search { get; } = new();
    public event Action? Changed;
    public bool Active { get; private set; }

    public TranscriptFind(ItemsControl list, StickToBottom? follow = null)
    {
        _list = list;
        _follow = follow;
        ((INotifyCollectionChanged)list.Items).CollectionChanged += (_, _) => RefreshLater();
    }

    IReadOnlyList<object?> Items => _list.Items;
    TranscriptPanel? Panel => _list.ItemsPanelRoot as TranscriptPanel;

    public void Find(string query)
    {
        Active = true;
        Search.Clear();
        Search.Find(Items, query);
        Show(scroll: true);
    }

    public void Next() { Search.Next(); Show(scroll: true); }
    public void Previous() { Search.Previous(); Show(scroll: true); }

    public void Close()
    {
        Active = false;
        Search.Clear();
        Unselect();
        Panel?.Mark(null, null);
        Changed?.Invoke();
    }

    void RefreshLater()
    {
        if (!Active || _refreshing) return;
        _refreshing = true;
        UiThreads.Real.Post(() =>
        {
            _refreshing = false;
            if (!Active) return;
            var current = Search.CurrentMatch;
            Search.Find(Items, Search.Query);
            Show(scroll: current is null && Search.Count > 0);
        }, UiPriority.Background);
    }

    void Show(bool scroll)
    {
        var showing = ++_showing;
        Panel?.Mark(Search.Hits, Search.CurrentMatch?.Item);
        Changed?.Invoke();
        if (!scroll || Search.CurrentMatch is not { } m) { if (Search.Count == 0) Unselect(); return; }
        _follow?.Hold();
        _list.ScrollIntoView(m.Index);
        UiThreads.Real.Post(() => Reveal(showing, m, again: true), UiPriority.Loaded);
    }

    void Reveal(int showing, TranscriptSearch.Match m, bool again)
    {
        if (showing != _showing || !Active) return;
        if (_list.ContainerFromIndex(m.Index) is not { } container)
        {
            if (again) { _list.ScrollIntoView(m.Index); UiThreads.Real.Post(() => Reveal(showing, m, again: false), UiPriority.Loaded); }
            return;
        }
        Unselect();
        if (Locate(container, Search.Query, m.InItem) is { } spot)
        {
            var (block, at) = spot;
            var rects = block.TextLayout.HitTestTextRange(at, Search.Query.Length).ToList();
            if (block is SelectableTextBlock s)
            {
                s.SelectionStart = at;
                s.SelectionEnd = at + Search.Query.Length;
                _selected = s;
            }
            var rect = rects.Count > 0 ? rects[0] : new Rect(block.Bounds.Size);
            block.BringIntoView(rect.Inflate(new Thickness(0, 40)));
        }
        else container.BringIntoView();
    }

    void Unselect()
    {
        if (_selected is null) return;
        _selected.SelectionStart = _selected.SelectionEnd = 0;
        _selected = null;
    }

    public static (TextBlock Block, int At)? Locate(Control container, string query, int nth)
    {
        (TextBlock, int)? last = null;
        var seen = 0;
        foreach (var block in container.GetSelfAndVisualDescendants().OfType<TextBlock>())
        {
            if (!block.IsEffectivelyVisible) continue;
            var text = PlainText(block);
            for (var at = text.IndexOf(query, StringComparison.OrdinalIgnoreCase); at >= 0;
                 at = text.IndexOf(query, at + query.Length, StringComparison.OrdinalIgnoreCase))
            {
                last = (block, at);
                if (seen++ == nth) return last;
            }
        }
        return last;
    }

    public static string PlainText(TextBlock block)
    {
        if (block.Inlines is not { Count: > 0 } inlines) return block.Text ?? "";
        var sb = new System.Text.StringBuilder();
        void Add(IEnumerable<Inline> list)
        {
            foreach (var inline in list)
                switch (inline)
                {
                    case Run r: sb.Append(r.Text); break;
                    case LineBreak: sb.Append('\n'); break;
                    case InlineUIContainer: sb.Append('￼'); break;
                    case Span s: Add(s.Inlines); break;
                }
        }
        Add(inlines);
        return sb.ToString();
    }
}
