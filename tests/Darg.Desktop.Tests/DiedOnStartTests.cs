using Avalonia.Headless.XUnit;
using Darg.Core;
using Darg.Desktop.ViewModels;

namespace Darg.Desktop.Tests;

public class DiedOnStartTests
{
    const string Session = "7d1e2f30-4a5b-4c6d-8e9f-a0b1c2d3e4f5";

    static async Task DyingOnce(DargApp app, Func<Task> body)
    {
        var die = Path.Combine(app.Home, "die-on-start");
        File.WriteAllText(die, "");
        Environment.SetEnvironmentVariable("FAKE_DIE_ON_START", die);
        try { await body(); }
        finally { Environment.SetEnvironmentVariable("FAKE_DIE_ON_START", null); }
    }

    static List<List<string>> Starts(DargApp app) => app.ClaudeCalls().Where(c => (string?)c["kind"] == "start")
        .Select(c => c["args"]!.AsArray().Select(a => (string)a!).ToList()).ToList();

    [AvaloniaFact]
    public async Task A_resumed_agent_whose_first_process_dies_resumes_the_same_session()
    {
        using var app = DargApp.Make();
        var store = AgentStore.Folder("proj", app.Home, app.UserHomeFolder);
        AgentStore.Save(store, new AgentRecord
        {
            Id = "dies", Name = "Logo chat", Cwd = app.Repo, Purpose = AgentPurposes.Chat, SessionId = Session,
            Created = DateTime.Now.AddHours(-2), Updated = DateTime.Now.AddHours(-2),
            Items = [new() { Kind = "user", Text = "make the logo crisp" }, new() { Kind = "text", Text = "Sharpened it." }],
        });
        await app.Start();
        var agent = app.Agents.Find("dies")!;

        await DyingOnce(app, async () =>
        {
            await app.Api("say", new { id = agent.Id, text = "now make it blue" });
            await app.Until(() => agent.IsDone && app.Prompts().Contains("now make it blue"), "the agent's message to be answered");
        });

        Assert.Single(app.ClaudeCalls(), c => (string?)c["kind"] == "died");
        var started = Assert.Single(Starts(app));
        Assert.Equal(Session, started[started.IndexOf("--resume") + 1]);
        Assert.Equal(Session, agent.SessionId);
        Assert.DoesNotContain(agent.Items.OfType<NoteItem>(), n => n.Text.StartsWith("Couldn't resume", StringComparison.Ordinal) || n.Bad);
        Assert.False(File.Exists(ResumeFallback.TranscriptFile(store, agent.Id)), "no transcript fallback was written");
        Assert.Equal("now make it blue", app.Prompts().Last());
        Assert.Equal("", app.Crashes());
    }

    [AvaloniaFact]
    public async Task A_new_agent_whose_first_process_dies_still_gets_its_first_message_answered()
    {
        using var app = DargApp.Make();
        await app.Start();

        await DyingOnce(app, async () =>
        {
            await app.Api("start-agent", new { project = "proj", prompt = "look at the code" });
            var agent = Assert.Single(app.Agents.Agents);
            await app.Until(() => agent.State == AgentState.Idle && agent.SessionId is not null, "the agent's first turn to end");
            Assert.DoesNotContain(agent.Items.OfType<NoteItem>(), n => n.Bad);
        });

        Assert.Single(app.ClaudeCalls(), c => (string?)c["kind"] == "died");
        Assert.Single(Starts(app));
        Assert.Contains(app.Prompts(), p => p.Contains("look at the code"));
        Assert.Equal("", app.Crashes());
    }
}
