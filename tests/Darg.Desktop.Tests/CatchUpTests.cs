using Avalonia.Headless.XUnit;
using Darg.Core;
using Darg.Core.Tests;
using Darg.Desktop.ViewModels;

namespace Darg.Desktop.Tests;

public class CatchUpTests
{
    [AvaloniaFact]
    public async Task Catch_me_up_shows_a_summary_and_leaves_the_transcript_unchanged()
    {
        using var app = DargApp.Make();
        await app.Start();
        var agent = app.Agents.Start("hello there", app.Repo, name: "Catch up");
        await app.Until(() => agent.Items.OfType<TextItem>().Any(t => !t.Partial) && !agent.Working, "the agent's first reply");
        var before = agent.Items.Select(i => i.GetType().Name + (i as NoteItem)?.Text + (i as TextItem)?.Text).ToList();
        Assert.False(agent.HasCatchUp);

        agent.Launcher = new FakeAgentLauncher { Claude = null };
        agent.CatchUpCommand.Execute(null);
        await app.Until(() => agent.HasCatchUp && !agent.CatchingUp && agent.CatchUpText != "Catching you up…", "the summary to arrive");

        Assert.False(string.IsNullOrWhiteSpace(agent.CatchUpText));
        Assert.Equal(before, agent.Items.Select(i => i.GetType().Name + (i as NoteItem)?.Text + (i as TextItem)?.Text).ToList());
    }
}
