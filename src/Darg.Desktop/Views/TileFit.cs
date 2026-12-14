using Avalonia;
using Avalonia.Controls;
using Darg.Core;
using Darg.Desktop.ViewModels;

namespace Darg.Desktop.Views;

/// <summary>WOR-0257: a card's tile (a Border with the <c>tile</c> class) tells its card how wide it is drawn, so the card
/// shows less in a narrow column and more in a wide one (<see cref="ColumnWidths.DetailFor"/>). Told on every size change
/// and when a virtualized list hands the tile another card.</summary>
static class TileFit
{
    static bool _hooked;
    static readonly List<IDisposable> Subscriptions = [];

    public static void Hook()
    {
        if (_hooked) return;
        _hooked = true;
        // app-lifetime subscriptions: kept so nothing created is ignored, never disposed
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
