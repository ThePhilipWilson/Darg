using Darg.Core.Tests;
using Avalonia.Controls;
using Avalonia.Headless.XUnit;
using Avalonia.VisualTree;
using Darg.Core;
using Darg.Desktop.ViewModels;
using Microsoft.Extensions.Time.Testing;

namespace Darg.Desktop.Tests;

public class WorktreeCleanupTests
{
    static string MakeWorktree(DargApp app, string card)
    {
        var exclude = Path.Combine(app.Repo, ".git", "info", "exclude");
        if (!File.ReadAllText(exclude).Contains("bin/")) File.AppendAllText(exclude, "\nbin/\n.claude/worktrees/\n");
        var tree = Path.Combine(app.Repo, ".claude", "worktrees", card.ToLowerInvariant());
        DargApp.Git(app.Repo, "worktree", "add", "-q", tree, "-b", card.ToLowerInvariant(), "HEAD");
        Directory.CreateDirectory(Path.Combine(tree, "bin"));
        File.WriteAllText(Path.Combine(tree, "bin", "build.dll"), new string('x', 8192));
        return tree;
    }

    static async Task FinishAgentOn(DargApp app, Card card)
    {
        var agent = app.Agents.Start($"Work on {card.Id}: {card.Title}", cardId: card.Id, name: card.Id, purpose: AgentPurposes.Work);
        await app.Until(() => !app.Agents.Agents.Contains(agent) || agent.State == AgentState.Idle, $"{card.Id}'s agent to finish its turn");
        if (app.Agents.Agents.Contains(agent)) app.Agents.ForgetCommand.Execute(agent);
    }

    [AvaloniaFact]
    public async Task A_finished_cards_worktree_goes_and_one_holding_work_is_kept_and_flagged()
    {
        var clock = new FakeTimeProvider(DateTimeOffset.Now);
        {
            using var app = DargApp.Make();
            app.Services = app.Services with { Clock = clock };
            var clean = app.Card("Clean work", "To Do");
            var dirty = app.Card("Unsaved work", "To Do");
            await app.Start();
            var cleanTree = MakeWorktree(app, clean.Id);
            var dirtyTree = MakeWorktree(app, dirty.Id);
            File.WriteAllText(Path.Combine(dirtyTree, "half-done.txt"), "not committed");
            var tending = app.Agents.Worktrees;
            app.Main.WorktreeWarnGb = 0.000001;

            await FinishAgentOn(app, clean);
            await app.Until(() => { clock.Advance(TimeSpan.FromSeconds(1)); return tending.Note.Length > 0; }, "the finished card's worktree to be looked at");
            Assert.False(Directory.Exists(cleanTree), $"the finished card's worktree is still there: {tending.Note} " +
                string.Join("; ", tending.Kept.Select(k => k.Text)) + $" (agents on it: {string.Join(", ", app.Agents.Agents.Where(a => a.CardId == clean.Id).Select(a => a.State))})");
            Assert.DoesNotContain(clean.Id.ToLowerInvariant(), Git(app.Repo, "worktree", "list"));
            Assert.Contains(clean.Id.ToLowerInvariant(), Git(app.Repo, "branch", "--list", clean.Id.ToLowerInvariant()));

            await FinishAgentOn(app, dirty);
            await app.Until(() => { clock.Advance(TimeSpan.FromSeconds(1)); return tending.Kept.Any(k => k.Card == dirty.Id); }, "the card with unsaved work to be kept and listed");
            var kept = tending.Kept.Single(k => k.Card == dirty.Id);
            Assert.True(kept.HoldsWork);
            Assert.Contains("1 change not committed", kept.Text);
            Assert.True(File.Exists(Path.Combine(dirtyTree, "half-done.txt")));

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
    }

    static string Git(string repo, params string[] args)
    {
        return BoundedGit.Git(repo, args).Output;
    }
}
