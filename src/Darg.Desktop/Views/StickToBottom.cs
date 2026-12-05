using Avalonia;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Interactivity;
using Avalonia.Threading;
using Avalonia.VisualTree;
using Darg.Desktop.ViewModels;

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
/// the offset as it happens, leaving out those made while a transcript is placing its entries.
/// Given a <see cref="GoToBottom"/> button, it shows it while the person has scrolled up away from the end
/// (WOR-0252), and a click on it goes back there, following again.</summary>
public sealed class StickToBottom
{
    const double Near = 40; // this close to the bottom counts as at it
    readonly ScrollViewer _sv;
    readonly GoToBottom? _button;
    bool _stick = true;

    public StickToBottom(ScrollViewer sv, GoToBottom? button = null)
    {
        _sv = sv;
        _button = button;
        if (button is not null) button.Click += (_, _) => GoToEnd();
        sv.PropertyChanged += (_, e) =>
        {
            if (e.Property != ScrollViewer.OffsetProperty || TranscriptPanel.Placing) return;
            // the person's move (or ours, to the end): reaching the end, or moving down to near it, follows again;
            // any move up stops, near the bottom too: a right-drag (WOR-0250), a slow scrollbar drag or an arrow key
            // moves a few pixels at a time and was snapped back to the end on every step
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
        // the person answering a question or permission ask here (a button: an option, Send, Allow; Enter in its own
        // answer box): both reach the transcript before the item's command runs
        sv.AddHandler(Button.ClickEvent, (_, e) => Answering(e.Source), RoutingStrategies.Bubble, handledEventsToo: true);
        sv.AddHandler(InputElement.KeyDownEvent, (_, e) => { if (e.Key == Key.Enter) Answering(e.Source); }, RoutingStrategies.Tunnel, handledEventsToo: true);
    }

    /// <summary>WOR-0251: the person, scrolled to an agent's question, answers it: the view stays with the agent from
    /// then on. Unless they were right at the end, it didn't: the answer folds the question (its options and answer box
    /// go), the end of the transcript comes up past the view, so the view slid back up the history and what the agent
    /// did next ran on below it unseen. So once their input here settles an ask that was waiting, it follows again.
    /// Only their input in this transcript: one answered elsewhere (the card's panel, the phone) leaves the view be.</summary>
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
        Dispatcher.UIThread.Post(() => { if (!ask.Pending) Reset(); }, DispatcherPriority.Background); // once its command has run
    }

    /// <summary>The person has scrolled up away from the end: the newest lines are out of view and it isn't following.</summary>
    public bool Away => !_stick && !AtBottom;

    void ShowButton()
    {
        if (_button is not null && _button.IsVisible != Away) _button.IsVisible = Away;
    }

    /// <summary>Something else is taking the view up the history (a search stepping to a match, WOR-0311): stop
    /// following, as if the person had scrolled up, so the next growth doesn't throw the view back to the end.</summary>
    public void Hold()
    {
        _stick = false;
        ShowButton();
    }

    /// <summary>The button's click: to the newest line, following again.</summary>
    public void GoToEnd()
    {
        _stick = true;
        _sv.ScrollToEnd();
        ShowButton();
    }

    bool AtBottom => _sv.Offset.Y >= _sv.Extent.Height - _sv.Viewport.Height - Near;
    bool AtEnd => _sv.Offset.Y >= _sv.Extent.Height - _sv.Viewport.Height - 0.5;

    /// <summary>A different chat is shown: start at its newest line, following.</summary>
    public void Reset()
    {
        _stick = true;
        ShowButton();
        Dispatcher.UIThread.Post(() => _sv.ScrollToEnd(), DispatcherPriority.Loaded);
    }
}
