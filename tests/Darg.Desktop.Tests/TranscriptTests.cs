using Avalonia;
using Avalonia.Automation;
using Avalonia.Controls;
using Avalonia.Headless.XUnit;
using Avalonia.VisualTree;
using Darg.Core;
using Darg.Desktop.ViewModels;
using Darg.Desktop.Views;

namespace Darg.Desktop.Tests;

/// <summary>WOR-0230: an agent's transcript is virtualised, so showing an agent that has run a long time builds
/// only the entries on screen (it built all of them, 1.6 to 2.7 s a switch at 500 entries), and it still opens
/// at the newest entry, follows new ones, lets the person scroll up through the history, and folds tool steps
/// in Fettle.</summary>
public class TranscriptTests
{
    const int Long = 500;
    const int Screenful = 60; // a 900 px window shows a dozen or so entries; the panel builds a little either side

    static List<ItemRecord> Transcript(string who) => Enumerable.Range(0, Long).Select(i => (i % 4) switch
    {
        0 => new ItemRecord { Kind = "user", Text = $"{who}: message {i}" },
        1 => new ItemRecord { Kind = "text", Text = $"Reply {i} from {who}.\n\n- one point\n- another point\n\nAnd a closing line." },
        2 => new ItemRecord { Kind = "tool", Name = "Read", Summary = $"src/File{i}.cs", Result = string.Join("\n", Enumerable.Range(0, 8).Select(n => $"line {n} of the file")) },
        _ => new ItemRecord { Kind = "note", Text = $"note {i}" },
    }).ToList();

    static void Seed(string folder, string id, string name, string cwd, List<ItemRecord>? items = null) => AgentStore.Save(folder, new AgentRecord
    {
        Id = id, Name = name, Cwd = cwd, Project = "proj", Purpose = AgentPurposes.Chat, SessionId = $"session-{id}",
        Created = DateTime.Now.AddMinutes(-30), Updated = DateTime.Now.AddMinutes(-30), Items = items ?? Transcript(name),
    });

    /// <summary>One-line entries, then a run of tall replies at the end: a panel that guesses the heights of entries
    /// it hasn't built from the ones on screen (the tall ones) guesses everything above far too tall.</summary>
    static List<ItemRecord> Uneven() => Enumerable.Range(0, Long).Select(i => i < Long - 60
        ? new ItemRecord { Kind = i % 2 == 0 ? "user" : "note", Text = $"Step {i}" }
        : new ItemRecord { Kind = "text", Text = $"Step {i}\n\n" + string.Join("\n\n", Enumerable.Range(0, 24).Select(n => $"paragraph {n} of a long reply")) }).ToList();

    /// <summary>The load run's chats (tools/perf/load.ps1 -Transcripts), where QA saw it: a text step and a Read with a
    /// 4,000-character result, turn about.</summary>
    static List<ItemRecord> Steps() => Enumerable.Range(0, Long).Select(i => i == 0
        ? new ItemRecord { Kind = "user", Text = "Long chat: keep going" }
        : i % 2 == 1
            ? new ItemRecord { Kind = "text", Text = $"Step {i / 2}: " + string.Concat(Enumerable.Repeat("looking at the code ", 15)) }
            : new ItemRecord { Kind = "tool", Name = "Read", Summary = $"src/file{i / 2}.cs", Result = new string('x', 4000) }).ToList();

    static double ScreenY(ItemsControl list, int index) => list.ContainerFromIndex(index) is { } c
        && c.TranslatePoint(new Point(0, 0), ScrollOf(list)) is { } p ? p.Y : double.NaN;

    /// <summary>Scrolls up by this much, as the wheel or Page Up does, and checks the view went up through the
    /// history: the entry at the top before is lower on screen (or gone off the bottom), and no later entry is now
    /// the top one. Returns the entry at the top.</summary>
    static async Task<int> ScrollUp(ItemsControl list, double by, string what)
    {
        var sv = ScrollOf(list);
        var top = TopShown(list);
        var y = ScreenY(list, top);
        sv.Offset = new Vector(0, Math.Max(0, sv.Offset.Y - by));
        await DargApp.Frame(); // layout and anchoring only: a Settle's timer wait per step was most of these tests (WOR-0360)
        var now = TopShown(list);
        Assert.True(now <= top, $"{what}: the view went forward from entry {top} to entry {now}");
        var after = ScreenY(list, top);
        Assert.True(double.IsNaN(after) || after > y + 0.5 || sv.Offset.Y == 0 && after >= y,
            $"{what}: entry {top} went from {y:0} to {after:0} on screen, not down");
        return now;
    }

    /// <summary>The first entry the person can see at the top of the view.</summary>
    static int TopShown(ItemsControl list)
    {
        var sv = ScrollOf(list);
        var built = list.GetRealizedContainers().Where(c => c.IsVisible)
            .Select(c => (i: list.IndexFromContainer(c), y: c.TranslatePoint(new Point(0, 0), sv)!.Value.Y, h: c.Bounds.Height)).ToList();
        var shown = built.Where(c => c.y + c.h > 0 && c.y < sv.Viewport.Height).ToList();
        Assert.True(shown.Count > 0, $"nothing shows: offset {sv.Offset.Y:0}, extent {sv.Extent.Height:0}, viewport {sv.Viewport.Height:0}; built "
            + string.Join(", ", built.OrderBy(c => c.i).Select(c => $"{c.i} at {c.y:0} ({c.h:0})")));
        return shown.Min(c => c.i);
    }

    static ItemsControl Named(DargApp app, string name) => app.Window.GetVisualDescendants().OfType<ItemsControl>()
        .Single(c => c.IsEffectivelyVisible && AutomationProperties.GetName(c) == name);

    static ScrollViewer ScrollOf(ItemsControl list) => list.GetVisualAncestors().OfType<ScrollViewer>().First();

    static int Built(ItemsControl list) => list.GetRealizedContainers().Count();

    static bool AtBottom(ScrollViewer sv) => sv.Offset.Y >= sv.Extent.Height - sv.Viewport.Height - 2;

    static bool Shows(ItemsControl list, int index) => list.ContainerFromIndex(index) is Control c && c.IsEffectivelyVisible
        && c.TranslatePoint(new Point(0, 0), ScrollOf(list)) is { } p && p.Y < ScrollOf(list).Viewport.Height && p.Y + c.Bounds.Height > 0;

    [AvaloniaFact]
    public async Task Switching_agents_builds_only_a_screenful_and_opens_at_the_newest_entry()
    {
        using var app = DargApp.Make();
        var store = AgentStore.Folder("proj", app.Home, app.UserHomeFolder);
        Seed(store, "longone", "First long chat", app.Repo);
        Seed(store, "longtwo", "Second long chat", app.Repo);
        await app.Start();
        await app.Api("show", new { project = "proj", section = "Agents" });

        foreach (var id in new[] { "longone", "longtwo", "longone" })
        {
            await app.Api("show", new { project = "proj", agent = id });
            await DargApp.Settle(200);
            var list = Named(app, "Transcript");
            await app.Until(() => AtBottom(ScrollOf(list)) && Shows(list, Long - 1), $"{id}'s newest entry to show");
            Assert.Equal(Long, list.ItemCount);
            Assert.InRange(Built(list), 1, Screenful);
        }
        app.Shot("long-transcript");

        // working: a new entry is followed
        var agent = app.Agents.Find("longone")!;
        var transcript = Named(app, "Transcript");
        var sv = ScrollOf(transcript);
        agent.Items.Add(new NoteItem("a new line while it works", false));
        await app.Until(() => AtBottom(sv) && Shows(transcript, Long), "the new entry to be followed");

        // scrolled up to read: the top of the history builds and shows, and a new entry doesn't pull the view down
        sv.Offset = new Vector(0, 0);
        await DargApp.Settle(200);
        await app.Until(() => Shows(transcript, 0), "the first entry to show at the top");
        Assert.InRange(Built(transcript), 1, Screenful);
        agent.Items.Add(new NoteItem("another line", false));
        await DargApp.Settle(200);
        Assert.True(Shows(transcript, 0), "still reading the top after a new entry");
        Assert.False(AtBottom(sv));

        // halfway down, scrolling up a step at a time keeps going up (measuring entries doesn't pull it back)
        sv.Offset = new Vector(0, sv.Extent.Height / 2);
        await DargApp.Settle(200);
        // (judged by what shows, not the offset: replacing guessed heights above moves the offset with the content)
        for (var step = 0; step < 10; step++)
            await ScrollUp(transcript, 120, $"step {step}");

        // back at the bottom it follows again
        sv.ScrollToEnd();
        await DargApp.Settle(200);
        agent.Items.Add(new NoteItem("and another", false));
        await app.Until(() => AtBottom(sv) && Shows(transcript, transcript.ItemCount - 1), "following again from the bottom");
        Assert.Equal("", app.Crashes());
    }

    [AvaloniaFact]
    public async Task Fettle_shows_a_long_chat_a_screenful_at_a_time_and_its_steps_still_fold()
    {
        using var app = DargApp.Make();
        Seed(AgentStore.ChatsFolder("proj", app.Home, app.UserHomeFolder), "fettlelong", "A long Fettle chat", app.Home);
        await app.Start();
        var fettle = app.Main.Mascot;
        fettle.ShowProject(null);
        fettle.Open = true;
        fettle.SelectedChat = fettle.Chats.Single(c => c.Id == "fettlelong");
        await DargApp.Settle(200);

        var list = Named(app, "Fettle transcript");
        var sv = ScrollOf(list);
        await app.Until(() => AtBottom(sv) && Shows(list, Long - 1), "Fettle's newest entry to show");
        Assert.Equal(Long, list.ItemCount);
        Assert.InRange(Built(list), 1, Screenful);

        // the newest tool step (entry 498) is one folded line; a click opens it and it follows the growth
        var step = (ToolItem)fettle.Items[Long - 2];
        var box = list.ContainerFromIndex(Long - 2)!;
        var folded = box.Bounds.Height;
        step.ToggleExpandedCommand.Execute(null);
        await DargApp.Settle(200);
        Assert.True(list.ContainerFromIndex(Long - 2)!.Bounds.Height > folded + 40, "the step opened");
        step.ToggleExpandedCommand.Execute(null);
        await DargApp.Settle(200);
        Assert.Equal(folded, list.ContainerFromIndex(Long - 2)!.Bounds.Height, 1);
        app.Shot("fettle-long-chat");
        Assert.Equal("", app.Crashes());
    }

    /// <summary>QA, 27 Nov: paging or wheeling up to the start of a long transcript reached the first entry with blank
    /// space above it and the scrollbar short of the top, then threw the view forward (to Step 80, or Step 19). Reading
    /// back to the start has to go steadily up and land on the first entry at the very top.</summary>
    [AvaloniaFact]
    public async Task Scrolling_up_to_the_start_of_an_uneven_transcript_goes_steadily_up_and_lands_on_the_first_entry()
    {
        using var app = DargApp.Make();
        Seed(AgentStore.Folder("proj", app.Home, app.UserHomeFolder), "steps", "The load run's chat", app.Repo, Steps());
        Seed(AgentStore.Folder("proj", app.Home, app.UserHomeFolder), "uneven", "An uneven chat", app.Repo, Uneven());
        await app.Start();
        await app.Api("show", new { project = "proj", section = "Agents" });
        await ScrollToTheStart(app, "steps");
        await ScrollToTheStart(app, "uneven");
        Assert.Equal("", app.Crashes());
    }

    /// <summary>QA, 29 Nov (Philip picked "make the thumb steadier"): on a chat of short lines then tall replies the
    /// scrollbar's thumb went from 2.7% of the bar to 0.3% and back to 1.3% while scrolling to the start, and its
    /// position jumped, because heights not yet built were guessed. Once the transcript has shown a moment, every
    /// entry's height is known, so the thumb keeps its size and moves steadily up as the view does, while no more
    /// than a screenful of entries is ever kept built.</summary>
    [AvaloniaFact]
    public async Task The_scrollbar_thumb_holds_its_size_and_moves_steadily_on_an_uneven_transcript()
    {
        using var app = DargApp.Make();
        Seed(AgentStore.Folder("proj", app.Home, app.UserHomeFolder), "uneven", "An uneven chat", app.Repo, Uneven());
        Seed(AgentStore.Folder("proj", app.Home, app.UserHomeFolder), "steps", "The load run's chat", app.Repo, Steps());
        await app.Start();
        await app.Api("show", new { project = "proj", section = "Agents" });
        foreach (var agent in new[] { "uneven", "steps" })
        {
            await app.Api("show", new { project = "proj", agent });
            await DargApp.Settle(200);
            var list = Named(app, "Transcript");
            var sv = ScrollOf(list);
            var panel = list.GetVisualDescendants().OfType<TranscriptPanel>().Single();
            await app.Until(() => AtBottom(sv) && Shows(list, Long - 1) && panel.AllMeasured,
                $"{agent}: every entry's height to be known (measured off screen so far: {panel.MeasuredOffScreen})");
            await DargApp.Settle(100);
            Assert.True(AtBottom(sv), $"{agent}: still at the newest entry once every height is known");
            Assert.InRange(Built(list), 1, Screenful);

            double Thumb() => sv.Viewport.Height / sv.Extent.Height;
            double Position() => sv.Offset.Y / Math.Max(1, sv.Extent.Height - sv.Viewport.Height);
            var sizes = new List<double> { Thumb() };
            var position = Position();
            for (var page = 0; sv.Offset.Y > 0 && page < 400; page++)
            {
                await ScrollUp(list, sv.Viewport.Height * 0.9, $"{agent}, page {page}");
                sizes.Add(Thumb());
                var now = Position();
                Assert.True(now <= position + 0.001, $"{agent}, page {page}: the thumb went down the bar from {position:P1} to {now:P1}");
                position = now;
                Assert.InRange(Built(list), 1, Screenful);
            }
            Assert.Equal(0, TopShown(list));
            Assert.True(sizes.Max() <= sizes.Min() * 1.05,
                $"{agent}: the thumb's size went from {sizes.Min():P2} to {sizes.Max():P2} of the bar (" + string.Join(", ", sizes.Select(s => s.ToString("P2"))) + ")");
        }
        app.Shot("thumb-steady");
        Assert.Equal("", app.Crashes());
    }

    static async Task ScrollToTheStart(DargApp app, string agent)
    {
        await app.Api("show", new { project = "proj", agent });
        await DargApp.Settle(200);
        var list = Named(app, "Transcript");
        var sv = ScrollOf(list);
        await app.Until(() => AtBottom(sv) && Shows(list, Long - 1), "the newest entry to show");

        void FirstEntryAtTheTop(string when)
        {
            if (list.ContainerFromIndex(0) is { } first)
                Assert.True(Math.Abs(first.Bounds.Y) < 1, $"{when}: the first entry is built {first.Bounds.Y:0} px down the list");
        }

        // a page at a time, as Page Up or a click above the thumb does, until near the start
        var top = TopShown(list);
        for (var page = 0; top > 40 && page < 200; page++)
        {
            top = await ScrollUp(list, sv.Viewport.Height * 0.9, $"{agent}, page {page}");
            FirstEntryAtTheTop($"page {page}");
        }
        Assert.True(top <= 40, $"paging up stopped at entry {top}");

        // then a wheel step at a time to the very top
        for (var step = 0; sv.Offset.Y > 0 && step < 400; step++)
        {
            top = await ScrollUp(list, 50, $"{agent}, wheel step {step}");
            FirstEntryAtTheTop($"wheel step {step}");
        }
        Assert.Equal(0, sv.Offset.Y);
        Assert.Equal(0, TopShown(list));
        FirstEntryAtTheTop("at the top");
        app.Shot($"{agent}-top");
    }
}
