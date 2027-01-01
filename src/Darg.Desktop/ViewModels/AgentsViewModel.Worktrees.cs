using Darg.Core;

namespace Darg.Desktop.ViewModels;

public partial class AgentsViewModel
{
    WorktreeTending? _worktrees;

    public WorktreeTending Worktrees => _worktrees ??= new WorktreeTending(Services.Files,
        () => project.Repos.Where(Services.Files.DirectoryExists).ToList(), BusyCards, Services.Clock, Services.Timers);

    internal IReadOnlySet<string> BusyCards() =>
        Agents.Where(a => a.CardId is not null && !a.Gone && (a.IsLiveOnCard || a.InBackground || a.State is not (AgentState.Saved or AgentState.Exited)))
            .Select(a => a.CardId!).ToHashSet(StringComparer.OrdinalIgnoreCase);

    void WorktreesAfterForget(AgentViewModel a)
    {
        if (_closed || a.CardId is not { } card || BusyCards().Contains(card)) return;
        Worktrees.CardDone(card);
    }
}
