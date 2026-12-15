using System.Diagnostics;
using Avalonia.Headless.XUnit;
using Avalonia.Threading;
using Darg.Core;
using Darg.Desktop.ViewModels;

namespace Darg.Desktop.Tests;

/// <summary>WOR-0342: what a session starts with that needs the disk (its MCP flags, which read ~/.claude.json, the
/// plugins and every repo's .mcp.json; a Fettle chat's InstanceConfig.Load and briefing) is worked out on the pool, so a
/// saturated disk never holds the window as an agent starts or resumes. Before, Agent.Begin did it on the UI thread and
/// held it 13 to 28 s (stalls.log 2026-12-06 08:54 and 08:57). Each probe here stands in for that work and is slow, as a
/// busy disk makes it: the start has to come back at once and the probe must not run on the UI thread.</summary>
public class LaunchOffUiTests
{
    static readonly TimeSpan Slow = TimeSpan.FromMilliseconds(1500);

    sealed class Probe
    {
        public int Runs;
        public bool OnUi;
        public IReadOnlyList<string> Mcp()
        {
            Interlocked.Increment(ref Runs);
            if (Dispatcher.UIThread.CheckAccess()) OnUi = true;
            Thread.Sleep(Slow); // a busy disk
            return ["--strict-mcp-config"];
        }
    }

    [AvaloniaFact]
    public async Task A_new_agent_with_slow_config_starts_without_holding_the_window()
    {
        using var app = DargApp.Make();
        await app.Start();
        var probe = new Probe();
        var watch = Stopwatch.StartNew();
        // no profile: the constructor begins at once, as a chat started with no model pick does
        var agent = new AgentViewModel(app.Services, DiskFileStore.Instance, app.Repo, "hello", name: "probe", mcp: probe.Mcp);
        var took = watch.Elapsed;
        try
        {
            Assert.True(took < Slow / 2, $"making the agent held the UI thread {took.TotalMilliseconds:0} ms");
            Assert.Equal(AgentState.Starting, agent.State);
            await app.Until(() => app.ClaudeCalls().Any(c => (string?)c["kind"] == "start"), "its process to start");
            Assert.Equal(1, probe.Runs);
            Assert.False(probe.OnUi, "its MCP flags were worked out on the UI thread");
            await app.Until(() => agent.IsDone, "its first turn to end");
        }
        finally { agent.End(); }
    }

    [AvaloniaFact]
    public async Task A_resume_works_out_its_config_off_the_UI_thread_and_holds_what_is_sent_meanwhile()
    {
        using var app = DargApp.Make();
        await app.Start();
        var agent = app.Agents.Start("first", app.Repo, name: "resumer", purpose: AgentPurposes.Chat);
        await app.Until(() => agent.IsDone, "its first turn to end");
        Assert.True(agent.CloseSession());
        var probe = new Probe();
        var freshOnUi = false;
        agent.McpArgs = probe.Mcp;
        var freshRuns = 0;
        // a Fettle chat's: made afresh for each session; null here, so the args it has stand
        agent.FreshArgs = () => { freshRuns++; if (Dispatcher.UIThread.CheckAccess()) freshOnUi = true; return null!; };
        var starts = app.ClaudeCalls().Count(c => (string?)c["kind"] == "start");

        var watch = Stopwatch.StartNew();
        agent.Say("again", "again");
        agent.Say("and this", "and this"); // sent while its config is worked out: goes once it has started
        var took = watch.Elapsed;

        Assert.True(took < Slow / 2, $"resuming held the UI thread {took.TotalMilliseconds:0} ms");
        await app.Until(() => app.ClaudeCalls().Count(c => (string?)c["kind"] == "start") > starts, "its process to start again");
        Assert.Equal(1, probe.Runs);
        Assert.False(probe.OnUi, "its MCP flags were worked out on the UI thread");
        Assert.Equal(1, freshRuns);
        Assert.False(freshOnUi, "its fresh args were made on the UI thread");
        await app.Until(() => app.Prompts().Contains("and this"), "the message sent meanwhile to reach it");
        var prompts = app.Prompts().ToList();
        Assert.True(prompts.IndexOf("again") < prompts.IndexOf("and this"), string.Join(" | ", prompts));
        agent.End();
    }

    [AvaloniaFact]
    public async Task Closed_while_its_config_is_worked_out_it_never_starts()
    {
        using var app = DargApp.Make();
        await app.Start();
        var agent = app.Agents.Start("first", app.Repo, name: "closer", purpose: AgentPurposes.Chat);
        await app.Until(() => agent.IsDone, "its first turn to end");
        Assert.True(agent.CloseSession());
        var probe = new Probe();
        agent.McpArgs = probe.Mcp;
        var starts = app.ClaudeCalls().Count(c => (string?)c["kind"] == "start");

        agent.Say("again", "again");
        await app.Until(() => probe.Runs == 1, "its config to be asked for"); // after its conversation is brought in
        agent.End(); // while the probe still runs
        await Task.Delay(Slow + TimeSpan.FromMilliseconds(500));
        Dispatcher.UIThread.RunJobs();
        Assert.Equal(starts, app.ClaudeCalls().Count(c => (string?)c["kind"] == "start"));
        Assert.Equal(AgentState.Saved, agent.State);
    }
}
