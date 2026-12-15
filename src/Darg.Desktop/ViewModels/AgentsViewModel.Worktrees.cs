using Darg.Core;

namespace Darg.Desktop.ViewModels;

/// <summary>The project's agent worktrees (WOR-0275): tended here, since it is the agents that make them and the agents
/// that say when a card is done with.</summary>
public partial class AgentsViewModel
{
    WorktreeTending? _worktrees;

    /// <summary>Removes a card's worktrees once its last agent goes, sweeps the rest and measures the folder.</summary>
    public WorktreeTending Worktrees => _worktrees ??= new WorktreeTending(
        () => project.Repos.Where(Directory.Exists).ToList(), BusyCards, Services.Clock, Services.Timers);

    /// <summary>The cards an agent here is still on: running, waiting on the person, waiting to start or carrying on after a
    /// usage reset, or with its session open (an idle agent may yet be sent more). A saved agent with its session closed
    /// doesn't count: its card's branch stays, and carrying it on checks the worktree out again (<see cref="CardTravel.Bring"/>).</summary>
    IReadOnlySet<string> BusyCards() =>
        Agents.Where(a => a.CardId is not null && !a.Gone && (a.IsLiveOnCard || a.InBackground || a.State is not (AgentState.Saved or AgentState.Exited)))
            .Select(a => a.CardId!).ToHashSet(StringComparer.OrdinalIgnoreCase);

    /// <summary>An agent on a card was forgotten: if no other agent here is on the card, its worktrees go.</summary>
    void WorktreesAfterForget(AgentViewModel a)
    {
        if (_closed || a.CardId is not { } card || BusyCards().Contains(card)) return;
        Worktrees.CardDone(card);
    }
}
