using Avalonia.Headless.XUnit;
using Darg.Core;
using Darg.Desktop.ViewModels;

namespace Darg.Desktop.Tests;

/// <summary>WOR-0268: a card started with Work on (or Work All) and no flow chosen runs the project's default flow: Full sweep
/// unless Setup says another, or none for the plain agent. A queue's own choice and a flow picked on the card still win.</summary>
public class DefaultFlowTests
{
    [AvaloniaFact]
    public async Task Work_on_a_backlog_card_runs_Full_sweep_with_no_flow_chosen()
    {
        using var app = DargApp.Make();
        var card = app.Card("FAKE_VERDICT PASS a sound change", "Backlog");
        await app.Start();
        var claude = new MemoryClaude(app);
        using var turns = claude.Hold(); // a flow's turns end in an instant otherwise, and its agents with them
        app.Project.Config.DefaultFlow = null;
        await app.Api("work-on", new { project = "proj", card = card.Id });
        await app.Until(() => app.Agents.ForCard(card.Id)?.Flow is not null, "Work on to run a flow");
        Assert.Equal(FlowStore.FullSweepName, app.Agents.ForCard(card.Id)!.Flow!.Name);
        Assert.Equal("", app.Crashes());
    }

    [AvaloniaFact]
    public async Task Setup_can_pick_another_flow_or_none()
    {
        using var app = DargApp.Make();
        var plain = app.Card("a plain change", "Backlog");
        var other = app.Card("another change", "Backlog");
        await app.Start();
        // none: the plain card agent, as before
        app.Project.Config.DefaultFlow = FlowStore.NoFlow;
        await app.Api("work-on", new { project = "proj", card = plain.Id });
        await app.Until(() => app.Agents.ForCard(plain.Id) is not null, "the plain agent");
        Assert.Null(app.Agents.ForCard(plain.Id)!.Flow);
        // another flow by name
        var named = FlowStore.ForProject(app.Project.Config.Id, app.Main.Files, app.Home).First(f => !f.Name.Equals(FlowStore.FullSweepName, StringComparison.OrdinalIgnoreCase)).Name;
        app.Project.Config.DefaultFlow = named;
        await app.Api("work-on", new { project = "proj", card = other.Id });
        await app.Until(() => app.Agents.ForCard(other.Id)?.Flow is not null, "the named flow");
        Assert.Equal(named, app.Agents.ForCard(other.Id)!.Flow!.Name);
        Assert.Equal("", app.Crashes());
    }

    [Fact]
    public void The_default_name_is_Full_sweep_unless_set_and_none_means_the_plain_agent()
    {
        Assert.Equal(FlowStore.FullSweepName, FlowStore.DefaultName(null));
        Assert.Equal(FlowStore.FullSweepName, FlowStore.DefaultName("  "));
        Assert.Equal("Mine", FlowStore.DefaultName(" Mine "));
        Assert.Null(FlowStore.DefaultName("None"));
    }

    [AvaloniaFact]
    public async Task A_queue_with_the_plain_agent_ignores_the_default_flow()
    {
        using var app = DargApp.Make();
        var card = app.Card("a plain queued change", "Backlog");
        await app.Start();
        await app.Api("queue-new", new { project = "proj", name = "Plain", cards = new[] { card.Id }, flow = "none" });
        await app.Api("queue-run", new { project = "proj", queue = "Plain" });
        await app.Until(() => app.Agents.ForCard(card.Id) is not null, "the queue's agent");
        Assert.Null(app.Agents.ForCard(card.Id)!.Flow);
    }
}
