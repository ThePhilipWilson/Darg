using System.Text.Json.Nodes;
using Avalonia.Headless.XUnit;
using Darg.Desktop.ViewModels;

namespace Darg.Desktop.Tests;

public class AutoContinueTests
{
    static bool CarriedOn(DargApp app) => app.Prompts().Any(p => p.Contains(AgentViewModel.CarryOnMessage));

    [AvaloniaFact]
    public async Task With_auto_continue_on_an_agent_stopped_by_the_limit_carries_on_after_the_reset()
    {
        var tick = AgentViewModel.ResetTick;
        try
        {
            AgentViewModel.ResetTick = TimeSpan.FromMilliseconds(200);
            using var app = DargApp.Make();
            await app.Start();
            app.Project.Config.AutoContinue = true;
            var a = app.Agents.Start("work on it FAKE_LIMIT 600", app.Repo, name: "runs out");

            await app.Until(() => a.WaitingForReset, "the limit to set it waiting for the reset");
            Assert.False(CarriedOn(app));
            Assert.StartsWith("Out of usage. Carries on by itself", a.LimitLine);
            Assert.Equal(a.LimitResets + Darg.Core.Agents.UsageLimit.Margin, a.ContinueAt);

            app.Clock.Shift(TimeSpan.FromMinutes(15));
            await app.Until(() => CarriedOn(app), "the carry-on message once the reset passed");
            await app.Until(() => a.State == AgentState.Idle && !a.WaitingForReset && !a.LimitHit, "the carried-on turn to end");
            Assert.Single(app.Prompts(), p => p.Contains(AgentViewModel.CarryOnMessage));
        }
        finally { AgentViewModel.ResetTick = tick; }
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
            await Task.Delay(3000);
            await DargApp.Settle();
            Assert.False(CarriedOn(app));
            Assert.False(a.WaitingForReset);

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
