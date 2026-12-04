using System.Diagnostics;
using Avalonia.Headless.XUnit;
using Darg.Core;
using Darg.Desktop.ViewModels;

namespace Darg.Desktop.Tests;

/// <summary>WOR-0276: a card reaching done removes its agent's worktree when that is safe; one holding an uncommitted file or
/// a commit nothing else has stays, and the footer says why. The branch is never deleted.</summary>
public class CardWorktreeCleanupTests
{
    static string Git(string cwd, params string[] args)
    {
        var psi = new ProcessStartInfo("git") { WorkingDirectory = cwd, RedirectStandardOutput = true, RedirectStandardError = true, UseShellExecute = false };
        foreach (var a in new[] { "-c", "user.name=t", "-c", "user.email=t@t", "-c", "commit.gpgsign=false" }.Concat(args)) psi.ArgumentList.Add(a);
        using var p = Process.Start(psi)!;
        var o = p.StandardOutput.ReadToEnd(); var e = p.StandardError.ReadToEnd(); p.WaitForExit();
        if (p.ExitCode != 0) throw new Exception($"git {string.Join(' ', args)}: {e}{o}");
        return o.Trim();
    }

    /// <summary>The card's worktree as its agent makes it, with a commit that is also on main (merged), so only what the test adds can hold it.</summary>
    static string Worktree(DargApp app, string branch)
    {
        var tree = Path.Combine(app.Repo, ".claude", "worktrees", branch);
        Git(app.Repo, "worktree", "add", "-q", tree, "-b", branch, "HEAD");
        return tree;
    }

    [AvaloniaFact]
    public async Task A_done_cards_worktree_is_removed_and_its_branch_stays()
    {
        using var app = DargApp.Make();
        var card = app.Card("make the coins round", "In Progress");
        var branch = card.Id.ToLowerInvariant();
        var tree = Worktree(app, branch);
        await app.Start();

        await app.Api("move-card", new { project = "proj", card = card.Id, column = "done" });

        await app.Until(() => !Directory.Exists(tree), "the worktree folder to be removed");
        Assert.DoesNotContain(branch, Git(app.Repo, "worktree", "list"));
        Assert.Contains(branch, Git(app.Repo, "branch", "--list", branch));
        Assert.Equal("", app.Crashes());
    }

    [AvaloniaFact]
    public async Task An_uncommitted_file_keeps_the_worktree_and_the_footer_says_why()
    {
        using var app = DargApp.Make();
        var card = app.Card("make the coins round", "In Progress");
        var branch = card.Id.ToLowerInvariant();
        var tree = Worktree(app, branch);
        File.WriteAllText(Path.Combine(tree, "half.txt"), "not yet");
        await app.Start();

        await app.Api("move-card", new { project = "proj", card = card.Id, column = "done" });

        await app.Until(() => app.Main.FooterLine.Contains("1 uncommitted change"), "the footer to say why the worktree stays");
        Assert.Contains(branch, app.Main.FooterLine);
        Assert.True(Directory.Exists(tree));
        Assert.Contains(branch, Git(app.Repo, "worktree", "list"));
    }

    [AvaloniaFact]
    public async Task A_commit_nothing_else_has_keeps_the_worktree_and_the_footer_says_why()
    {
        using var app = DargApp.Make();
        var card = app.Card("make the coins round", "In Progress");
        var branch = card.Id.ToLowerInvariant();
        var tree = Worktree(app, branch);
        File.WriteAllText(Path.Combine(tree, "coins.txt"), "round");
        Git(tree, "add", "."); Git(tree, "commit", "-q", "-m", $"{card.Id}: round coins");
        await app.Start();

        await app.Api("move-card", new { project = "proj", card = card.Id, column = "done" });

        await app.Until(() => app.Main.FooterLine.Contains("1 commit is on no other branch or remote"), "the footer to say why the worktree stays");
        Assert.True(Directory.Exists(tree));
    }
}
