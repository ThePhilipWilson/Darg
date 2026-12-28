using Darg.Core.Tests;
using System.Text.Json;
using System.Text.Json.Nodes;
using Avalonia;
using Avalonia.Automation;
using Avalonia.Controls;
using Avalonia.Headless.XUnit;
using Avalonia.VisualTree;
using Darg.Core;
using Darg.Desktop.ViewModels;

namespace Darg.Desktop.Tests;

public class LeavingCloseTests
{
    const string Origin = "https://github.com/example-studio/proj.git";

    static string Remote(DargApp app, string rule)
    {
        var bare = Path.Combine(app.Folder, "remote.git");
        Git(app.Folder, "init", "-q", "--bare", "-b", "main", bare);
        Git(app.Repo, "remote", "add", "origin", Origin);
        Git(app.Repo, "config", $"url.{bare.Replace('\\', '/')}.insteadOf", Origin);
        Git(app.Repo, "push", "-q", "-u", "origin", "HEAD:refs/heads/main");
        Git(app.Repo, "branch", "--set-upstream-to=origin/main");
        File.AppendAllText(Path.Combine(app.Repo, ".git", "info", "exclude"), "\n.claude/worktrees/\n.darg/\n");
        var darg = Path.Combine(app.Repo, ProjectData.FolderName);
        Git(app.Repo, "worktree", "add", "-q", "--orphan", "-b", "darg", darg);
        Commit(darg, "README.md", "Darg's working files");
        Git(darg, "push", "-q", "-u", "origin", "darg");
        var configFile = Path.Combine(app.Home, "instance.json");
        var config = JsonNode.Parse(File.ReadAllText(configFile))!;
        config["projects"]![0]!["commits"] = new JsonObject { [app.Repo] = rule };
        config["projects"]![0]!["sync"] = false;
        File.WriteAllText(configFile, config.ToJsonString(new JsonSerializerOptions { WriteIndented = true }));
        return bare;
    }

    static void SettleDarg(DargApp app)
    {
        var darg = Path.Combine(app.Repo, ProjectData.FolderName);
        using var held = SyncLock.Take(darg, TimeSpan.FromMinutes(2)) ?? throw new InvalidOperationException("An auto-sync round held .darg for 2 minutes.");
        Git(darg, "add", "-A");
        if (Git(darg, "status", "--porcelain").Length > 0) Git(darg, "commit", "-q", "-m", "Darg's own files");
        Git(darg, "push", "-q");
    }

    static void Commit(string repo, string file, string message)
    {
        File.WriteAllText(Path.Combine(repo, file), message);
        Git(repo, "add", file);
        Git(repo, "commit", "-q", "-m", message);
    }

    static Button Named(DargApp app, string name) =>
        app.Window.GetVisualDescendants().OfType<Button>().FirstOrDefault(b => b.IsEffectivelyVisible && AutomationProperties.GetName(b) == name)
        ?? throw new InvalidOperationException($"No {name} button showing.");

    static void Click(Avalonia.Visual c)
    {
        var top = TopLevel.GetTopLevel(c)!;
        var at = c.TranslatePoint(new Avalonia.Point(c.Bounds.Width / 2, c.Bounds.Height / 2), top)!.Value;
        Avalonia.Headless.HeadlessWindowExtensions.MouseMove(top, at);
        Avalonia.Headless.HeadlessWindowExtensions.MouseDown(top, at, Avalonia.Input.MouseButton.Left);
        Avalonia.Headless.HeadlessWindowExtensions.MouseUp(top, at, Avalonia.Input.MouseButton.Left);
    }

    static List<string> Rows(DargApp app) =>
        app.Window.GetVisualDescendants().OfType<Border>()
            .Where(b => b.IsEffectivelyVisible && b.DataContext is LeavingRowViewModel && AutomationProperties.GetName(b) is { Length: > 0 })
            .Select(AutomationProperties.GetName).Cast<string>().ToList();

    static bool Shows(DargApp app, string text) =>
        app.Window.GetVisualDescendants().OfType<TextBlock>().Any(t => t.IsEffectivelyVisible && (t.Text ?? "").Contains(text));

    static string? RemoteHead(string bare, string branch)
    {
        try { return Git(bare, "rev-parse", "--verify", "--quiet", $"refs/heads/{branch}"); }
        catch (InvalidOperationException) { return null; }
    }

    static bool Held(DargApp app) => app.Main.LeavingPanel is { AtClose: true, Busy: false };

    [AvaloniaFact]
    public async Task Closing_with_nothing_left_closes_without_a_panel()
    {
        using var app = DargApp.Make();
        Remote(app, "push");
        await app.Start();
        SettleDarg(app);
        var closed = false;
        app.Window.Closed += (_, _) => closed = true;

        app.Window.Close();

        await app.Until(() => closed, "the window to close, with nothing left");
        Assert.Null(app.Main.LeavingPanel);
        Assert.Equal("", app.Crashes());
    }

    [AvaloniaFact]
    public async Task Closing_pushes_what_the_commit_rules_allow_and_then_closes()
    {
        using var app = DargApp.Make();
        var bare = Remote(app, "push");
        Commit(app.Repo, "main.txt", "Main moves on");
        await app.Start();
        SettleDarg(app);
        var closed = false;
        app.Window.Closed += (_, _) => closed = true;

        app.Window.Close();

        await app.Until(() => closed, "the window to close once the commit is pushed");
        Assert.Equal(Git(app.Repo, "rev-parse", "HEAD"), RemoteHead(bare, "main"));
        Assert.Null(app.Main.LeavingPanel);
        Assert.Equal("", app.Crashes());
    }

    [AvaloniaFact]
    public async Task Closing_with_a_commit_the_rules_keep_here_stays_open_until_leave_anyway()
    {
        using var app = DargApp.Make();
        var bare = Remote(app, "commit");
        var before = RemoteHead(bare, "main");
        Commit(app.Repo, "main.txt", "Main moves on");
        await app.Start();
        SettleDarg(app);
        var closed = false;
        app.Window.Closed += (_, _) => closed = true;

        app.Window.Close();
        await app.Until(() => Held(app) && Rows(app).Count == 1, "the panel to hold the close");
        var name = Path.GetFileName(app.Repo);
        Assert.Equal([$"Commits not pushed · {name} · main"], Rows(app));
        Assert.True(Shows(app, "Darg hasn't closed yet"), "the panel says the close is held");
        Assert.False(closed, "the window stayed open");
        Assert.Equal(before, RemoteHead(bare, "main"));
        app.Shot("leaving-close-held");

        app.Window.Close();
        await DargApp.Settle();
        Assert.False(closed, "a second close didn't close it");
        Assert.NotNull(app.Main.LeavingPanel);

        Click(Named(app, "Stay open"));
        Assert.Null(app.Main.LeavingPanel);
        Assert.False(closed, "Stay open keeps Darg open");

        app.Window.Close();
        await app.Until(() => Held(app), "the panel to hold the close again");
        Click(Named(app, "Leave anyway"));
        await app.Until(() => closed, "the window to close on Leave anyway");
        Assert.Equal("", app.Crashes());
    }

    [AvaloniaFact]
    public async Task Leave_anyway_closes_with_an_agent_mid_turn_and_saves_it()
    {
        using var app = DargApp.Make();
        Remote(app, "commit");
        var card = app.Card("make the coins round", "To Do");
        await app.Start();
        using var turns = app.HoldTurns();
        var agent = app.Agents.Start("work on the coins", app.Repo, cardId: card.Id, name: $"{card.Id} coins");
        await app.Until(() => agent.State == AgentState.Working, "the agent to be at work");
        var record = AgentStore.PathOf(agent.StoreFolder!, agent.Id);
        await app.Until(() => File.Exists(record), "the agent's record to be saved into .darg");
        AgentStore.Flush();
        SettleDarg(app);
        var closed = false;
        app.Window.Closed += (_, _) => closed = true;

        app.Window.Close();
        await app.Until(() => Held(app) && Rows(app).Count == 1, "the panel to list the agent");
        Assert.Equal([$"Agent still running · {card.Id} coins"], Rows(app));
        Click(Named(app, "Leave anyway"));

        await app.Until(() => closed, "the window to close on Leave anyway");
        AgentStore.Flush();
        Assert.True(File.Exists(record), "the agent is saved as the window goes");
        turns.Release();
        Assert.Equal("", app.Crashes());
    }

    [AvaloniaFact]
    public async Task Closing_with_an_agent_mid_turn_waits_and_closes_by_itself_once_the_turn_ends()
    {
        using var app = DargApp.Make();
        Remote(app, "commit");
        var card = app.Card("make the coins round", "To Do");
        await app.Start();
        using var turns = app.HoldTurns();
        var agent = app.Agents.Start("work on the coins", app.Repo, cardId: card.Id, name: $"{card.Id} coins");
        await app.Until(() => agent.State == AgentState.Working, "the agent to be at work");
        AgentStore.Flush();
        SettleDarg(app);
        var closed = false;
        app.Window.Closed += (_, _) => closed = true;

        app.Window.Close();
        await app.Until(() => Held(app) && Rows(app).Count == 1 && Shows(app, "Waiting for"), "the panel to show the agent and say it waits");
        Assert.Equal([$"Agent still running · {card.Id} coins"], Rows(app));
        Assert.False(closed, "the window waits for the turn");
        app.Shot("leaving-close-waiting");

        turns.Release();
        await app.Until(() => closed, "the window to close by itself once the turn ended");
        Assert.Equal("", app.Crashes());
    }

    [AvaloniaFact]
    public async Task Closing_waits_up_to_the_limit_then_stays_held_with_leave_anyway()
    {
        using var app = DargApp.Make();
        Remote(app, "commit");
        var card = app.Card("make the coins round", "To Do");
        await app.Start();
        app.Main.LeavingLimit = TimeSpan.FromSeconds(1);
        using var turns = app.HoldTurns();
        var agent = app.Agents.Start("work on the coins", app.Repo, cardId: card.Id, name: $"{card.Id} coins");
        await app.Until(() => agent.State == AgentState.Working, "the agent to be at work");
        AgentStore.Flush();
        SettleDarg(app);
        var closed = false;
        app.Window.Closed += (_, _) => closed = true;

        app.Window.Close();
        await app.Until(() => Shows(app, "still mid-turn"), "the panel to say the wait ran out");
        Assert.True(Held(app), "the panel still holds the close");
        Assert.False(closed);
        app.Shot("leaving-close-gave-up");

        Click(Named(app, "Leave anyway"));
        await app.Until(() => closed, "the window to close on Leave anyway");
        turns.Release();
        Assert.Equal("", app.Crashes());
    }

    [AvaloniaFact]
    public async Task A_shutdown_pushes_what_it_can_and_writes_what_is_left_to_the_footer()
    {
        using var app = DargApp.Make();
        var bare = Remote(app, "push");
        Commit(app.Repo, "main.txt", "Main moves on");
        await app.Start();
        SettleDarg(app);

        var hook = (Func<WindowCloseReason, bool>)typeof(Avalonia.Platform.IWindowImpl).GetProperty("Closing")!.GetValue(app.Window.PlatformImpl)!;
        // A real push to a local bare repo can pass the 4 s default on a loaded disk; this test is about the result, not the wait.
        app.Main.ShutdownWait = TimeSpan.FromMinutes(2);
        hook(WindowCloseReason.OSShutdown);

        Assert.Equal(Git(app.Repo, "rev-parse", "HEAD"), RemoteHead(bare, "main"));
        Assert.Null(app.Main.LeavingPanel);
        Assert.Equal("Leaving check: everything here will be on the other machine.", app.Main.LeavingNote);
        Assert.Contains(app.Main.LeavingNote, app.Main.FooterLine);
        Assert.Equal("", app.Crashes());
    }

    static string Git(string cwd, params string[] args)
    {
        var (output, error, code) = BoundedGit.Git(cwd, args, before: ["-c", "user.name=t", "-c", "user.email=t@example.com"]);
        if (code != 0) throw new InvalidOperationException($"git {string.Join(' ', args)}: {error}");
        return output.Trim();
    }
}
