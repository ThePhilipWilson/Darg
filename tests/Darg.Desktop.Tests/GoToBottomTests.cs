using Avalonia;
using Avalonia.Automation;
using Avalonia.Controls;
using Avalonia.Headless.XUnit;
using Avalonia.Interactivity;
using Avalonia.VisualTree;
using Darg.Desktop.ViewModels;
using Darg.Desktop.Views;

namespace Darg.Desktop.Tests;

/// <summary>WOR-0252: scrolled up in an agent's transcript, a button takes the person back to the newest entries;
/// while the agent waits on them (a question at the end, out of view) it stands out and says so.</summary>
public class GoToBottomTests
{
    [AvaloniaFact]
    public async Task Scrolled_up_a_button_goes_to_the_newest_and_stands_out_while_the_agent_asks()
    {
        using var app = DargApp.Make();
        await app.Start();
        await app.Api("show", new { project = "proj", section = "Agents" });

        // a real agent asking a question, with a long history above it
        await app.Api("start-agent", new { project = "proj", prompt = "which board? FAKE_ASK" });
        var agent = Assert.Single(app.Agents.Agents);
        await app.Until(() => agent.NeedsYou && agent.Items.OfType<QuestionItem>().Any(q => q.Pending), "the agent to ask");
        for (var i = 0; i < 300; i++) agent.Items.Insert(0, new NoteItem($"earlier note {i}", false));
        await app.Api("show", new { project = "proj", agent = agent.Id });
        await DargApp.Settle(200);

        var list = app.Window.GetVisualDescendants().OfType<ItemsControl>().First(c => AutomationProperties.GetName(c) == "Transcript");
        var sv = list.GetVisualAncestors().OfType<ScrollViewer>().First();
        var button = app.Window.GetVisualDescendants().OfType<GoToBottom>().First(b => b.Name == "ToBottom");
        await app.Until(() => AtBottom(sv), "the transcript to open at its newest entry");
        Assert.False(button.IsVisible, "no button at the bottom");

        // scrolled up while it asks: the button shows, in the accent, saying an answer waits below
        sv.Offset = new Vector(0, 0);
        await DargApp.Settle(200);
        await app.Until(() => button.IsEffectivelyVisible, "the button to show once scrolled up");
        Assert.Contains(":needs", button.Classes); // it stands out while the agent waits on an answer
        Assert.Equal(GoToBottom.Waiting, button.Content);
        app.Shot("go-to-bottom-needs-you");

        // a click goes to the newest, where the question is, and the button goes
        button.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
        var question = agent.Items.Count - 1 - agent.Items.Reverse().TakeWhile(i => i is not QuestionItem).Count();
        await app.Until(() => AtBottom(sv) && !button.IsVisible && Shows(list, sv, question), "the click to reach the question at the end");

        // and it follows again: a new entry is kept in view
        agent.Items.Add(new NoteItem("a new line", false));
        await app.Until(() => AtBottom(sv), "following again after the click");

        // answered (not waiting on the person), scrolled up shows the plain button
        agent.State = AgentState.Idle;
        sv.Offset = new Vector(0, 0);
        await DargApp.Settle(200);
        await app.Until(() => button.IsEffectivelyVisible, "the button to show again");
        Assert.DoesNotContain(":needs", button.Classes);
        Assert.Equal(GoToBottom.Plain, button.Content);
        app.Shot("go-to-bottom-plain");
        Assert.Equal("", app.Crashes());
    }

    static bool Shows(ItemsControl list, ScrollViewer sv, int index) => list.ContainerFromIndex(index) is Control c && c.IsEffectivelyVisible
        && c.TranslatePoint(new Point(0, 0), sv) is { } p && p.Y < sv.Viewport.Height && p.Y + c.Bounds.Height > 0;

    static bool AtBottom(ScrollViewer sv) => sv.Offset.Y >= sv.Extent.Height - sv.Viewport.Height - 2;
}
