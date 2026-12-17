using Avalonia;
using Avalonia.Controls;
using Avalonia.Threading;
using Darg.Desktop.ViewModels;

namespace Darg.Desktop.Views;

public sealed class UserJumps
{
    const double Gap = 6;
    const double Slack = 2;
    readonly ScrollViewer _sv;
    readonly ItemsControl _list;
    readonly Button? _previous, _next;
    readonly Control? _bar;
    int _settling;
    int _tries;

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
        sv.ScrollChanged += (_, _) => UiThreads.Real.Post(UpdateButtons, UiPriority.Background);
        sv.LayoutUpdated += (_, _) => Settle();
    }

    TranscriptPanel? Panel => _list.ItemsPanelRoot as TranscriptPanel;

    double? PanelTop()
    {
        if (Panel is not { } panel || _sv.Presenter is not Visual presenter) return null;
        return panel.TranslatePoint(default, presenter) is { } p ? p.Y + _sv.Offset.Y : null;
    }

    double ViewTop(double panelTop) => _sv.Offset.Y - panelTop;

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

    void Settle()
    {
        if (_settling < 0) return;
        var index = _settling;
        if (++_tries > 8 || index >= _list.Items.Count) { _settling = -1; return; }
        if (_list.ContainerFromIndex(index) is not { IsArrangeValid: true }) return;
        if (Panel is not { } panel || PanelTop() is not { } panelTop) return;
        var max = Math.Max(0, _sv.Extent.Height - _sv.Viewport.Height);
        var want = Math.Clamp(panelTop + panel.TopOf(index) - Gap, 0, max);
        if (Math.Abs(_sv.Offset.Y - want) <= 0.5) { _settling = -1; return; }
        UiThreads.Real.Post(() => { if (_settling == index) ScrollTo(index); }, UiPriority.Loaded);
    }

    void UpdateButtons()
    {
        if (_previous is not null) _previous.IsEnabled = Target(down: false) >= 0;
        if (_next is not null) _next.IsEnabled = Target(down: true) >= 0;
        if (_bar is not null) _bar.IsVisible = _previous?.IsEnabled == true || _next?.IsEnabled == true;
    }
}
