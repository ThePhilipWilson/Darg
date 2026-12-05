using Avalonia;
using Avalonia.Controls;
using Avalonia.Threading;
using Darg.Desktop.ViewModels;

namespace Darg.Desktop.Views;

/// <summary>Jumps a transcript to the next or previous message the person typed (WOR-0309), so in a long chat they can
/// find where each turn began without scrolling. The next one is the first <see cref="UserItem"/> starting below the
/// top of the view, the previous the last starting above it; past the first or last there is none and nothing moves.
/// The transcript is virtualised (<see cref="TranscriptPanel"/>): an entry far off rests on guessed heights, so the
/// jump goes by those, and once the layout has built the entry there it is put right by its true place (a few times
/// at most, as the guesses above settle). The buttons, given, are enabled only while there is one to go to.</summary>
public sealed class UserJumps
{
    const double Gap = 6; // left above the message once jumped to, so its top edge shows
    const double Slack = 2; // a message this close to the top of the view counts as at it
    readonly ScrollViewer _sv;
    readonly ItemsControl _list;
    readonly Button? _previous, _next;
    readonly Control? _bar;
    int _settling; // the index being put right after a jump, or -1
    int _tries;

    /// <param name="bar">What holds the buttons: hidden while there is no message of the person's to go to either way.</param>
    public UserJumps(ScrollViewer sv, ItemsControl list, Button? previous = null, Button? next = null, Control? bar = null)
    {
        _bar = bar;
        _sv = sv;
        _list = list;
        _previous = previous;
        _next = next;
        _settling = -1;
        if (previous is not null) previous.Click += (_, _) => Previous();
        if (next is not null) next.Click += (_, _) => Next();
        sv.ScrollChanged += (_, _) => Dispatcher.UIThread.Post(UpdateButtons, DispatcherPriority.Background);
        sv.LayoutUpdated += (_, _) => Settle();
    }

    TranscriptPanel? Panel => _list.ItemsPanelRoot as TranscriptPanel;

    /// <summary>Where the panel's top sits in the scrolled content, or null before it is laid out.</summary>
    double? PanelTop()
    {
        if (Panel is not { } panel || _sv.Presenter is not Visual presenter) return null;
        return panel.TranslatePoint(default, presenter) is { } p ? p.Y + _sv.Offset.Y : null;
    }

    /// <summary>The top of the view in the panel's coordinates.</summary>
    double ViewTop(double panelTop) => _sv.Offset.Y - panelTop;

    /// <summary>The index of the person's next (<paramref name="down"/>) or previous message from the view, or -1.</summary>
    public int Target(bool down)
    {
        if (Panel is not { } panel || PanelTop() is not { } panelTop) return -1;
        var view = ViewTop(panelTop) + Gap;
        var items = _list.Items;
        if (down)
        {
            for (var i = 0; i < items.Count; i++)
                if (items[i] is UserItem && panel.TopOf(i) is var t && !double.IsNaN(t) && t > view + Slack) return i;
        }
        else
        {
            for (var i = items.Count - 1; i >= 0; i--)
                if (items[i] is UserItem && panel.TopOf(i) is var t && !double.IsNaN(t) && t < view - Slack) return i;
        }
        return -1;
    }

    public bool Next() => Jump(Target(down: true));
    public bool Previous() => Jump(Target(down: false));

    bool Jump(int index)
    {
        if (index < 0) return false;
        _settling = index;
        _tries = 0;
        ScrollTo(index);
        return true;
    }

    void ScrollTo(int index)
    {
        if (Panel is not { } panel || PanelTop() is not { } panelTop) return;
        var top = panel.TopOf(index);
        if (double.IsNaN(top)) return;
        var max = Math.Max(0, _sv.Extent.Height - _sv.Viewport.Height);
        var y = Math.Clamp(panelTop + top - Gap, 0, max);
        if (Math.Abs(_sv.Offset.Y - y) > 0.5) _sv.Offset = new Vector(_sv.Offset.X, y);
    }

    /// <summary>After a jump's layout: the entry is built now, so its true top is known; move to it if the guess
    /// was out, until it is where it should be.</summary>
    void Settle()
    {
        if (_settling < 0) return;
        var index = _settling;
        if (++_tries > 8 || index >= _list.Items.Count) { _settling = -1; return; }
        if (_list.ContainerFromIndex(index) is not { IsArrangeValid: true }) return; // not built yet: next layout
        if (Panel is not { } panel || PanelTop() is not { } panelTop) return;
        var max = Math.Max(0, _sv.Extent.Height - _sv.Viewport.Height);
        var want = Math.Clamp(panelTop + panel.TopOf(index) - Gap, 0, max);
        if (Math.Abs(_sv.Offset.Y - want) <= 0.5) { _settling = -1; return; }
        Dispatcher.UIThread.Post(() => { if (_settling == index) ScrollTo(index); }, DispatcherPriority.Loaded);
    }

    void UpdateButtons()
    {
        if (_previous is not null) _previous.IsEnabled = Target(down: false) >= 0;
        if (_next is not null) _next.IsEnabled = Target(down: true) >= 0;
        if (_bar is not null) _bar.IsVisible = _previous?.IsEnabled == true || _next?.IsEnabled == true;
    }
}
