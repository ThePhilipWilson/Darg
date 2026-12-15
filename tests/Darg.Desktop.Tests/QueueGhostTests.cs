using Darg.Core.Platform.Adapters;
using Avalonia.Controls;
using Avalonia.Headless.XUnit;
using Avalonia.Media;
using Avalonia.VisualTree;
using Darg.Core;
using Darg.Desktop.ViewModels;

namespace Darg.Desktop.Tests;

/// <summary>WOR-0282: a queued card leaves a faded ghost in its own column (saying its queue and place, opening the card,
/// never picked, dragged or counted), and its lane tile shows its column large and, at a glance, whether it is finished
/// (green, a tick) or needs more work (amber, ↩).</summary>
public class QueueGhostTests
{
    /// <summary>The ghosts drawn in the board's lists: each with the name of the list it is drawn in.</summary>
    static List<(string Id, string List, Button Button)> Ghosts(DargApp app) => app.Window.GetVisualDescendants().OfType<Button>()
        .Where(b => b.Classes.Contains("ghost") && b.IsEffectivelyVisible && b.DataContext is GhostTile)
        .Select(b => (((GhostTile)b.DataContext!).Id,
            b.GetVisualAncestors().OfType<Border>().First(x => x.Classes.Contains("list") && x.DataContext is ListViewModel).DataContext is ListViewModel l ? l.Name : "",
            b))
        .ToList();

    /// <summary>The ids of the real card tiles drawn in the board's lists (not the lanes').</summary>
    static HashSet<string> ListIds(DargApp app) => app.Window.GetVisualDescendants().OfType<Border>()
        .Where(b => b.Classes.Contains("list") && !b.Classes.Contains("queuelane") && b.IsEffectivelyVisible)
        .SelectMany(l => l.GetVisualDescendants().OfType<Border>()).Where(b => b.Classes.Contains("card") && b.IsEffectivelyVisible && b.Tag is CardViewModel)
        .Select(b => ((CardViewModel)b.Tag!).Id).ToHashSet();

    /// <summary>The finished / needs-work badges drawn in the lanes, by the card they are on.</summary>
    static List<(string Id, string Kind, Color Colour)> Marks(DargApp app) => app.Window.GetVisualDescendants().OfType<Border>()
        .Where(b => b.Classes.Contains("lanemark") && b.IsEffectivelyVisible && b.DataContext is QueueCardViewModel)
        .Select(b => (((QueueCardViewModel)b.DataContext!).Id, b.Classes.Contains("finished") ? "finished" : b.Classes.Contains("needswork") ? "needswork" : "",
            (b.Background as ISolidColorBrush)?.Color ?? default))
        .ToList();

    [AvaloniaFact]
    public async Task A_queued_card_leaves_a_ghost_in_its_column_and_its_lane_tile_says_its_column_and_whether_it_is_done_or_needs_work()
    {
        using var app = DargApp.Make();
        var backlog = app.Card("waiting in the backlog", "Backlog");
        var rework = app.Card("back for more work", "needs more work");
        var done = app.Card("finished already", "Done");
        var sentBack = app.Card("sent back from QA", "In Progress");
        QaNotes.Add(Path.Combine(app.BoardFolder, "items", sentBack.File), "The button does nothing.", new DateTime(2026, 12, 3, 10, 0, 0), DiskFileStore.Instance);
        var inQa = app.Card("waiting for a check", "QA Ready");
        var other = app.Card("not queued", "Backlog");
        BoardStore.CreateBoard(DiskFileStore.Instance, app.Boards, "Android", ["To Do", "In Progress", "Done"], "A");
        await app.Start();
        await app.Api("show", new { project = "proj", section = "Board" });
        app.Board.Tabs.Single(t => t.Name == "Main").PickCommand.Execute(null);
        await app.Api("queue-new", new { project = "proj", name = "Travel", flow = "none", cards = $"{backlog.Id} {rework.Id} {done.Id} {sentBack.Id} {inQa.Id}" });

        // each queued card has a ghost in its own column, saying its queue and place; the full tile is in the lane only
        var want = new[] { (backlog.Id, "Backlog"), (rework.Id, "needs more work"), (done.Id, "Done"), (sentBack.Id, "In Progress"), (inQa.Id, "QA Ready") };
        await app.Until(() => want.All(w => Ghosts(app).Any(g => g.Id == w.Item1 && g.List == w.Item2)) && Ghosts(app).Count == 5, "a ghost per queued card, in its own column");
        var ghost = app.Board.Lists.Single(l => l.Name == "Backlog").Ghosts.Single();
        Assert.Equal(backlog.Id, ghost.Id);
        Assert.Equal("⏵ Travel 1", ghost.QueueText);
        Assert.Equal("⏵ Travel 3", app.Board.Lists.Single(l => l.Name == "Done").Ghosts.Single().QueueText);
        Assert.True(Ghosts(app).All(g => g.Button.Opacity < 1), "ghosts are faded");

        // never a tile of the list: not drawn as a card, not counted, picked or started
        var listed = ListIds(app);
        Assert.Contains(other.Id, listed);
        Assert.DoesNotContain(backlog.Id, listed);
        Assert.DoesNotContain(rework.Id, listed);
        Assert.Equal("1", app.Board.Lists.Single(l => l.Name == "Backlog").Count);
        Assert.Equal(1, app.Board.BulkCount(app.ColumnId("In Progress"))); // Work All takes the backlog's: only the unqueued card
        app.Board.PickAllCommand.Execute(null);
        await DargApp.Settle();
        Assert.Equal("▶ Work on 1", app.Board.WorkOnPickedText);
        Assert.True(app.Board.Lists.SelectMany(l => l.Cards).All(c => c.Id == other.Id || !c.IsPicked));
        app.Board.ClearPickedCommand.Execute(null);

        // the lane tiles: each column large, done and needs-work marked apart by colour as well as words
        var lane = app.Project.Queues!.Queues.Single();
        Assert.Equal(["Backlog", "needs more work", "Done", "In Progress", "QA Ready"], lane.Cards.Select(c => c.Column));
        foreach (var column in new[] { "Backlog", "needs more work", "Done", "In Progress", "QA Ready" })
            Assert.Contains(app.Window.GetVisualDescendants().OfType<Border>().Where(b => b.Classes.Contains("colpill") && b.IsEffectivelyVisible),
                b => b.GetVisualDescendants().OfType<TextBlock>().Any(t => t.Text == column));
        await app.Until(() => Marks(app).Count == 3, "three marked lane tiles");
        var marks = Marks(app);
        Assert.Equal((done.Id, "finished"), (marks.Single(m => m.Kind == "finished").Id, "finished"));
        Assert.Equal([rework.Id, sentBack.Id], marks.Where(m => m.Kind == "needswork").Select(m => m.Id).Order());
        Assert.DoesNotContain(marks, m => m.Id == backlog.Id || m.Id == inQa.Id);
        Assert.Equal(LaneMark.Finished, lane.Cards.Single(c => c.Id == done.Id).Mark);
        Assert.Equal("✓ done", lane.Cards.Single(c => c.Id == done.Id).MarkText);

        // in every theme the two marks are different colours, from the theme's own keys
        try
        {
            foreach (var theme in Themes.All)
            {
                await app.Api("theme", new { theme = theme.Id });
                // the switch is made at once, but the badges are restyled as the window next lays out: wait for it
                Color Of(string kind) => Marks(app).FirstOrDefault(m => m.Kind == kind).Colour;
                await app.Until(() => Of("finished") == Color.Parse(theme.Colours["Ok"]) && Of("needswork") == Color.Parse(theme.Colours["Warn"]),
                    $"the marks in {theme.Id}'s Ok and Warn colours");
                Assert.NotEqual(Of("finished"), Of("needswork"));
                app.Shot($"ghosts-{theme.Id}");
            }
        }
        finally { ThemeManager.Apply(Themes.Dark); }

        // clicking a ghost opens its card
        Ghosts(app).Single(g => g.Id == backlog.Id).Button.Command!.Execute(null);
        await app.Until(() => app.Board.Editor?.CardId == backlog.Id, "the ghost's card open in the panel");
        app.Board.Editor!.CancelCommand.Execute(null);

        // by state: the ghosts stay in their columns, above the sub-columns
        app.Board.ActiveSplit = true;
        await app.Until(() => app.Board.Lists.Any(l => l.IsSplit) && want.All(w => Ghosts(app).Any(g => g.Id == w.Item1 && g.List == w.Item2)), "the ghosts split by state");
        Assert.DoesNotContain(app.Board.Lists.SelectMany(l => l.Groups).SelectMany(g => g.Cards), c => c.Id == backlog.Id);
        app.Shot("ghosts-by-state");
        app.Board.ActiveSplit = false;

        // the All board: every board's ghosts in the merged lists
        app.Board.PickAllBoardCommand.Execute(null);
        await app.Until(() => app.Board.ShowingAll && want.All(w => Ghosts(app).Any(g => g.Id == w.Item1 && g.List == w.Item2)) && Ghosts(app).Count == 5,
            "the ghosts on the All board");
        app.Shot("ghosts-all");

        // taken out of the queue, the card is a tile in its list again and its ghost goes
        app.Board.Tabs.Single(t => t.Name == "Main").PickCommand.Execute(null);
        lane.Cards.Single(c => c.Id == backlog.Id).RemoveCommand.Execute(null);
        await app.Until(() => ListIds(app).Contains(backlog.Id) && Ghosts(app).All(g => g.Id != backlog.Id), "the card back in its list, its ghost gone");
        Assert.Equal("", app.Crashes());
    }
}
