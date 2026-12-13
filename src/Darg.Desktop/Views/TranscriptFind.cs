using Span = Avalonia.Controls.Documents.Span;
using System.Collections.Specialized;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.Documents;
using Avalonia.Threading;
using Avalonia.VisualTree;

namespace Darg.Desktop.Views;

/// <summary>Search within a chat (WOR-0311): runs a <see cref="TranscriptSearch"/> over a transcript's items, marks
/// the entries holding a match through its <see cref="TranscriptPanel"/>, and takes the view to the current match:
/// the entry is scrolled into view (built first if it was off screen), then the words themselves are found among its
/// text blocks, selected (a <see cref="SelectableTextBlock"/>'s selection is the highlight) and brought into view, so a
/// match far down a long reply shows too. As the transcript grows the search runs again, keeping the current match.</summary>
public sealed class TranscriptFind
{
    readonly ItemsControl _list;
    readonly StickToBottom? _follow;
    SelectableTextBlock? _selected;
    bool _refreshing;
    int _showing; // which Show is latest, so a late post for an older one does nothing

    public TranscriptSearch Search { get; } = new();
    /// <summary>The count or current match changed: what the box says is <see cref="TranscriptSearch.Text"/>.</summary>
    public event Action? Changed;
    /// <summary>The search is in use (the bar is open).</summary>
    public bool Active { get; private set; }

    public TranscriptFind(ItemsControl list, StickToBottom? follow = null)
    {
        _list = list;
        _follow = follow;
        ((INotifyCollectionChanged)list.Items).CollectionChanged += (_, _) => RefreshLater();
    }

    IReadOnlyList<object?> Items => _list.Items;
    TranscriptPanel? Panel => _list.ItemsPanelRoot as TranscriptPanel;

    /// <summary>Searches for <paramref name="query"/> and goes to the newest match.</summary>
    public void Find(string query)
    {
        Active = true;
        Search.Clear(); // a new query: start from the newest match
        Search.Find(Items, query);
        Show(scroll: true);
    }

    public void Next() { Search.Next(); Show(scroll: true); }
    public void Previous() { Search.Previous(); Show(scroll: true); }

    /// <summary>Closes the search: no marks, no selection left behind.</summary>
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
        Dispatcher.UIThread.Post(() =>
        {
            _refreshing = false;
            if (!Active) return;
            var current = Search.CurrentMatch;
            Search.Find(Items, Search.Query); // the same query: the current match stays put
            Show(scroll: current is null && Search.Count > 0); // only the first match arriving takes the view there
        }, DispatcherPriority.Background);
    }

    void Show(bool scroll)
    {
        var showing = ++_showing;
        Panel?.Mark(Search.Hits, Search.CurrentMatch?.Item);
        Changed?.Invoke();
        if (!scroll || Search.CurrentMatch is not { } m) { if (Search.Count == 0) Unselect(); return; }
        _follow?.Hold();
        _list.ScrollIntoView(m.Index);
        // built and placed by the next layout pass; tried once more if a guessed height put it short of the view
        Dispatcher.UIThread.Post(() => Reveal(showing, m, again: true), DispatcherPriority.Loaded);
    }

    void Reveal(int showing, TranscriptSearch.Match m, bool again)
    {
        if (showing != _showing || !Active) return;
        if (_list.ContainerFromIndex(m.Index) is not { } container)
        {
            if (again) { _list.ScrollIntoView(m.Index); Dispatcher.UIThread.Post(() => Reveal(showing, m, again: false), DispatcherPriority.Loaded); }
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

    /// <summary>The text block in <paramref name="container"/> showing match <paramref name="nth"/> of
    /// <paramref name="query"/> and where in its laid-out text it starts. The search counts matches in the entry's
    /// text as written, which markdown drawing can change, so with fewer matches drawn it takes the last one drawn.</summary>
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

    /// <summary>A text block's text as laid out: its inlines' text when it has them, an embedded control (a link)
    /// taking one character as it does in the layout.</summary>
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
