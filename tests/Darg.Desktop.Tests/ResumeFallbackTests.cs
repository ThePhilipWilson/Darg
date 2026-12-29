using Avalonia.Headless.XUnit;
using Darg.Core;
using Darg.Desktop.ViewModels;

namespace Darg.Desktop.Tests;

public class ResumeFallbackTests
{
    const string Gone = "3f2c9a7e-1b4d-4e8a-9c6f-0a1b2c3d4e5f";

    static async Task Refusing(string mode, Func<Task> body)
    {
        Environment.SetEnvironmentVariable("FAKE_NO_SESSION", mode);
        try { await body(); }
        finally { Environment.SetEnvironmentVariable("FAKE_NO_SESSION", null); }
    }

    static AgentRecord Saved(DargApp app, string id, string? session = Gone, string? cwd = null) => new()
    {
        Id = id, Name = "Logo chat", Cwd = cwd ?? app.Repo, Purpose = AgentPurposes.Chat, SessionId = session,
        Created = DateTime.Now.AddHours(-2), Updated = DateTime.Now.AddHours(-2),
        Items =
        [
            new() { Kind = "user", Text = "make the logo crisp" },
            new() { Kind = "tool", Name = "Read", Summary = "logo.svg" },
            new() { Kind = "text", Text = "I sharpened the logo's edges in logo.svg." },
            new() { Kind = "note", Text = "Turn done" },
        ],
    };

    [AvaloniaTheory]
    [InlineData("result")]
    [InlineData("exit")]
    [InlineData("turn")]
    public Task A_saved_agent_whose_session_Claude_refuses_carries_on_in_a_fresh_session_from_its_transcript(string mode) => Refusing(mode, async () =>
    {
        using var app = DargApp.Make($"{nameof(A_saved_agent_whose_session_Claude_refuses_carries_on_in_a_fresh_session_from_its_transcript)}-{mode}").WithMemoryAgents();
        var store = AgentStore.Folder("proj", app.Home, app.UserHomeFolder);
        AgentStore.Save(store, Saved(app, "refused"), files: app.Services.Files);
        await app.Start();
        var agent = app.Agents.Find("refused")!;
        Assert.NotNull(agent);

        await app.Api("say", new { id = agent.Id, text = "now make it blue" });
        await app.Until(() => agent.SessionId is { } s && s != Gone && agent.IsDone, "the agent to carry on in a new session and finish its turn");

        var starts = app.ClaudeCalls().Where(c => (string?)c["kind"] == "start").Select(c => c["args"]!.AsArray().Select(a => (string)a!).ToList()).ToList();
        Assert.Contains(starts, a => a.IndexOf("--resume") is var i and >= 0 && a[i + 1] == Gone);
        Assert.Contains(app.ClaudeCalls(), c => (string?)c["kind"] == "refused");
        var fresh = starts.Last();
        Assert.DoesNotContain("--resume", fresh);

        var file = ResumeFallback.TranscriptFile(store, agent.Id);
        Assert.True(app.Services.Files.Exists(file), $"{file} was written");
        var transcript = app.Services.Files.ReadAllText(file);
        Assert.Contains("make the logo crisp", transcript);
        Assert.Contains("I sharpened the logo's edges in logo.svg.", transcript);
        Assert.Contains("- Read: logo.svg", transcript);
        Assert.DoesNotContain("now make it blue", transcript);
        Assert.Contains(app.AgentMemory!.Paths, p => p.EndsWith("transcript.md", StringComparison.OrdinalIgnoreCase));
        Assert.Contains(Path.GetDirectoryName(file)!, fresh);

        var opening = app.Prompts().Last();
        Assert.Contains(file, opening);
        Assert.Contains("I sharpened the logo's edges in logo.svg.", opening);
        Assert.EndsWith("now make it blue", opening);

        var note = Assert.Single(agent.Items.OfType<NoteItem>(), n => n.Text.StartsWith("Couldn't resume: ", StringComparison.Ordinal));
        Assert.Contains("started fresh from the transcript", note.Text);
        Assert.False(agent.EndedInError);
        Assert.DoesNotContain(agent.Items.OfType<NoteItem>(), n => n.Bad);

        await app.Until(() => { AgentStore.Flush(); return AgentStore.List(store, files: app.Services.Files).Single(r => r.Id == agent.Id).SessionId == agent.SessionId; },
            "the new session id to be saved");
        await app.Api("show", new { project = "proj", section = "Agents", agent = agent.Id });
        app.Shot("fresh");
        Assert.Equal("", app.Crashes());
    });

    [AvaloniaFact]
    public Task What_was_sent_while_the_refused_resume_was_starting_goes_to_the_fresh_session() => Refusing("result", async () =>
    {
        using var app = DargApp.Make().WithMemoryAgents();
        var store = AgentStore.Folder("proj", app.Home, app.UserHomeFolder);
        AgentStore.Save(store, Saved(app, "twice"), files: app.Services.Files);
        await app.Start();
        var agent = app.Agents.Find("twice")!;

        agent.Compose = "now make it blue";
        agent.SendCommand.Execute(null);
        agent.Compose = "and twice as big";
        agent.SendCommand.Execute(null);
        await app.Until(() => agent.SessionId is { } s && s != Gone && agent.IsDone, "the agent to carry on in a new session");

        var opening = app.Prompts().Last();
        Assert.Contains("now make it blue", opening);
        Assert.EndsWith("and twice as big", opening);
        Assert.DoesNotContain("and twice as big", app.Services.Files.ReadAllText(ResumeFallback.TranscriptFile(store, agent.Id)));
        Assert.Equal("", app.Crashes());
    });

    [AvaloniaFact]
    public Task A_saved_agent_with_no_session_at_all_starts_fresh_from_its_transcript() => Refusing("result", async () =>
    {
        using var app = DargApp.Make().WithMemoryAgents();
        var store = AgentStore.Folder("proj", app.Home, app.UserHomeFolder);
        AgentStore.Save(store, Saved(app, "nosession", session: null), files: app.Services.Files);
        await app.Start();
        var agent = app.Agents.Find("nosession")!;

        await app.Api("say", new { id = agent.Id, text = "now make it blue" });
        await app.Until(() => agent.SessionId is not null && agent.IsDone, "the agent to carry on in a new session");

        Assert.DoesNotContain(app.ClaudeCalls(), c => (string?)c["kind"] == "refused");
        Assert.Contains(agent.Items.OfType<NoteItem>(), n => n.Text.StartsWith("Couldn't resume: " + ResumeFallback.NoSession, StringComparison.Ordinal));
        Assert.True(app.Services.Files.Exists(ResumeFallback.TranscriptFile(store, agent.Id)));
        Assert.Equal("", app.Crashes());
    });

    [AvaloniaFact]
    public async Task A_saved_agent_whose_folder_isnt_on_this_machine_says_so_and_starts_nothing()
    {
        using var app = DargApp.Make().WithMemoryAgents();
        var store = AgentStore.Folder("proj", app.Home, app.UserHomeFolder);
        var missing = Path.Combine(app.Repo, ".claude", "worktrees", "wor-9999");
        AgentStore.Save(store, Saved(app, "elsewhere", cwd: missing), files: app.Services.Files);
        await app.Start();
        var agent = app.Agents.Find("elsewhere")!;

        await app.Api("say", new { id = agent.Id, text = "now make it blue" });
        await DargApp.Settle(1000);

        var note = Assert.Single(agent.Items.OfType<NoteItem>(), n => n.Text.StartsWith("Its folder ", StringComparison.Ordinal));
        Assert.Contains("branch wor-9999", note.Text);
        Assert.Contains("Nothing was started", note.Text);
        Assert.DoesNotContain(app.ClaudeCalls(), c => (string?)c["kind"] == "start");
        Assert.Equal(Gone, agent.SessionId);
        Assert.Equal(AgentState.Saved, agent.State);
        Assert.Equal("", app.Crashes());
    }

    [AvaloniaFact]
    public async Task Forgetting_an_agent_that_fell_back_deletes_its_transcript_folder()
    {
        using var app = DargApp.Make().WithMemoryAgents();
        var store = AgentStore.Folder("proj", app.Home, app.UserHomeFolder);
        AgentStore.Save(store, Saved(app, "forgotten"), files: app.Services.Files);
        var file = ResumeFallback.TranscriptFile(store, "forgotten");
        app.Services.Files.CreateDirectory(Path.GetDirectoryName(file)!);
        app.Services.Files.WriteAllText(file, "# Logo chat");
        await app.Start();

        await app.Api("forget-agents", new { ids = "forgotten" });
        AgentStore.Flush(TimeSpan.FromSeconds(120));

        Assert.False(app.Services.Files.DirectoryExists(Path.GetDirectoryName(file)!));
        Assert.False(app.Services.Files.Exists(AgentStore.PathOf(store, "forgotten")));
    }
}
