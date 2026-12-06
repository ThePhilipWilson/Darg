using System.Diagnostics;
using Avalonia.Headless.XUnit;
using Darg.Core;
using Darg.Desktop.ViewModels;

namespace Darg.Desktop.Tests;

/// <summary>AGE-0008: a card agent's branch is pushed when its turn ends, and carrying the agent on where the branch and its
/// worktree aren't fetches it and checks it out at <c>.claude/worktrees/&lt;branch&gt;</c> before resuming. The repo's origin is a
/// GitHub URL (fake gh says it's private) that git's insteadOf points at a bare repo in the test's folder.</summary>
public class CardBranchTravelTests
{
    const string Origin = "https://github.com/example-studio/proj.git";

    /// <summary>A bare remote standing in for GitHub, as the repo's origin, with main pushed to it.</summary>
    static string Remote(DargApp app)
    {
        var bare = Path.Combine(app.Folder, "remote.git");
        Git(app.Folder, "init", "-q", "--bare", "-b", "main", bare);
        Git(app.Repo, "remote", "add", "origin", Origin);
        Git(app.Repo, "config", $"url.{bare.Replace('\\', '/')}.insteadOf", Origin);
        Git(app.Repo, "push", "-q", "origin", "HEAD:refs/heads/main");
        return bare;
    }

    [AvaloniaFact]
    public async Task A_card_agents_branch_is_pushed_when_its_turn_ends()
    {
        using var app = DargApp.Make();
        var bare = Remote(app);
        var card = app.Card("make the coins round", "To Do");
        var branch = card.Id.ToLowerInvariant();
        await app.Start();

        using var turns = app.HoldTurns();
        // a card agent that stays listed once its turn ends (a task agent goes, WOR-0183, but its branch is pushed all the same)
        var agent = app.Agents.Start("work on the coins", app.Repo, cardId: card.Id, name: $"{card.Id} coins");
        await app.Until(() => agent.State == AgentState.Working, "the agent to be at work");
        // its work, as a card agent does it: a worktree on the card's branch, one commit, and a file left uncommitted
        var tree = Path.Combine(app.Repo, ".claude", "worktrees", branch);
        Git(app.Repo, "worktree", "add", "-q", tree, "-b", branch, "HEAD");
        File.WriteAllText(Path.Combine(tree, "coins.txt"), "round");
        Git(tree, "add", "."); Git(tree, "commit", "-q", "-m", $"{card.Id}: round coins");
        File.WriteAllText(Path.Combine(tree, "half.txt"), "not yet");
        turns.Release();

        await app.Until(() => agent.Items.OfType<NoteItem>().Any(n => n.Text.StartsWith($"Pushed {branch} (1 commit) to origin", StringComparison.Ordinal)),
            "the transcript to say the branch was pushed");
        Assert.Equal(Git(tree, "rev-parse", "HEAD"), Git(bare, "rev-parse", $"refs/heads/{branch}"));
        Assert.Contains(agent.Items.OfType<NoteItem>(), n => n.Text.StartsWith($"1 uncommitted change in .claude/worktrees/{branch} stays on this machine", StringComparison.Ordinal));

        // WOR-0325: a turn that moves nothing is skipped after one look, and the turn after it that commits still pushes
        await app.Until(() => agent.State == AgentState.Idle, "the first turn to end");
        agent.Compose = "check it over"; agent.SendCommand.Execute(null);
        await app.Until(() => agent.State == AgentState.Idle && app.Prompts().Any(p => p.Contains("check it over")), "a turn that changes nothing");
        using (var second = app.HoldTurns())
        {
            agent.Compose = "and more"; agent.SendCommand.Execute(null);
            await app.Until(() => agent.State == AgentState.Working, "the third turn to start");
            Git(tree, "add", "."); Git(tree, "commit", "-q", "-m", $"{card.Id}: the rest");
            second.Release();
        }
        var head = Git(tree, "rev-parse", "HEAD");
        await app.Until(() => Git(bare, "rev-parse", $"refs/heads/{branch}") == head, "the third turn's commit to be pushed");
        Assert.Equal("", app.Crashes());
    }

    [AvaloniaFact]
    public async Task Carrying_on_an_agent_whose_branch_is_on_the_other_machine_checks_it_out_before_resuming()
    {
        using var app = DargApp.Make();
        var bare = Remote(app);
        var card = app.Card("make the coins round", "In Progress");
        var branch = card.Id.ToLowerInvariant();
        // the other machine's work: pushed to the remote from a clone of its own; this repo has never seen the branch
        var pc = Path.Combine(app.Folder, "pc");
        Git(app.Folder, "clone", "-q", bare, pc);
        Git(pc, "checkout", "-q", "-b", branch);
        File.WriteAllText(Path.Combine(pc, "coins.txt"), "round");
        Git(pc, "add", "."); Git(pc, "commit", "-q", "-m", $"{card.Id}: round coins");
        Git(pc, "push", "-q", "origin", branch);
        var commit = Git(pc, "rev-parse", "HEAD");

        // its saved agent, synced in with .darg
        var store = AgentStore.Folder("proj", app.Home);
        var then = DateTime.Now.AddHours(-1);
        AgentStore.Save(store, new AgentRecord
        {
            Id = "fromthepc", Name = $"{card.Id} coins", Cwd = app.Repo, CardId = card.Id, SessionId = "pc-" + Guid.NewGuid().ToString("N"), Created = then, Updated = then,
            Items = [new ItemRecord { Kind = "user", Text = "work on the coins" }, new ItemRecord { Kind = "text", Text = "Made them round; more to do." }],
        });

        await app.Start();
        var agent = app.Agents.Agents.Single(a => a.Id == "fromthepc");
        agent.Compose = "carry on";
        agent.SendCommand.Execute(null);
        await app.Until(() => app.ClaudeCalls().Any(c => (string?)c["kind"] == "start"), "its session to resume");

        var tree = Path.Combine(app.Repo, ".claude", "worktrees", branch);
        Assert.True(Directory.Exists(tree), "the branch checked out at the worktree path its history names");
        Assert.Equal(branch, Git(tree, "branch", "--show-current"));
        Assert.Equal(commit, Git(tree, "rev-parse", "HEAD"));
        Assert.Equal("round", File.ReadAllText(Path.Combine(tree, "coins.txt")));
        Assert.Contains(agent.Items.OfType<NoteItem>(), n => n.Text == $"Checked {branch} out from origin in .claude/worktrees/{branch}, where its work was.");
        // checked out before claude started, not after
        var start = app.ClaudeCalls().First(c => (string?)c["kind"] == "start");
        var args = start["args"]!.AsArray().Select(a => (string)a!).ToList();
        Assert.Contains("--resume", args);
        await app.Until(() => agent.State == AgentState.Idle, "its turn to end");
        Assert.Equal("", app.Crashes());
    }

    static string Git(string cwd, params string[] args)
    {
        var psi = new ProcessStartInfo("git") { WorkingDirectory = cwd, RedirectStandardOutput = true, RedirectStandardError = true, UseShellExecute = false };
        foreach (var a in new[] { "-c", "user.name=t", "-c", "user.email=t@example.com" }.Concat(args)) psi.ArgumentList.Add(a);
        using var p = Process.Start(psi)!;
        var output = p.StandardOutput.ReadToEndAsync();
        var error = p.StandardError.ReadToEnd();
        p.WaitForExit();
        if (p.ExitCode != 0) throw new InvalidOperationException($"git {string.Join(' ', args)}: {error}");
        return output.Result.Trim();
    }
}
