using System.Text.Json.Nodes;
using Avalonia.Headless.XUnit;
using Darg.Core;
using Darg.Desktop.ViewModels;

namespace Darg.Desktop.Tests;

/// <summary>WOR-0332: the instance's cap counts every project's agents at work together. Past it a new agent of any project
/// waits as Pending saying the instance's cap holds it, and the waiting ones start first asked first, whichever project they
/// are in, as any agent stops.</summary>
public class InstanceCapTests
{
    /// <summary>How long a fake agent may take to start: its Python process took 30 s to come up on a machine running three
    /// other suites, so the 30 s default timed out before any cap was in play.</summary>
    const int Slow = 90;

    [AvaloniaFact]
    public async Task A_third_agent_in_a_second_project_waits_on_the_instance_cap_and_starts_when_one_stops()
    {
        var was = AgentCap.InstanceMax;
        try
        {
            using var app = DargApp.Make();
            app.AddProject("other", "Other");
            // a rule picks the chats' model, so no Haiku start (slow on a loaded machine) sits between Start and at work
            File.WriteAllText(ModelProfiles.FilePath(app.Home), """
                # Model profiles
                Ask Haiku: no

                ## Fast
                Model: sonnet

                ## Rules
                - kind: chat -> Fast
                """);
            await app.Start();
            AgentsViewModel Agents(string id) => app.Main.Projects.First(p => p.Config.Id == id).Agents!;
            var proj = Agents("proj");
            var other = Agents("other");
            Assert.Contains("at most 2 agents at once", await app.Api("max-agents", new { max = 2 }));
            Assert.Equal(2, AppSettings.Load(instanceFolder: app.Home).MaxAgentsAtWork); // saved in synced/settings.json

            async Task<AgentViewModel> Start(string project, string prompt)
            {
                var id = (await app.Api("start-agent", new { project, prompt })).Trim();
                return app.Main.Projects.SelectMany(p => p.Agents?.Agents ?? []).First(a => id.Contains(a.Id));
            }

            var claude = new MemoryClaude(app);
            using var one = claude.Hold();
            var first = await Start("proj", "First chat.");
            await app.Until(() => first.State == AgentState.Working, "the first agent to be at work", Slow);
            using var two = claude.Hold();
            var second = await Start("proj", "Second chat.");
            await app.Until(() => second.State == AgentState.Working, "the second agent to be at work", Slow);
            using var three = claude.Hold();

            // the third, in the other project (which has no cap of its own), waits on the instance's cap
            var third = await Start("other", "Third chat.");
            Assert.True(third.IsPending);
            Assert.Contains("instance's most at once is 2", third.Activity);
            Assert.Contains("across every project", third.Activity);
            Assert.Single(other.Pending);
            // a fourth, back in the first project, queues behind it: first asked, first started across projects
            var fourth = await Start("proj", "Fourth chat.");
            Assert.True(fourth.IsPending);
            Assert.Contains("instance's most at once is 2", fourth.Activity);
            Assert.Contains("2 at work, 2 waiting", await app.Api("max-agents", new { }));
            await app.Api("show", new { project = "other", agent = third.Id });
            app.Shot("waiting-on-the-instance");

            // one of the first two stops: the third starts, the fourth still waits
            one.Release();
            await app.Until(() => third.State == AgentState.Working, "the other project's waiting agent to start once one stopped", Slow);
            Assert.True(fourth.IsPending);
            Assert.Contains("instance's most at once is 2", fourth.Activity);

            // no limit: the fourth starts too
            Assert.Contains("no limit", await app.Api("max-agents", new { max = 0 }));
            await app.Until(() => !fourth.IsPending, "the last waiting agent to start once the instance's cap was taken off", Slow);
            Assert.Empty(proj.Pending);
            Assert.Equal("", app.Crashes());
        }
        finally { AgentCap.InstanceMax = was; }
    }
}
