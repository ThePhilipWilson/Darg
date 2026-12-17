using Avalonia;
using Avalonia.Controls;
using Darg.Core;
using Darg.Desktop.ViewModels;

namespace Darg.Desktop.Views;

static class TileFit
{
    static bool _hooked;
    static readonly List<IDisposable> Subscriptions = [];

    public static void Hook()
    {
        if (_hooked) return;
        _hooked = true;
        Subscriptions.Add(Control.SizeChangedEvent.AddClassHandler<Border>((b, e) => { if (e.WidthChanged) Tell(b); }));
        Subscriptions.Add(StyledElement.DataContextProperty.Changed.AddClassHandler<Border>((b, _) => Tell(b)));
    }

    static void Tell(Border tile)
    {
        if (tile.DataContext is not CardViewModel card || !tile.Classes.Contains("tile") || tile.Bounds.Width <= 0) return;
        var detail = ColumnWidths.DetailFor(tile.Bounds.Width);
        if (card.Detail != detail) card.Detail = detail;
    }
}
