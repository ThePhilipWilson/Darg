using Avalonia.Headless.XUnit;
using Darg.Core;
using Darg.Desktop.ViewModels;

namespace Darg.Desktop.Tests;

/// <summary>WOR-0277: a QA agent is told to keep its worktrees in one folder Darg names, and Darg removes the safe ones when
/// the agent ends. One with uncommitted files stays and the footer names it.</summary>
public class QaWorktreeTests
{
    const string HowToCheck = "\n\n## How to check\n\nLook at the logo.\n";

    [AvaloniaFact]
    public async Task QA_worktrees_clear_on_end_dirty_one_stays()
    {
        using var app = DargApp.Make();
        var card = app.Card("check the logo", "QA Ready", "The logo." + HowToCheck);
        await app.Start();
        using var turns = app.HoldTurns();
        await app.Api("qa-all", new { project = "proj" });
        var qa = app.Agents.Agents.Single(a => a.CardId == card.Id && a.Purpose == AgentPurposes.Qa);

        var folder = QaWorktrees.FolderFor(app.Repo, qa.Id);
        await app.Until(() => app.Prompts().Any(p => p.Contains(folder + "/")), "the QA prompt to name its worktree folder");

        var clean = Path.Combine(folder, "clean");
        var dirty = Path.Combine(folder, "dirty");
        DargApp.Git(app.Repo, "worktree", "add", "--detach", clean, "HEAD");
        DargApp.Git(app.Repo, "worktree", "add", "--detach", dirty, "HEAD");
        File.WriteAllText(Path.Combine(dirty, "scratch.txt"), "not committed");

        var cleared = new TaskCompletionSource();
        app.Agents.QaWorktreesCleared += _ => cleared.TrySetResult();
        turns.Release();
        await app.Until(() => !app.Agents.Agents.Contains(qa), "the QA agent to go once its turn ended");
        var gone = DateTimeOffset.Now;
        await app.Until(() => cleared.Task.IsCompleted, "its worktrees to be looked at", () =>
            $"the agent went at {gone:HH:mm:ss.fff}; clean there {Directory.Exists(clean)}, dirty there {Directory.Exists(dirty)}; " +
            $"worktrees: {AutoSyncTests.Git(app.Repo, "worktree", "list").ReplaceLineEndings(" | ")}; status line \"{app.Project.StatusLine}\"", DargApp.GitWorkSeconds);

        Assert.False(Directory.Exists(clean), "the clean QA worktree stayed");
        Assert.True(Directory.Exists(dirty), "a worktree with uncommitted files was removed");
        Assert.Contains("dirty", app.Project.StatusLine);
        Assert.Contains("1 uncommitted change", app.Project.StatusLine);
        Assert.Equal("", app.Crashes());
    }
}
