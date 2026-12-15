using Avalonia.Headless.XUnit;
using Darg.Core;
using Darg.Desktop.ViewModels;

namespace Darg.Desktop.Tests;

/// <summary>WOR-0390: a card renumbered by a sync round (MER-0007) reaches the agent at work on it however the instance's files
/// read at that moment. The app used to find the renumbered card's project by asking <see cref="ProjectData.Root"/> for each
/// project's <c>.darg</c>, which reads instance.json (from DARG_HOME) again whenever its write time moved; a read that failed
/// (the file held by a scan or another write, as on a loaded machine) made that the legacy folder, no project matched, and the
/// renumber was dropped without a word, so RenumberSyncTests' agent waited 30 s on S-0002 in a full run.</summary>
public class RenumberFollowTests
{
    [AvaloniaFact]
    public async Task A_renumber_reaches_the_cards_agent_while_instance_json_is_held()
    {
        using var app = DargApp.MakeWithBoardsInDarg();
        var card = BoardStore.Create(DiskFileStore.Instance, app.BoardFolder, "polish the coins", "");
        await app.Start();
        using var hold = app.HoldTurns();
        await app.Api("work-on", new { project = "proj", card = card.Id });
        await app.Until(() => app.Agents.Agents.Any(a => a.CardId == card.Id && a.State is AgentState.Working), $"the agent at work on {card.Id}");
        var agent = app.Agents.Agents.Single(a => a.CardId == card.Id);
        var to = "T-0099";

        // instance.json written since the last look, and held so nothing can read it, while the round renumbers the card
        var instance = Path.Combine(app.Home, "instance.json");
        File.SetLastWriteTimeUtc(instance, DateTime.UtcNow.AddMinutes(1));
        using (new FileStream(instance, FileMode.Open, FileAccess.ReadWrite, FileShare.None))
        {
            var scope = RenumberScope.ForRepo(app.Repo);
            var raised = 0;
            Action<RenumberScope, CardRenumbered> seen = (_, _) => Interlocked.Increment(ref raised);
            CardRenumber.Renumbered += seen;
            try { await Task.Run(() => CardRenumber.Apply(Darg.Core.Platform.Adapters.DiskFileStore.Instance, scope, card.Id, to)); }
            finally { CardRenumber.Renumbered -= seen; }
            await app.Until(() => agent.CardId == to, $"the agent to take {to}", () =>
                $"the agent is on {agent.CardId}, listed: {app.Agents.Agents.Contains(agent)}; raised {raised}; project found: " +
                $"{MainViewModel.RenumberedProject(app.Main.Projects, scope)?.Config.Id ?? "none"}; repos {string.Join(", ", app.Project.Config.Repos)} vs {app.Repo}");
        }
        Assert.Contains(agent.Items.OfType<NoteItem>(), n => n.Text.Contains($"so its card is {to} now"));
        hold.Release();
        Assert.Equal("", app.Crashes());
    }
}
