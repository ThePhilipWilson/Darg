using Avalonia.Controls;
using Avalonia.Controls.Primitives;
using Avalonia.Headless.XUnit;
using Avalonia.VisualTree;
using Darg.Desktop.ViewModels;

namespace Darg.Desktop.Tests;

/// <summary>WOR-0470: the Agents view's Needs you chip shows only the agents waiting on the person; off brings the list back.</summary>
public class AgentsNeedsYouFilterTests
{
    [AvaloniaFact]
    public async Task Needs_you_chip_shows_only_agents_waiting_on_you_and_off_restores_the_list()
    {
        using var app = DargApp.Make();
        var asking = app.Card("FAKE_ASK pick a board", "To Do");
        var plain = app.Card("plain work", "To Do");
        await app.Start();
        await app.Api("show", new { project = "proj", section = "Agents" });

        await app.Api("work-on", new { project = "proj", card = asking.Id });
        var asker = app.Agents.Agents.Single(a => a.CardId == asking.Id);
        await app.Until(() => asker.State == AgentState.NeedsYou, "the first agent to ask");

        using var turns = app.HoldTurns();
        await app.Api("work-on", new { project = "proj", card = plain.Id });
        var other = app.Agents.Agents.Single(a => a.CardId == plain.Id);
        await app.Until(() => app.Agents.Listed.Contains(other), "the second agent listed");
        Assert.NotEqual(AgentState.NeedsYou, other.State);
        Assert.Contains(asker, app.Agents.Listed);

        var chip = await WaitChip(app);
        chip.IsChecked = true;
        await app.Until(() => app.Agents.NeedsYouOnly && !app.Agents.Listed.Contains(other), "the list to narrow to agents that need you");
        Assert.Equal([asker], app.Agents.Listed.ToList());

        chip.IsChecked = false;
        await app.Until(() => app.Agents.Listed.Contains(other) && app.Agents.Listed.Contains(asker), "the full list back");
        turns.Release();
        Assert.Equal("", app.Crashes());
    }

    static async Task<ToggleButton> WaitChip(DargApp app)
    {
        ToggleButton? chip = null;
        await app.Until(() => (chip = app.Window.GetVisualDescendants().OfType<ToggleButton>()
            .FirstOrDefault(b => b.IsEffectivelyVisible && b.Content as string == "Needs you")) is not null, "the Needs you chip");
        return chip!;
    }
}