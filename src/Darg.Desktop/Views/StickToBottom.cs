using Avalonia;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Interactivity;
using Avalonia.Threading;
using Avalonia.VisualTree;
using Darg.Desktop.ViewModels;

namespace Darg.Desktop.Views;

public sealed class StickToBottom
{
    const double Near = 40;
    readonly ScrollViewer _sv;
    readonly Darg.Desktop.IUiThread _ui;
    readonly GoToBottom? _button;
    bool _stick = true;

    public StickToBottom(ScrollViewer sv, GoToBottom? button = null, Darg.Desktop.IUiThread? ui = null)
    {
        _sv = sv;
        _ui = ui ?? Darg.Desktop.UiThreads.Real;
        _button = button;
        if (button is not null) button.Click += (_, _) => GoToEnd();
        sv.PropertyChanged += (_, e) =>
        {
            if (e.Property != ScrollViewer.OffsetProperty || TranscriptPanel.Placing) return;
            var up = e.NewValue is Avalonia.Vector now && e.OldValue is Avalonia.Vector was ? now.Y < was.Y : (bool?)null;
            if (AtEnd || AtBottom && up == false) _stick = true;
            else if (up == true) _stick = false;
            ShowButton();
        };
        sv.ScrollChanged += (_, e) =>
        {
            if ((e.ExtentDelta.Y != 0 || e.ViewportDelta.Y != 0 || e.OffsetDelta.Y != 0) && _stick && !AtEnd) sv.ScrollToEnd();
            ShowButton();
        };
        sv.AddHandler(Button.ClickEvent, (_, e) => Answering(e.Source), RoutingStrategies.Bubble, handledEventsToo: true);
        sv.AddHandler(InputElement.KeyDownEvent, (_, e) => { if (e.Key == Key.Enter) Answering(e.Source); }, RoutingStrategies.Tunnel, handledEventsToo: true);
    }

    void Answering(object? source)
    {
        if (source is not Visual from) return;
        IPending? ask = null;
        foreach (var v in from.GetSelfAndVisualAncestors())
        {
            if (v == _sv) break;
            if (v is StyledElement { DataContext: IPending p }) { ask = p; break; }
        }
        if (ask is not { Pending: true }) return;
        _ui.Post(() => { if (!ask.Pending) Reset(); }, Darg.Desktop.UiPriority.Background);
    }

    public bool Away => !_stick && !AtBottom;

    void ShowButton()
    {
        if (_button is not null && _button.IsVisible != Away) _button.IsVisible = Away;
    }

    public void Hold()
    {
        _stick = false;
        ShowButton();
    }

    public void GoToEnd()
    {
        _stick = true;
        _sv.ScrollToEnd();
        ShowButton();
    }

    bool AtBottom => _sv.Offset.Y >= _sv.Extent.Height - _sv.Viewport.Height - Near;
    bool AtEnd => _sv.Offset.Y >= _sv.Extent.Height - _sv.Viewport.Height - 0.5;

    public void Reset()
    {
        _stick = true;
        ShowButton();
        _ui.Post(() => _sv.ScrollToEnd(), Darg.Desktop.UiPriority.Loaded);
    }
}
