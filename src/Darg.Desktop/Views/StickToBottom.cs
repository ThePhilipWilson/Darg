using Avalonia.Controls;

namespace Darg.Desktop.Views;

/// <summary>Keeps a chat scrolled to its newest line: whenever its content grows (a new message, a long
/// reply laid out, an image loaded) it follows, unless the person has scrolled up to read, and it starts
/// following again once they scroll back to the bottom. Works from the scroll viewer's own size changes,
/// so it doesn't matter where the growth came from or when the layout settled.
/// The transcripts are virtualised (WOR-0230, <see cref="TranscriptPanel"/>): as entries are built, the
/// guessed heights above them are replaced and the scroll presenter moves the offset to keep what is on
/// screen in place, often in the same layout pass as the person's own scroll, so the one ScrollChanged that
/// follows nets the two (a page up of 662 px and a move of 3,578 px read as a move down, and it went on
/// following, throwing the reader back to the end). So whether it follows is decided from each change of
/// the offset as it happens, leaving out those made while a transcript is placing its entries.</summary>
public sealed class StickToBottom
{
    const double Near = 40; // this close to the bottom counts as at it
    readonly ScrollViewer _sv;
    bool _stick = true;

    public StickToBottom(ScrollViewer sv)
    {
        _sv = sv;
        sv.PropertyChanged += (_, e) =>
        {
            if (e.Property != ScrollViewer.OffsetProperty || TranscriptPanel.Placing) return;
            // the person's move (or ours, to the end): reaching the bottom follows again; a move up away from it stops
            if (AtBottom) _stick = true;
            else if (e.NewValue is Avalonia.Vector now && e.OldValue is Avalonia.Vector was && now.Y < was.Y) _stick = false;
        };
        sv.ScrollChanged += (_, e) =>
        {
            if ((e.ExtentDelta.Y != 0 || e.ViewportDelta.Y != 0 || e.OffsetDelta.Y != 0) && _stick && !AtEnd) sv.ScrollToEnd();
        };
    }

    bool AtBottom => _sv.Offset.Y >= _sv.Extent.Height - _sv.Viewport.Height - Near;
    bool AtEnd => _sv.Offset.Y >= _sv.Extent.Height - _sv.Viewport.Height - 0.5;

    /// <summary>A different chat is shown: start at its newest line, following.</summary>
    public void Reset()
    {
        _stick = true;
        Avalonia.Threading.Dispatcher.UIThread.Post(() => _sv.ScrollToEnd(), Avalonia.Threading.DispatcherPriority.Loaded);
    }
}
