using System.Diagnostics;
using Avalonia.Controls;
using Avalonia.Headless.XUnit;
using Darg.Core;
using Darg.Desktop.ViewModels;

namespace Darg.Desktop.Tests;

/// <summary>DAR-0006: Sync now in the footer and the API's <c>sync-now</c>. The first press on a project without the
/// <c>darg</c> branch shows the confirm inline; yes puts <c>.darg</c> on its branch (with the vault board moved in), the
/// board showing its cards again from there, and pushes. Later presses, and the API, push what changed. The repo's origin is
/// a GitHub URL (fake gh says it's private) that git's insteadOf points at a bare repo in the test's folder.</summary>
public class SyncNowTests
{
    const string Origin = "https://github.com/example-studio/proj.git";

    static string Remote(DargApp app)
    {
        var bare = Path.Combine(app.Folder, "remote.git");
        Git(app.Folder, "init", "-q", "--bare", "-b", "main", bare);
        Git(app.Repo, "remote", "add", "origin", Origin);
        Git(app.Repo, "config", $"url.{bare.Replace('\\', '/')}.insteadOf", Origin);
        Git(app.Repo, "push", "-q", "origin", "HEAD:refs/heads/main");
        return bare;
    }

    static Button Named(DargApp app, string name) => app.Window.FindControl<Button>(name) ?? throw new InvalidOperationException($"No {name} button.");

    static Button ConfirmButton(DargApp app, string text) =>
        app.Window.FindControl<StackPanel>("SyncConfirmBox")!.Children.OfType<Button>().Single(b => b.Content as string == text);

    /// <summary>A file of the Main board (board.json, or a card's <c>items/…</c>), as the bare remote's darg branch has it
    /// (line endings aside).</summary>
    static string Pushed(string bare, string file = "board.json") => Git(bare, "show", $"darg:tasks/Main/{file}").Replace("\r", "");

    static string Here(DargApp app, string file = "board.json") =>
        File.ReadAllText(Path.Combine(app.Repo, ".darg", "tasks", "Main", file)).Replace("\r", "");

    /// <summary>A card's file under the board: moving a card on a synced board writes only that file, never board.json (MER-0003).</summary>
    static string ItemOf(Card card) => "items/" + card.File;

    [AvaloniaFact]
    public async Task Sync_now_confirms_the_first_sync_moves_darg_onto_its_branch_and_pushes_what_changes_after()
    {
        using var app = DargApp.Make();
        var bare = Remote(app);
        var first = app.Card("count the coins", "To Do");
        var second = app.Card("polish the coins", "To Do");
        var third = app.Card("stack the coins", "To Do");
        await app.Start();
        await app.Until(() => app.Board.Lists.SelectMany(l => l.Cards).Count() == 3, "the board to show its three cards");

        // the first press asks first, inline, saying what it makes, moves and pushes
        Named(app, "SyncNowButton").Command!.Execute(null);
        await app.Until(() => app.Window.FindControl<StackPanel>("SyncConfirmBox")!.IsVisible, "the first sync's confirm");
        var confirm = app.Main.SyncConfirm!;
        Assert.Contains("First sync for Proj", confirm);
        Assert.Contains($"moves the boards in from {DargBranch.ShortPath(app.Boards)}", confirm);
        Assert.Contains("pushes the branch to example-studio/proj.", confirm);
        // short enough to read at a glance: folders cut to their last two parts, one line per step
        Assert.DoesNotContain(app.Boards, confirm);
        Assert.All(confirm.Split('\n'), line => Assert.True(line.Length < 120, line));
        Assert.False(DargBranch.IsAttached(app.Repo)); // nothing done yet
        app.Shot("confirm");

        ConfirmButton(app, "Yes, sync").Command!.Execute(null);
        await app.Until(() => !app.Main.Syncing && app.Main.SyncLine.Contains("Synced Proj"), "the first sync to finish", 60);
        Assert.True(DargBranch.IsAttached(app.Repo), app.Main.SyncLine);
        Assert.True(File.Exists(Path.Combine(app.Repo, ".darg", ".git")), "a worktree's .git file");
        Assert.Contains("pushed", app.Main.SyncLine);
        Assert.DoesNotContain(app.Boards, app.Main.SyncLine); // the move says the folder short, as the confirm did
        Assert.False(app.Window.FindControl<StackPanel>("SyncConfirmBox")!.IsVisible);
        // the board came along: the project opened again on .darg/tasks, its cards all there
        await app.Until(() => app.Board.Lists.SelectMany(l => l.Cards).Count() == 3, "the board to show its cards from .darg");
        Assert.StartsWith(Path.Combine(app.Repo, ".darg", "tasks"), Path.GetFullPath(app.Project.Config.Boards!));
        Assert.True(Directory.Exists(app.Boards + DargBranch.MovedMark), "the vault's folder kept, renamed");
        Assert.Equal(Here(app), Pushed(bare));
        app.Shot("synced");

        // a second press pushes a card moved meanwhile
        var board = Here(app);
        await app.Api("move-card", new { project = "proj", card = first.Id, column = "In Progress" });
        Assert.Equal(board, Here(app)); // the move wrote only the card (MER-0003)
        Assert.NotEqual(Here(app, ItemOf(first)), Pushed(bare, ItemOf(first)));
        Named(app, "SyncNowButton").Command!.Execute(null);
        await app.Until(() => !app.Main.Syncing && Here(app, ItemOf(first)) == Pushed(bare, ItemOf(first)), "the moved card to be pushed", 60);
        Assert.False(app.Window.FindControl<StackPanel>("SyncConfirmBox")!.IsVisible); // no confirm the second time

        // and the API does the same
        await app.Api("move-card", new { project = "proj", card = second.Id, column = "In Progress" });
        var line = await app.Api("sync-now", new { project = "proj" });
        Assert.Contains("Synced Proj", line);
        Assert.Contains("pushed", line);
        Assert.Equal(Here(app, ItemOf(second)), Pushed(bare, ItemOf(second)));
        Assert.Equal(3, app.Board.Lists.SelectMany(l => l.Cards).Count());
        Assert.Contains(third.Id, Pushed(bare));
        Assert.Equal("", app.Crashes());
    }

    [AvaloniaFact]
    public async Task The_APIs_first_sync_wants_confirm_and_then_does_it()
    {
        using var app = DargApp.Make();
        var bare = Remote(app);
        app.Card("count the coins", "To Do");
        await app.Start();

        var refused = await Assert.ThrowsAsync<InvalidOperationException>(() => app.Api("sync-now", new { project = "proj" }));
        Assert.Contains("First sync for Proj", refused.Message);
        Assert.Contains("confirm: true", refused.Message);
        Assert.False(DargBranch.IsAttached(app.Repo));

        var line = await app.Api("sync-now", new { project = "proj", confirm = true });
        Assert.Contains("Synced Proj", line);
        Assert.True(DargBranch.IsAttached(app.Repo));
        Assert.Equal(Here(app), Pushed(bare));
        await app.Until(() => app.Board.Lists.SelectMany(l => l.Cards).Count() == 1, "the board to show its card from .darg");
        Assert.Contains("sync-now", RemoteAccess.Commands);
        Assert.Equal("", app.Crashes());
    }

    [AvaloniaFact]
    public async Task A_first_sync_waits_for_the_projects_agents_at_work()
    {
        using var app = DargApp.Make();
        Remote(app);
        await app.Start();
        using var turns = app.HoldTurns();
        var agent = app.Agents.Start("count the coins", app.Repo);
        await app.Until(() => agent.State == AgentState.Working, "the agent to be at work");

        var refused = await Assert.ThrowsAsync<InvalidOperationException>(() => app.Api("sync-now", new { project = "proj", confirm = true }));
        Assert.Contains("at work on it", refused.Message);
        Assert.False(DargBranch.IsAttached(app.Repo));
        Assert.Contains("at work on it", app.Main.SyncLine);
        turns.Release();
        Assert.Equal("", app.Crashes());
    }

    [AvaloniaFact]
    public async Task A_first_sync_keeps_the_open_console_and_the_section_showing()
    {
        using var app = DargApp.Make();
        Remote(app);
        app.Card("count the coins", "To Do");
        await app.Start();
        var consoles = app.Main.Selected!.Consoles!;
        consoles.EnsureOne();
        await app.Until(() => consoles.Tabs.Count == 1, "a console to open");
        var tab = consoles.Tabs[0];
        app.Main.Selected!.Section = Section.Terminal;

        await app.Api("sync-now", new { project = "proj", confirm = true });
        await app.Until(() => !app.Main.Syncing && DargBranch.IsAttached(app.Repo), "the first sync to finish", 60);

        var after = app.Main.Selected!;
        Assert.Same(consoles, after.Consoles);
        Assert.Same(tab, after.Consoles!.Tabs.Single());
        Assert.Equal(Section.Terminal, after.Section);
        Assert.Equal("", app.Crashes());
    }

    static string Git(string dir, params string[] args)
    {
        var psi = new ProcessStartInfo("git") { WorkingDirectory = dir, RedirectStandardOutput = true, RedirectStandardError = true, UseShellExecute = false };
        foreach (var a in args) psi.ArgumentList.Add(a);
        using var p = Process.Start(psi)!;
        var output = p.StandardOutput.ReadToEndAsync();
        var error = p.StandardError.ReadToEnd();
        p.WaitForExit();
        if (p.ExitCode != 0) throw new InvalidOperationException($"git {string.Join(' ', args)}: {error}");
        return output.Result;
    }
}
