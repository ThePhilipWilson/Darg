using Avalonia;
using Avalonia.Automation;
using Avalonia.Controls;
using Avalonia.Headless;
using Avalonia.Headless.XUnit;
using Avalonia.Input;
using Avalonia.VisualTree;
using Darg.Core;
using Darg.Desktop.ViewModels;
using Darg.Desktop.Views;

namespace Darg.Desktop.Tests;

/// <summary>WOR-0311: Ctrl+F in an agent's chat finds words in its transcript, says how many, highlights the entries
/// holding them, and Enter / Shift+Enter step between matches with the current one scrolled into view (built first,
/// since the transcript builds only what is on screen); Escape closes it.</summary>
public class TranscriptSearchTests
{
    const int Long = 300;
    static readonly int[] Needles = [12, 150, 150, 290]; // entry 150 holds it twice

    static List<ItemRecord> Transcript() => Enumerable.Range(0, Long).Select(i =>
    {
        var word = Needles.Contains(i) ? (Needles.Count(n => n == i) == 2 ? " a Haystack-needle here and a NEEDLE there" : " the needle") : "";
        return (i % 3) switch
        {
            0 => new ItemRecord { Kind = "user", Text = $"message {i}{word}" },
            1 => new ItemRecord { Kind = "text", Text = $"Reply {i}{word}.\n\n- one point\n- another point\n\nAnd a closing line." },
            _ => new ItemRecord { Kind = "tool", Name = "Bash", Summary = $"run step {i}", Result = $"output of step {i}{word}" },
        };
    }).ToList();

    [Fact]
    public void Search_counts_every_match_and_steps_round()
    {
        List<object?> items = [new UserItem("find the needle", DiskFileStore.Instance), new TextItem("no match"), new TextItem("Needle and needle"),
            new ToolItem { Name = "Grep", Summary = "needle in src" }, new NoteItem("nothing", false)];
        var s = new TranscriptSearch();
        Assert.Equal("", s.Text);
        s.Find(items, "needle");
        Assert.Equal(4, s.Count);
        Assert.Equal("4 of 4", s.Text); // starts at the newest
        Assert.Equal(3, s.CurrentMatch!.Value.Index);
        s.Next();
        Assert.Equal("1 of 4", s.Text);
        s.Previous(); s.Previous();
        Assert.Equal("3 of 4", s.Text);
        Assert.Equal((2, 1), (s.CurrentMatch!.Value.Index, s.CurrentMatch!.Value.InItem));
        Assert.Equal(3, s.Hits.Count);

        // the transcript grows: the same query keeps the current match
        items.Add(new TextItem("one more needle"));
        s.Find(items, "needle");
        Assert.Equal("3 of 5", s.Text);

        s.Find(items, "haystack");
        Assert.Equal("No matches", s.Text);
        Assert.Null(s.CurrentMatch);
        s.Next();
        Assert.Equal(-1, s.Current);
    }

    static ItemsControl Transcript(DargApp app) => app.Window.GetVisualDescendants().OfType<ItemsControl>()
        .Single(c => c.IsEffectivelyVisible && AutomationProperties.GetName(c) == "Transcript");

    static bool Shows(ItemsControl list, int index)
    {
        var sv = list.GetVisualAncestors().OfType<ScrollViewer>().First();
        return list.ContainerFromIndex(index) is Control c && c.IsEffectivelyVisible
            && c.TranslatePoint(new Point(0, 0), sv) is { } p && p.Y < sv.Viewport.Height && p.Y + c.Bounds.Height > 0;
    }

    static bool Current(ItemsControl list, int index) => list.ContainerFromIndex(index) is { } c && c.Classes.Contains("searchcurrent");

    [AvaloniaFact]
    public async Task Ctrl_F_finds_counts_and_steps_between_matches_and_Escape_closes()
    {
        using var app = DargApp.Make();
        AgentStore.Save(AgentStore.Folder("proj", app.Home, app.UserHomeFolder), new AgentRecord
        {
            Id = "searchme", Name = "Chat to search", Cwd = app.Repo, Project = "proj", Purpose = AgentPurposes.Chat, SessionId = "session-searchme",
            Created = DateTime.Now.AddMinutes(-30), Updated = DateTime.Now.AddMinutes(-30), Items = Transcript(),
        });
        await app.Start();
        await app.Api("show", new { project = "proj", section = "Agents" });
        await app.Api("show", new { project = "proj", agent = "searchme" });
        await DargApp.Settle(200);
        var list = Transcript(app);
        await app.Until(() => Shows(list, Long - 1), "the newest entry to show");
        var view = app.Window.GetVisualDescendants().OfType<AgentsView>().Single(v => v.IsEffectivelyVisible);
        var bar = view.FindControl<Border>("FindBar")!;
        var count = view.FindControl<TextBlock>("FindCount")!;
        Assert.False(bar.IsVisible);

        view.FindControl<TextBox>("ComposeBox")!.Focus(); // typing to the agent, say
        app.Window.KeyPress(Key.F, RawInputModifiers.Control, PhysicalKey.F, "f");
        await DargApp.Settle(30);
        Assert.True(bar.IsVisible, "Ctrl+F opens the search");
        app.Window.KeyTextInput("needle");
        await DargApp.Settle(60);
        Assert.Equal("4 of 4", count.Text);
        await app.Until(() => Shows(list, 290) && Current(list, 290), "the newest match to show, marked current");
        app.Shot("search-newest");

        // Enter: to the next, wrapping to the first, far up the transcript (not built until scrolled to)
        app.Window.KeyPress(Key.Enter, RawInputModifiers.None, PhysicalKey.Enter, null);
        await app.Until(() => count.Text == "1 of 4" && Shows(list, 12) && Current(list, 12), "the first match to be scrolled into view");
        Assert.Contains("searchhit", list.ContainerFromIndex(12)!.Classes);
        // its words are selected in the entry
        var spot = TranscriptFind.Locate(list.ContainerFromIndex(12)!, "needle", 0);
        Assert.NotNull(spot);
        app.Shot("search-first");

        app.Window.KeyPress(Key.Enter, RawInputModifiers.None, PhysicalKey.Enter, null);
        await app.Until(() => count.Text == "2 of 4" && Shows(list, 150) && Current(list, 150), "the second match");
        app.Window.KeyPress(Key.Enter, RawInputModifiers.None, PhysicalKey.Enter, null);
        await app.Until(() => count.Text == "3 of 4" && Shows(list, 150), "the second match in the same entry");

        // Shift+Enter: back
        app.Window.KeyPress(Key.Enter, RawInputModifiers.Shift, PhysicalKey.Enter, null);
        await app.Until(() => count.Text == "2 of 4", "back one");
        app.Window.KeyPress(Key.Enter, RawInputModifiers.Shift, PhysicalKey.Enter, null);
        app.Window.KeyPress(Key.Enter, RawInputModifiers.Shift, PhysicalKey.Enter, null);
        await app.Until(() => count.Text == "4 of 4" && Shows(list, 290), "back round to the newest");

        // the view stays on the match it was taken to as the agent writes on (it doesn't follow to the end)
        app.Window.KeyPress(Key.Enter, RawInputModifiers.None, PhysicalKey.Enter, null);
        await app.Until(() => count.Text == "1 of 4" && Shows(list, 12), "to the first again");
        app.Agents.Find("searchme")!.Items.Add(new NoteItem("a new line with another needle", false));
        await DargApp.Settle(100);
        Assert.Equal("1 of 5", count.Text);
        Assert.True(Shows(list, 12), "the view stays on the match");

        // Escape: closed, nothing marked
        app.Window.KeyPress(Key.Escape, RawInputModifiers.None, PhysicalKey.Escape, null);
        await DargApp.Settle(30);
        Assert.False(bar.IsVisible, "Escape closes the search");
        Assert.DoesNotContain(list.GetRealizedContainers(), c => c.Classes.Contains("searchhit") || c.Classes.Contains("searchcurrent"));
    }
}
