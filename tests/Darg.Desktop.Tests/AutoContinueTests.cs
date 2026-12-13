using System.Text.Json.Nodes;
using Avalonia.Headless.XUnit;
using Darg.Desktop.ViewModels;

namespace Darg.Desktop.Tests;

/// <summary>WOR-0271: a project's auto-continue. On, an agent whose turn stops on the usage limit is sent the carry-on message by
/// itself shortly after the reset; off, it waits for the person as before. Fake claude's FAKE_LIMIT plays the limit, its
/// reset given in seconds from now; a test that must see the wait first moves <see cref="AgentViewModel.ResetClock"/> past it.</summary>
public class AutoContinueTests
{
    static bool CarriedOn(DargApp app) => app.Prompts().Any(p => p.Contains(AgentViewModel.CarryOnMessage));

    /// <remarks>WOR-0398: the reset is 10 minutes off and the test moves the reset clock past it once it has seen the wait;
    /// a reset moments off in real time left a window a loaded run could miss, never seeing the agent wait.</remarks>
    [AvaloniaFact]
    public async Task With_auto_continue_on_an_agent_stopped_by_the_limit_carries_on_after_the_reset()
    {
        var tick = AgentViewModel.ResetTick;
        var clock = AgentViewModel.ResetClock;
        try
        {
            AgentViewModel.ResetTick = TimeSpan.FromMilliseconds(200);
            using var app = DargApp.Make();
            await app.Start();
            app.Project.Config.AutoContinue = true;
            var a = app.Agents.Start("work on it FAKE_LIMIT 600", app.Repo, name: "runs out");

            await app.Until(() => a.WaitingForReset, "the limit to set it waiting for the reset");
            Assert.False(CarriedOn(app)); // not before the reset
            Assert.StartsWith("Out of usage. Carries on by itself", a.LimitLine);
            Assert.Equal(a.LimitResets + Darg.Core.Agents.UsageLimit.Margin, a.ContinueAt); // the reported reset plus the margin, not at once

            AgentViewModel.ResetClock = () => DateTimeOffset.Now.AddMinutes(15); // past the reset and its margin
            await app.Until(() => CarriedOn(app), "the carry-on message once the reset passed");
            await app.Until(() => a.State == AgentState.Idle && !a.WaitingForReset && !a.LimitHit, "the carried-on turn to end");
            Assert.Single(app.Prompts(), p => p.Contains(AgentViewModel.CarryOnMessage));
        }
        finally { AgentViewModel.ResetTick = tick; AgentViewModel.ResetClock = clock; }
    }

    [AvaloniaFact]
    public async Task With_auto_continue_off_nothing_is_sent_until_it_is_ticked_in_Setup()
    {
        var tick = AgentViewModel.ResetTick;
        try
        {
            AgentViewModel.ResetTick = TimeSpan.FromMilliseconds(200);
            using var app = DargApp.Make();
            await app.Start();
            Assert.NotEqual(true, app.Project.Config.AutoContinue);
            var a = app.Agents.Start("work on it FAKE_LIMIT -58", app.Repo, name: "runs out");

            await app.Until(() => a.LimitHit && a.State == AgentState.Idle, "the turn to stop on the limit");
            Assert.False(a.WaitingForReset);
            Assert.True(a.CanContinueAfterReset);
            await Task.Delay(3000); // past the reset and its margin
            await DargApp.Settle();
            Assert.False(CarriedOn(app));
            Assert.False(a.WaitingForReset);

            // ticked in Setup: saved for the project, taken by the open project without closing its agents, and the agent
            // already stopped on the limit is set to carry on as its Continue after reset would
            var agents = app.Agents;
            app.Main.OpenSetupCommand.Execute(null);
            var setup = app.Main.Setup!;
            Assert.False(setup.Selected!.AutoContinue);
            setup.Selected.AutoContinue = true;
            setup.SaveCommand.Execute(null);

            Assert.Same(agents, app.Agents);
            Assert.True(app.Project.Config.AutoContinue);
            var saved = JsonNode.Parse(File.ReadAllText(Path.Combine(app.Home, "instance.json")))!["projects"]![0]!;
            Assert.True((bool)saved["autoContinue"]!);
            await app.Until(() => CarriedOn(app), "the carry-on message once auto-continue was ticked");
        }
        finally { AgentViewModel.ResetTick = tick; }
    }
}
