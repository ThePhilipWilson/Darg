using System.Diagnostics;
using System.Text.Json.Nodes;
using Avalonia.Headless.XUnit;
using Darg.Core;
using Darg.Core.Tests;
using Darg.Desktop.ViewModels;

namespace Darg.Desktop.Tests;

/// <summary>MER-0007: both machines made a card S-0002 while apart. The other machine (<see cref="TwoMachines"/>' Mac) pushed
/// first, so this machine's Sync now renumbers its own card before the merge, and the status line names both ids; the agent
/// at work on the card takes the new id and is told. The project's boards are in its <c>.darg</c> and its origin a GitHub URL
/// (fake gh says private) that insteadOf points at the bare remote, as in <see cref="AutoSyncTests"/>.</summary>
public class RenumberSyncTests
{
    const string Origin = "https://github.com/example-studio/proj.git";

    [AvaloniaFact]
    public async Task Sync_now_renumbers_this_machines_clashing_card_and_the_status_line_names_both_ids()
    {
        using var app = DargApp.Make();
        var tasks = Path.Combine(app.Repo, ProjectData.FolderName, "tasks");
        var board = BoardStore.CreateBoard(tasks, "Main", DargApp.Columns, "S");
        BoardStore.Create(board, "round the coins", "");
        using var machines = new TwoMachines(Path.Combine(app.Folder, "sync"), app.Repo);
        Git(app.Repo, "remote", "set-url", "origin", Origin);
        Git(app.Repo, "config", $"url.{machines.Remote.Replace('\\', '/')}.insteadOf", Origin);
        var file = Path.Combine(app.Home, "instance.json");
        var json = JsonNode.Parse(File.ReadAllText(file))!;
        json["projects"]![0]!["boards"] = tasks;
        File.WriteAllText(file, json.ToJsonString());
        // no round of Auto-sync's own after open (timer, changes), so Sync now is the one that meets the clash
        (string, string)[] env = [("DARG_SYNC_SECONDS", "3600"), ("DARG_SYNC_QUIET_MS", "3600000")];
        foreach (var (n, v) in env) Environment.SetEnvironmentVariable(n, v);
        try { await app.Start(); }
        finally { foreach (var (n, _) in env) Environment.SetEnvironmentVariable(n, null); }
        await app.Until(() => app.Main.Sync["proj"] is { Rounds: >= 1, Running: false }, "the round at open to end", seconds: DargApp.GitWorkSeconds);

        // this machine makes S-0002 and starts work on it
        var mine = BoardStore.Create(board, "polish the coins", "");
        Assert.Equal("S-0002", mine.Id);
        using var hold = app.HoldTurns();
        await app.Api("work-on", new { project = "proj", card = mine.Id });
        await app.Until(() => app.Agents.Agents.Any(a => a.CardId == "S-0002" && a.State is AgentState.Working), "the agent at work on S-0002");
        var agent = app.Agents.Agents.Single(a => a.CardId == "S-0002");
        // the other machine made its own S-0002 meanwhile, and pushed it first
        machines.Mac.Write(TwoMachines.Side.Card("S-0002", "stack the coins"), "# S-0002: stack the coins\n\n- **Status:** Backlog\n");
        AutoSyncTests.MacSyncs(machines);

        var project = app.Project;
        var raised = new System.Collections.Concurrent.ConcurrentQueue<string>();
        Action<RenumberScope, CardRenumbered> seen = (s, r) => raised.Enqueue($"{r.From}->{r.To} in {s.Darg}, root {ProjectData.Root("proj")}");
        CardRenumber.Renumbered += seen;
        string line;
        try { line = await app.Api("sync-now", new { project = "proj" }); }
        finally { CardRenumber.Renumbered -= seen; }

        Assert.Contains("S-0002 renumbered to S-0003: the other machine has a S-0002", line);
        Assert.Contains("S-0002 renumbered to S-0003", app.Main.SyncLine);
        app.Shot("status line");
        // two cards, two ids: the Mac's came in as S-0002, this machine's is S-0003, and the remote has both
        await app.Until(() => app.Board.Lists.SelectMany(l => l.Cards).Select(c => c.Id).Order().SequenceEqual(["S-0001", "S-0002", "S-0003"]),
            "the board to show S-0001, S-0002 and S-0003");
        Assert.Equal("stack the coins", app.Board.Lists.SelectMany(l => l.Cards).Single(c => c.Id == "S-0002").Title);
        Assert.Equal("polish the coins", app.Board.Lists.SelectMany(l => l.Cards).Single(c => c.Id == "S-0003").Title);
        Assert.NotNull(machines.OnRemote("tasks/Main/items/S-0003 - polish the coins.md"));
        Assert.NotNull(machines.OnRemote(TwoMachines.Side.Card("S-0002", "stack the coins")));
        // the agent at work on it is on S-0003 now, and is told (the plan's second Question)
        await app.Until(() => agent.CardId == "S-0003", "the agent to take S-0003", () =>
            $"held agent {agent.Id} on {agent.CardId}, listed: {app.Agents.Agents.Contains(agent)}, gone: {agent.Gone}; " +
            $"list: {string.Join(", ", app.Agents.Agents.Select(a => $"{a.Id} on {a.CardId}"))}; project {(ReferenceEquals(project, app.Project) ? "same" : "made again")}; " +
            $"raised: {string.Join(" | ", raised)}");
        hold.Release();
        await app.Until(() => app.Prompts().Any(p => p.Contains("your card S-0002 is now S-0003")), "the agent to be told its card's new id");
        Assert.Equal("", app.Crashes());
    }

    static string Git(string cwd, params string[] args)
    {
        var psi = new ProcessStartInfo("git") { WorkingDirectory = cwd, RedirectStandardOutput = true, RedirectStandardError = true, UseShellExecute = false };
        foreach (var a in args) psi.ArgumentList.Add(a);
        using var p = Process.Start(psi)!;
        var output = p.StandardOutput.ReadToEnd();
        var error = p.StandardError.ReadToEnd();
        p.WaitForExit();
        if (p.ExitCode != 0) throw new InvalidOperationException($"git {string.Join(' ', args)}: {error}");
        return output;
    }
}
