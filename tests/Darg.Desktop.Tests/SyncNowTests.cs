using Darg.Core.Tests;
using System.Diagnostics;
using Avalonia.Controls;
using Avalonia.Headless.XUnit;
using Darg.Core;
using Darg.Desktop.ViewModels;

namespace Darg.Desktop.Tests;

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

    static string Pushed(string bare, string file = "board.json") => Git(bare, "show", $"darg:tasks/Main/{file}").Replace("\r", "");

    static string Here(DargApp app, string file = "board.json") =>
        File.ReadAllText(Path.Combine(app.Repo, ".darg", "tasks", "Main", file)).Replace("\r", "");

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

        Named(app, "SyncNowButton").Command!.Execute(null);
        await app.Until(() => app.Window.FindControl<StackPanel>("SyncConfirmBox")!.IsVisible, "the first sync's confirm");
        var confirm = app.Main.SyncConfirm!;
        Assert.Contains("First sync for Proj", confirm);
        Assert.Contains($"moves the boards in from {DargBranch.ShortPath(app.Boards)}", confirm);
        Assert.Contains("pushes the branch to example-studio/proj.", confirm);
        Assert.DoesNotContain(app.Boards, confirm);
        Assert.All(confirm.Split('\n'), line => Assert.True(line.Length < 120, line));
        Assert.False(DargBranch.IsAttached(DiskFileStore.Instance, app.Repo));
        app.Shot("confirm");

        ConfirmButton(app, "Yes, sync").Command!.Execute(null);
        await app.Until(() => !app.Main.Syncing && app.Main.SyncLine.Contains("Synced Proj"), "the first sync to finish", 60);
        Assert.True(DargBranch.IsAttached(DiskFileStore.Instance, app.Repo), app.Main.SyncLine);
        Assert.True(File.Exists(Path.Combine(app.Repo, ".darg", ".git")), "a worktree's .git file");
        Assert.Contains("pushed", app.Main.SyncLine);
        Assert.DoesNotContain(app.Boards, app.Main.SyncLine);
        Assert.False(app.Window.FindControl<StackPanel>("SyncConfirmBox")!.IsVisible);
        await app.Until(() => app.Board.Lists.SelectMany(l => l.Cards).Count() == 3, "the board to show its cards from .darg");
        Assert.StartsWith(Path.Combine(app.Repo, ".darg", "tasks"), Path.GetFullPath(app.Project.Config.Boards!));
        Assert.True(Directory.Exists(app.Boards + DargBranch.MovedMark), "the vault's folder kept, renamed");
        Assert.Equal(Here(app), Pushed(bare));
        app.Shot("synced");

        var board = Here(app);
        await app.Api("move-card", new { project = "proj", card = first.Id, column = "In Progress" });
        Assert.Equal(board, Here(app));
        Assert.NotEqual(Here(app, ItemOf(first)), Pushed(bare, ItemOf(first)));
        Named(app, "SyncNowButton").Command!.Execute(null);
        await app.Until(() => !app.Main.Syncing && Here(app, ItemOf(first)) == Pushed(bare, ItemOf(first)), "the moved card to be pushed", 60);
        Assert.False(app.Window.FindControl<StackPanel>("SyncConfirmBox")!.IsVisible);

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
        Assert.False(DargBranch.IsAttached(DiskFileStore.Instance, app.Repo));

        var line = await app.Api("sync-now", new { project = "proj", confirm = true });
        Assert.Contains("Synced Proj", line);
        Assert.True(DargBranch.IsAttached(DiskFileStore.Instance, app.Repo));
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
        Assert.False(DargBranch.IsAttached(DiskFileStore.Instance, app.Repo));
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
        await app.Until(() => !app.Main.Syncing && DargBranch.IsAttached(DiskFileStore.Instance, app.Repo), "the first sync to finish", 60);

        var after = app.Main.Selected!;
        Assert.Same(consoles, after.Consoles);
        Assert.Same(tab, after.Consoles!.Tabs.Single());
        Assert.Equal(Section.Terminal, after.Section);
        Assert.Equal("", app.Crashes());
    }

    static string Git(string dir, params string[] args)
    {
        var (output, error, code) = BoundedGit.Git(dir, args);
        if (code != 0) throw new InvalidOperationException($"git {string.Join(' ', args)}: {error}");
        return output;
    }
}
