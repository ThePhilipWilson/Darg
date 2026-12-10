using Avalonia.Headless.XUnit;
using Darg.Core;
using Darg.Desktop.ViewModels;

namespace Darg.Desktop.Tests;

/// <summary>WOR-0439: the worktree sweep removed <c>qa/wor0347</c> while WOR-0347's Full sweep QA stage was live and a test
/// run was waiting in it. A live flow-stage agent on a card keeps that card's worktrees through a sweep and a card
/// clean-up, and a worktree a program is working in is held, not removed.</summary>
public class LiveQaWorktreeTests
{
    static string MakeQaTree(DargApp app, string card)
    {
        var exclude = Path.Combine(app.Repo, ".git", "info", "exclude");
        if (!File.ReadAllText(exclude).Contains(".claude/worktrees/")) File.AppendAllText(exclude, "\n.claude/worktrees/\n");
        var tree = Path.Combine(app.Repo, ".claude", "worktrees", "qa", card.Replace("-", "").ToLowerInvariant());
        DargApp.Git(app.Repo, "worktree", "add", "-q", "--detach", tree, "HEAD");
        Directory.CreateDirectory(Path.Combine(tree, ".shots"));
        return tree;
    }

    [AvaloniaFact]
    public async Task A_live_flow_stage_keeps_its_cards_qa_worktree_through_a_sweep_and_a_card_clean_up()
    {
        using var app = DargApp.Make();
        var card = app.Card("fix the logo aliasing", "To Do", "The logo's edges are jagged.");
        await app.Start();
        using var turns = app.HoldTurns();
        var flow = app.Agents.Flows.First();
        await app.Api("run-flow", new { project = "proj", card = card.Id, flow = flow.Name });
        await app.Until(() => app.Agents.Agents.Any(a => a.CardId == card.Id && a.Purpose == AgentPurposes.Flow), "a flow stage on the card");
        var tree = MakeQaTree(app, card.Id);

        await app.Agents.Worktrees.SweepNow(idle: TimeSpan.Zero, leftoverAge: TimeSpan.Zero);
        Assert.True(Directory.Exists(tree), "the sweep removed a live flow stage's QA worktree");
        Assert.Contains(app.Agents.Worktrees.Kept, k => k.Card == card.Id);

        Assert.Empty(AgentWorktrees.ForCard(app.Repo, card.Id, c => string.Equals(c, card.Id, StringComparison.OrdinalIgnoreCase)).Removed);
        Assert.True(Directory.Exists(tree), "the card's clean-up removed a live flow stage's QA worktree");
        turns.Release();
    }

    [AvaloniaFact]
    public async Task A_card_taken_up_while_a_sweep_waits_is_checked_again_before_its_worktree_goes()
    {
        using var app = DargApp.Make();
        var card = app.Card("fix the logo aliasing", "To Do", "The logo's edges are jagged.");
        await app.Start();
        var tree = MakeQaTree(app, card.Id);
        var asked = 0;
        // free when the sweep began, an agent on it by the time it reaches the worktree
        var swept = AgentWorktrees.Sweep(app.Repo, _ => asked++ > 0, TimeSpan.Zero);
        Assert.True(Directory.Exists(tree), "a worktree whose card was taken up meanwhile was removed");
        Assert.Empty(swept.Removed);
    }

    [AvaloniaFact]
    public async Task A_worktree_a_program_is_working_in_is_held_not_removed()
    {
        using var app = DargApp.Make();
        var card = app.Card("fix the logo aliasing", "To Do", "The logo's edges are jagged.");
        await app.Start();
        var tree = MakeQaTree(app, card.Id);
        var psi = new System.Diagnostics.ProcessStartInfo("pwsh", "-NoProfile -Command Start-Sleep 90")
            { WorkingDirectory = Path.Combine(tree, ".shots"), UseShellExecute = false, CreateNoWindow = true };
        using var waiting = System.Diagnostics.Process.Start(psi)!;
        try
        {
            await Task.Delay(1500);
            Assert.False(waiting.HasExited, "the waiting process ended on its own");
            Assert.True(AgentWorktrees.Held(tree), "a folder a program is working in did not read as held");
            var w = AgentWorktrees.Registered(app.Repo).Single(x => x.Path.StartsWith(Path.GetFullPath(tree), StringComparison.OrdinalIgnoreCase));
            var kept = AgentWorktrees.Remove(app.Repo, w);
            Assert.NotNull(kept);
            Assert.True(kept!.InUse);
            Assert.True(Directory.Exists(tree));
        }
        finally { waiting.Kill(true); }
    }
}
