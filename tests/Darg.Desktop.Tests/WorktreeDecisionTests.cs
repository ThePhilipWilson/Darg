#pragma warning disable RS0030, SEAM001 // contract test of WorktreeDecisions against a real git worktree, which is the thing under test
using Avalonia.Headless.XUnit;
using Darg.Core;
using Darg.Core.Agents;

namespace Darg.Desktop.Tests;

public class WorktreeDecisionTests
{
    static string Git(string cwd, params string[] args)
    {
        string[] all = ["-c", "user.name=t", "-c", "user.email=t@example.com", .. args];
        var r = GitRunner.Default.Run(cwd, all);
        if (!r.Ok) throw new InvalidOperationException($"git {string.Join(' ', args)} (exit {r.Code}): {r.Error}");
        return r.Output;
    }

    static (string Repo, string Tree) Worktree(string root, string name)
    {
        var repo = Path.Combine(root, "WtRepo");
        Directory.CreateDirectory(repo);
        Git(repo, "init", "-q", "-b", "main");
        File.WriteAllText(Path.Combine(repo, "a.txt"), "one");
        Git(repo, "add", "."); Git(repo, "commit", "-q", "-m", "one");
        File.AppendAllText(Path.Combine(repo, ".git", "info", "exclude"), ".claude/worktrees/\n");
        var tree = Path.Combine(repo, ".claude", "worktrees", name);
        Git(repo, "worktree", "add", "-q", tree, "-b", name, "HEAD");
        File.WriteAllText(Path.Combine(tree, "a.txt"), "changed");
        return (repo, tree);
    }

    static string Body(string tree) =>
        $"A worktree holds work.\n\n**Worktree:** `{WorktreeDecisions.PathOf(tree)}`\n\n" +
        CardDecision.Parse(
            "**Question:** What should Darg do with it?\n" +
            "- **Discard** → run: remove it.\n- **Commit on its branch** (recommended) → run: commit it.\n- **Keep** → run: leave it.\n").Format();

    [AvaloniaFact]
    public async Task Picking_Commit_on_a_worktree_decision_commits_there_and_the_card_goes_to_done()
    {
        using var app = DargApp.Make();
        var (_, tree) = Worktree(Path.GetDirectoryName(app.BoardFolder)!, "wor-0020");
        var card = app.Card("worktree", BoardStore.AttentionName, Body(tree));
        await app.Start();

        await app.Api("decide", new { project = "proj", card = card.Id, answer = "Commit on its branch" });

        Assert.Equal("Done", app.Read(card.Id).Status);
        Assert.Contains("**Answer:** Commit on its branch", File.ReadAllText(Path.Combine(app.BoardFolder, "items", card.File)));
        await app.Until(() => Git(tree, "status", "--porcelain").Trim().Length == 0, "the WIP commit lands");
        Assert.StartsWith("WIP:", Git(tree, "log", "-1", "--format=%s").Trim());
        Assert.Equal("", app.Crashes());
    }

    [AvaloniaFact]
    public async Task Picking_Discard_on_a_worktree_that_git_does_not_list_moves_nothing()
    {
        using var app = DargApp.Make();
        var stray = Path.Combine(Path.GetDirectoryName(app.BoardFolder)!, "Elsewhere", ".claude", "worktrees", "wor-0021");
        Directory.CreateDirectory(stray);
        var card = app.Card("worktree", BoardStore.AttentionName, Body(stray));
        await app.Start();

        await Assert.ThrowsAnyAsync<Exception>(() => app.Api("decide", new { project = "proj", card = card.Id, answer = "Discard" }));

        Assert.Equal(BoardStore.AttentionName, app.Read(card.Id).Status);
        Assert.True(Directory.Exists(stray));
    }
}
