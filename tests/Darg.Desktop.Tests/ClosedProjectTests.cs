using Avalonia.Headless.XUnit;
using Darg.Desktop.ViewModels;

namespace Darg.Desktop.Tests;

public class ClosedProjectTests
{
    [AvaloniaFact]
    public async Task A_closed_project_starts_no_agent_and_resumes_none()
    {
        using var app = DargApp.Make();
        await app.Start();
        var ran = app.Agents.Start("a chat that finishes its turn");
        await app.Until(() => ran.State == AgentState.Idle && ran.SessionId is not null, "the first turn to end");
        var agents = app.Agents;

        app.Project.Close();
        var late = agents.Start("started by work queued before the project closed");
        ran.Say("carry on", "carry on");
        await DargApp.Settle(3000);

        Assert.Single(app.ClaudeCalls(), c => (string?)c["kind"] == "start");
        Assert.DoesNotContain(late, agents.Agents);
        Assert.NotEqual(AgentState.Working, late.State);
        Assert.NotEqual(AgentState.Working, ran.State);
    }
}
