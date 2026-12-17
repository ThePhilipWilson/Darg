using Avalonia;
using Avalonia.Automation;
using Avalonia.Controls;
using Avalonia.Headless;
using Avalonia.Headless.XUnit;
using Avalonia.Input;
using Avalonia.VisualTree;
using Darg.Core;
using Darg.Desktop.ViewModels;

namespace Darg.Desktop.Tests;

/// <summary>WOR-0251: having scrolled to an agent's question and answered it, the person stays with the agent. The
/// view didn't follow: scrolled up from the end (stick off, the options on screen but not the last pixel), the answer
/// folded the question away (its options and answer box went), the end of the transcript came up past the view, so the
/// view slid back up the history, and what the agent did next ran on below it unseen.</summary>
public class AnswerStaysTests
{
    static List<ItemRecord> History() => Enumerable.Range(0, 120).Select(i => (i % 4) switch
    {
        0 => new ItemRecord { Kind = "user", Text = $"message {i}" },
        1 => new ItemRecord { Kind = "text", Text = $"Reply {i}.\n\n- one point\n- another point\n\nAnd a closing line." },
        2 => new ItemRecord { Kind = "tool", Name = "Read", Summary = $"src/File{i}.cs", Result = string.Join("\n", Enumerable.Range(0, 8).Select(n => $"line {n} of the file")) },
        _ => new ItemRecord { Kind = "note", Text = $"note {i}" },
    }).ToList();

    static void Click(Visual c)
    {
        var top = TopLevel.GetTopLevel(c)!;
        var at = c.TranslatePoint(new Point(c.Bounds.Width / 2, c.Bounds.Height / 2), top)!.Value;
        Avalonia.Headless.HeadlessWindowExtensions.MouseMove(top, at);
        Avalonia.Headless.HeadlessWindowExtensions.MouseDown(top, at, MouseButton.Left);
        Avalonia.Headless.HeadlessWindowExtensions.MouseUp(top, at, MouseButton.Left);
    }

    static ItemsControl Named(DargApp app, string name) => app.Window.GetVisualDescendants().OfType<ItemsControl>()
        .Single(c => c.IsEffectivelyVisible && AutomationProperties.GetName(c) == name);

    static ScrollViewer ScrollOf(ItemsControl list) => list.GetVisualAncestors().OfType<ScrollViewer>().First();

    /// <summary>Where an entry is on screen: its top and bottom in the scroll viewer's view, or null if not built.</summary>
    static (double Top, double Bottom)? OnScreen(ItemsControl list, object item) =>
        list.ContainerFromItem(item) is Control c && c.IsEffectivelyVisible && c.TranslatePoint(new Point(0, 0), ScrollOf(list)) is { } p
            ? (p.Y, p.Y + c.Bounds.Height) : null;

    static bool Shows(ItemsControl list, object item) =>
        OnScreen(list, item) is { } at && at.Bottom > 0 && at.Top < ScrollOf(list).Viewport.Height;

    static string Where(ItemsControl list)
    {
        var sv = ScrollOf(list);
        return $"offset {sv.Offset.Y:0}, extent {sv.Extent.Height:0}, viewport {sv.Viewport.Height:0}";
    }

    /// <summary>The person scrolls down to the question until its options are in view, the last of them just above the
    /// bottom of the view (not to the very end: the answer box is under them), and picks one.</summary>
    static async Task ScrollToTheOptionsAndPick(DargApp app, ItemsControl list, string label)
    {
        var sv = ScrollOf(list);
        Button Option(string l) => list.GetVisualDescendants().OfType<Button>()
            .Single(b => b.IsEffectivelyVisible && b.DataContext is QuestionOption o && o.Label == l);
        var last = list.GetVisualDescendants().OfType<Button>().Last(b => b.IsEffectivelyVisible && b.DataContext is QuestionOption);
        var bottom = last.TranslatePoint(new Point(0, last.Bounds.Height), sv)!.Value.Y;
        sv.Offset = new Vector(0, sv.Offset.Y + bottom - sv.Viewport.Height + 12);
        await DargApp.Settle(200);
        Assert.True(sv.Offset.Y < sv.Extent.Height - sv.Viewport.Height - 60, $"scrolled to the options, short of the end: {Where(list)}");
        Click(Option(label));
    }

    [AvaloniaFact]
    public Task Answering_a_question_scrolled_to_in_the_Agents_view_stays_with_the_agent() =>
        AnswerAndStay((app, list) => ScrollToTheOptionsAndPick(app, list, "Main"), "Main");

    /// <summary>The same with an answer of the person's own, typed under the options and sent with Enter.</summary>
    [AvaloniaFact]
    public Task Typing_an_answer_of_ones_own_stays_with_the_agent_too() =>
        AnswerAndStay(async (app, list) =>
        {
            var sv = ScrollOf(list);
            var box = list.GetVisualDescendants().OfType<TextBox>().Single(b => b.IsEffectivelyVisible && b.DataContext is QuestionGroup);
            box.Focus();
            app.Window.KeyTextInput("Somewhere else");
            await DargApp.Settle(100);
            // the box's lower part under the bottom edge of the view, as it is scrolled to after typing
            var bottom = box.TranslatePoint(new Point(0, box.Bounds.Height), sv)!.Value.Y;
            sv.Offset = new Vector(0, sv.Offset.Y + bottom - sv.Viewport.Height - 30);
            await DargApp.Settle(200);
            Assert.True(sv.Offset.Y < sv.Extent.Height - sv.Viewport.Height - 50, $"typing short of the end: {Where(list)}");
            app.Window.KeyPress(Key.Enter, RawInputModifiers.None, PhysicalKey.Enter, null);
        }, "Somewhere else");

    static async Task AnswerAndStay(Func<DargApp, ItemsControl, Task> answer, string picked, [System.Runtime.CompilerServices.CallerMemberName] string test = "")
    {
        using var app = DargApp.Make(test);
        AgentStore.Save(AgentStore.Folder("proj", app.Home, app.UserHomeFolder), new AgentRecord
        {
            Id = "asker", Name = "Asking chat", Cwd = app.Repo, Project = "proj", Purpose = AgentPurposes.Chat, SessionId = "session-asker",
            Created = DateTime.Now.AddMinutes(-30), Updated = DateTime.Now.AddMinutes(-30), Items = History(),
        });
        await app.Start();
        await app.Api("show", new { project = "proj", section = "Agents" });
        await app.Api("show", new { project = "proj", agent = "asker" });
        var agent = app.Agents.Find("asker")!;
        var list = Named(app, "Transcript");
        var sv = ScrollOf(list);

        // reading up the history when it asks: the view stays where the person is reading
        await DargApp.Settle(300);
        sv.Offset = new Vector(0, sv.Extent.Height / 2);
        await DargApp.Settle(300);
        await app.Api("say", new { id = "asker", text = "FAKE_ASK go" });
        await app.Until(() => agent.State == AgentState.NeedsYou, "the agent to ask");
        var question = agent.Items.OfType<QuestionItem>().Single();
        await DargApp.Settle(300);
        Assert.False(Shows(list, question), "the view kept to the history while the question came");

        // down to the question, its options in view, and a pick
        sv.ScrollToEnd();
        await DargApp.Settle(300);
        await answer(app, list);
        app.Shot("answered");

        // the agent carries on, and the person sees it do so: the answered question and the reply after it
        await app.Until(() => agent.Items.OfType<TextItem>().Any(t => t.Text == "Picked: " + picked), "the agent's reply to the answer");
        await app.Until(() => agent.State != AgentState.Working, "its turn to end");
        await DargApp.Settle(300);
        app.Shot("after");
        var reply = agent.Items.OfType<TextItem>().Last(t => t.Text == "Picked: " + picked);
        Assert.True(Shows(list, reply), $"the agent's reply to the answer shows: {Where(list)}");
        Assert.True(sv.Offset.Y >= sv.Extent.Height - sv.Viewport.Height - 2, $"following the agent at the end: {Where(list)}");
        Assert.Equal("", app.Crashes());
    }

    /// <summary>Answered somewhere else (its card's panel, the phone) while the person reads back up the transcript, the
    /// question isn't on screen: the view stays where they are reading.</summary>
    [AvaloniaFact]
    public async Task Answered_elsewhere_while_reading_the_history_the_view_stays_put()
    {
        using var app = DargApp.Make();
        AgentStore.Save(AgentStore.Folder("proj", app.Home, app.UserHomeFolder), new AgentRecord
        {
            Id = "asker", Name = "Asking chat", Cwd = app.Repo, Project = "proj", Purpose = AgentPurposes.Chat, SessionId = "session-asker",
            Created = DateTime.Now.AddMinutes(-30), Updated = DateTime.Now.AddMinutes(-30), Items = History(),
        });
        await app.Start();
        await app.Api("show", new { project = "proj", section = "Agents" });
        await app.Api("show", new { project = "proj", agent = "asker" });
        var agent = app.Agents.Find("asker")!;
        await app.Api("say", new { id = "asker", text = "FAKE_ASK go" });
        await app.Until(() => agent.State == AgentState.NeedsYou, "the agent to ask");
        var list = Named(app, "Transcript");
        var sv = ScrollOf(list);
        await DargApp.Settle(300);
        sv.Offset = new Vector(0, sv.Extent.Height / 2);
        await DargApp.Settle(300);
        var reading = agent.Items.First(i => Shows(list, i));
        Assert.IsNotType<QuestionItem>(reading);
        var question = agent.Items.OfType<QuestionItem>().Single();

        question.Questions.Single().Options.Single(o => o.Label == "Main").Command.Execute(null); // as the card panel's pick does
        await app.Until(() => agent.Items.OfType<TextItem>().Any(t => t.Text == "Picked: Main"), "the agent's reply to the answer");
        await app.Until(() => agent.State != AgentState.Working, "its turn to end");
        await DargApp.Settle(300);
        Assert.True(Shows(list, reading), $"still reading the same place: {Where(list)}");
        Assert.Equal("", app.Crashes());
    }
}
