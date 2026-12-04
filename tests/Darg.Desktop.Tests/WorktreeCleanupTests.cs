using Avalonia.Controls;
using Avalonia.Headless.XUnit;
using Avalonia.VisualTree;
using Darg.Core;
using Darg.Desktop.ViewModels;

namespace Darg.Desktop.Tests;

/// <summary>WOR-0275: a card's worktree goes once its agent has finished and is forgotten, unless it holds work, which is
/// kept and flagged in Setup; past the size warning the footer and Setup say so.</summary>
public class WorktreeCleanupTests
{
    static string MakeWorktree(DargApp app, string card)
    {
        // build output is ignored, as a real repo's .gitignore has it: not work (the exclude file is shared by worktrees)
        var exclude = Path.Combine(app.Repo, ".git", "info", "exclude");
        if (!File.ReadAllText(exclude).Contains("bin/")) File.AppendAllText(exclude, "\nbin/\n.claude/worktrees/\n");
        var tree = Path.Combine(app.Repo, ".claude", "worktrees", card.ToLowerInvariant());
        DargApp.Git(app.Repo, "worktree", "add", "-q", tree, "-b", card.ToLowerInvariant(), "HEAD");
        Directory.CreateDirectory(Path.Combine(tree, "bin"));
        File.WriteAllText(Path.Combine(tree, "bin", "build.dll"), new string('x', 8192));
        return tree;
    }

    /// <summary>A work agent on the card, run to the end of its turn and gone from the list (as a finished task goes).</summary>
    static async Task FinishAgentOn(DargApp app, Card card)
    {
        var agent = app.Agents.Start($"Work on {card.Id}: {card.Title}", cardId: card.Id, name: card.Id, purpose: AgentPurposes.Work);
        await app.Until(() => !app.Agents.Agents.Contains(agent) || agent.State == AgentState.Idle, $"{card.Id}'s agent to finish its turn");
        if (app.Agents.Agents.Contains(agent)) app.Agents.ForgetCommand.Execute(agent);
    }

    [AvaloniaFact]
    public async Task A_finished_cards_worktree_goes_and_one_holding_work_is_kept_and_flagged()
    {
        var (afterForget, retry) = (WorktreeTending.AfterForget, WorktreeTending.Retry);
        WorktreeTending.AfterForget = TimeSpan.FromMilliseconds(50);
        WorktreeTending.Retry = TimeSpan.FromMilliseconds(500);
        try
        {
            using var app = DargApp.Make();
            var clean = app.Card("Clean work", "To Do");
            var dirty = app.Card("Unsaved work", "To Do");
            await app.Start();
            var cleanTree = MakeWorktree(app, clean.Id);
            var dirtyTree = MakeWorktree(app, dirty.Id);
            File.WriteAllText(Path.Combine(dirtyTree, "half-done.txt"), "not committed");
            var tending = app.Agents.Worktrees;
            app.Main.WorktreeWarnGb = 0.000001; // a few KB: the build output is past it

            await FinishAgentOn(app, clean);
            // the note is written once the removal has finished (git deletes the folder before it forgets the worktree)
            await app.Until(() => tending.Note.Length > 0, "the finished card's worktree to be looked at");
            Assert.False(Directory.Exists(cleanTree), $"the finished card's worktree is still there: {tending.Note} " +
                string.Join("; ", tending.Kept.Select(k => k.Text)) + $" (agents on it: {string.Join(", ", app.Agents.Agents.Where(a => a.CardId == clean.Id).Select(a => a.State))})");
            Assert.DoesNotContain(clean.Id.ToLowerInvariant(), Git(app.Repo, "worktree", "list"));
            Assert.Contains(clean.Id.ToLowerInvariant(), Git(app.Repo, "branch", "--list", clean.Id.ToLowerInvariant())); // the branch stays

            await FinishAgentOn(app, dirty);
            await app.Until(() => tending.Kept.Any(k => k.Card == dirty.Id), "the card with unsaved work to be kept and listed");
            var kept = tending.Kept.Single(k => k.Card == dirty.Id);
            Assert.True(kept.HoldsWork);
            Assert.Contains("1 change not committed", kept.Text);
            Assert.True(File.Exists(Path.Combine(dirtyTree, "half-done.txt")));

            // the size, past the warning: the footer says it, and Setup shows it with the kept worktree flagged
            await tending.MeasureNow();
            Assert.NotNull(tending.Warning);
            Assert.Contains("agent worktrees take", app.Project.StatusLine);
            Assert.Contains("1 kept with work in them: see Setup", app.Project.StatusLine);
            app.Main.OpenSetupCommand.Execute(null);
            var setup = app.Main.Setup!.Projects.Single();
            Assert.Same(tending, setup.Worktrees);
            Assert.True(setup.HasWorktrees);
            TextBlock? Flagged() => app.Window.GetVisualDescendants().OfType<TextBlock>()
                .FirstOrDefault(t => t.IsEffectivelyVisible && t.Text?.StartsWith("⚑ kept " + dirty.Id.ToLowerInvariant(), StringComparison.Ordinal) == true);
            await app.Until(() => Flagged() is not null, "Setup to flag the kept worktree");
            Flagged()!.BringIntoView();
            await DargApp.Settle(200);
            app.Shot("setup-worktrees");
        }
        finally { (WorktreeTending.AfterForget, WorktreeTending.Retry) = (afterForget, retry); }
    }

    static string Git(string repo, params string[] args)
    {
        var psi = new System.Diagnostics.ProcessStartInfo("git") { WorkingDirectory = repo, RedirectStandardOutput = true, UseShellExecute = false };
        foreach (var a in args) psi.ArgumentList.Add(a);
        using var p = System.Diagnostics.Process.Start(psi)!;
        var output = p.StandardOutput.ReadToEnd();
        p.WaitForExit();
        return output;
    }
}
