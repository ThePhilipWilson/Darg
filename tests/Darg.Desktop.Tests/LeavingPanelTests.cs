using Darg.Core.Tests;
using System.Diagnostics;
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

public class LeavingPanelTests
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

    [AvaloniaFact]
    public async Task Panel_shows_unpushed_commit_pushes_and_check_again_is_clear()
    {
        using var app = DargApp.Make();
        var bare = Remote(app, "push");
        var before = RemoteHead(bare, "main");
        Commit(app.Repo, "main.txt", "Main moves on");
        await app.Start();
        SettleDarg(app);
        Assert.Null(app.Main.LeavingPanel);

        Click(Named(app, "Leaving check"));
        await app.Until(() => Rows(app).Count > 0, "the panel to list what's left");
        var name = Path.GetFileName(app.Repo);
        Assert.Equal([$"Commits not pushed · {name} · main"], Rows(app));
        Assert.True(Shows(app, $"{name}: 1 commit on main isn't pushed to origin/main"), "the finding's sentence");
        Assert.True(Shows(app, "⇡ Push sends it"), "what can be done about it");
        Assert.True(Shows(app, "push fixes"), "the row marked as fixable by a push");
        Assert.Equal(before, RemoteHead(bare, "main"));
        app.Shot("leaving-unpushed");

        Click(Named(app, "Push what Darg may"));
        await app.Until(() => app.Main.LeavingPanel!.HasPushed && !app.Main.LeavingPanel.Busy, "the push to finish");
        Assert.Equal(Git(app.Repo, "rev-parse", "HEAD"), RemoteHead(bare, "main"));
        Assert.True(Shows(app, $"Pushed just now ({DateTime.Now:HH:mm}): {name} main → origin/main, 1 commit."), "the pushed-just-now note");

        Click(Named(app, "Check again"));
        await app.Until(() => app.Main.LeavingPanel!.Clean && !app.Main.LeavingPanel.Busy, "the check again to find nothing left");
        Assert.Empty(Rows(app));
        Assert.True(Shows(app, "Everything here will be on the other machine."), "the clean line");
        Assert.True(Shows(app, "Pushed just now"), "the note stays after Check again");
        Assert.False(Named(app, "Push what Darg may").IsEffectivelyEnabled);
        app.Shot("leaving-clear");

        Commit(app.Repo, "more.txt", "And again");
        Click(Named(app, "Check again"));
        await app.Until(() => Rows(app).Count == 1, "the new commit to show");

        Click(Named(app, "Close leaving check"));
        Assert.Null(app.Main.LeavingPanel);
        Assert.Equal("", app.Crashes());
    }

    [AvaloniaFact]
    public async Task Rows_name_agent_and_repo_and_a_non_push_rule_offers_no_push()
    {
        using var app = DargApp.Make();
        Remote(app, "commit");
        Commit(app.Repo, "main.txt", "Main moves on");
        var card = app.Card("make the coins round", "To Do");
        await app.Start();
        using var turns = app.HoldTurns();
        var agent = app.Agents.Start("work on the coins", app.Repo, cardId: card.Id, name: $"{card.Id} coins");
        await app.Until(() => agent.State == AgentState.Working, "the agent to be at work");
        var record = AgentStore.PathOf(agent.StoreFolder!, agent.Id);
        await app.Until(() => File.Exists(record), "the agent's record to be saved into .darg");
        AgentStore.Flush();
        SettleDarg(app);

        Click(Named(app, "Leaving check"));
        await app.Until(() => Rows(app).Count >= 2, "the panel to list the commit and the agent");
        var name = Path.GetFileName(app.Repo);
        Assert.Equal([$"Commits not pushed · {name} · main", $"Agent still running · {card.Id} coins"], Rows(app));
        Assert.True(Shows(app, "the commit rule here is commit, so Darg won't push it"), "why it isn't pushed");
        Assert.False(Named(app, "Push what Darg may").IsEffectivelyEnabled);
        Assert.False(Shows(app, "push fixes"));
        app.Shot("leaving-agent");

        var open = app.Window.GetVisualDescendants().OfType<Button>()
            .Single(b => b.IsEffectivelyVisible && b.DataContext is LeavingRowViewModel { Finding.Kind: LeavingKind.LiveAgent } && b.Content as string == "Open agent");
        Click(open);
        Assert.Null(app.Main.LeavingPanel);
        Assert.Equal(Section.Agents, app.Project.Section);
        Assert.Same(agent, app.Agents.Selected);
        turns.Release();
        Assert.Equal("", app.Crashes());
    }

    static string Git(string cwd, params string[] args)
    {
        var (output, error, code) = BoundedGit.Git(cwd, args, before: ["-c", "user.name=t", "-c", "user.email=t@example.com"]);
        if (code != 0) throw new InvalidOperationException($"git {string.Join(' ', args)}: {error}");
        return output.Trim();
    }
}
