using Avalonia;
using Avalonia.Controls;
using Avalonia.Headless.XUnit;
using Avalonia.VisualTree;
using Darg.Core;
using Darg.Desktop.ViewModels;

namespace Darg.Desktop.Tests;

/// <summary>WOR-0287: an agent named in Fettle's reply as [id](agent:id) is a link, and a click opens it on the Agents page.</summary>
public class AgentLinkTests
{
    static void Click(Avalonia.Visual c)
    {
        var top = TopLevel.GetTopLevel(c)!;
        var at = c.TranslatePoint(new Avalonia.Point(c.Bounds.Width / 2, c.Bounds.Height / 2), top)!.Value;
        Avalonia.Headless.HeadlessWindowExtensions.MouseMove(top, at);
        Avalonia.Headless.HeadlessWindowExtensions.MouseDown(top, at, Avalonia.Input.MouseButton.Left);
        Avalonia.Headless.HeadlessWindowExtensions.MouseUp(top, at, Avalonia.Input.MouseButton.Left);
    }

    [AvaloniaFact]
    public async Task An_agent_link_in_Fettles_reply_opens_that_agent_on_the_Agents_page()
    {
        using var app = DargApp.Make();
        await app.Start();
        var one = app.Agents.Start("look at the code", purpose: AgentPurposes.Chat);
        var other = app.Agents.Start("look at the docs", purpose: AgentPurposes.Chat);
        app.Agents.Selected = other;
        AgentStore.Save(AgentStore.ChatsFolder("proj", app.Home, app.UserHomeFolder), new AgentRecord
        {
            Id = "chat-agent", Name = "Agent chat", Cwd = app.Home, Project = "proj", Created = DateTime.Now, Updated = DateTime.Now,
            Items = [new ItemRecord { Kind = "user", Text = "what is running?" }, new ItemRecord { Kind = "text", Text = $"It is [{one.Id}]({AgentLinks.Scheme}{one.Id}) on the code." }],
        });
        await app.Api("show", new { project = "proj", section = "Home" });
        var fettle = app.Main.Mascot;
        fettle.ShowProject(null);
        fettle.SelectedChat = fettle.Chats.Single(c => c.Id == "chat-agent");
        fettle.Open = true;
        await DargApp.Settle(200);

        var links = app.Window.GetVisualDescendants().OfType<TextBlock>()
            .Where(t => ToolTip.GetTip(t) as string == $"Open agent {one.Id}" && t.IsEffectivelyVisible).ToList();
        app.Shot("agent-link");
        Assert.Single(links);
        Assert.Equal(Section.Home, app.Project.Section);
        Click(links[0]);
        await DargApp.Settle();

        Assert.Equal(Section.Agents, app.Project.Section);
        Assert.Same(one, app.Agents.Selected);
        Assert.Equal("", app.Crashes());
    }

    [AvaloniaFact]
    public async Task A_link_to_an_agent_nobody_has_does_nothing()
    {
        using var app = DargApp.Make();
        await app.Start();
        Assert.False(app.Main.OpenAgentLink("ffffffffff"));
        Assert.Equal("", app.Crashes());
    }
}
