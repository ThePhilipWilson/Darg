using Avalonia.Headless.XUnit;
using Darg.Core;
using Darg.Desktop.ViewModels;

namespace Darg.Desktop.Tests;

/// <summary>AGE-0002: a saved agent whose Claude conversation won't resume used to just fail ("Session ended (1) No
/// conversation found…"), and the person had to start a new agent and explain it all again. Now it writes transcript.md
/// beside its record and carries on in a fresh session that reads it, saying so in its transcript.</summary>
public class ResumeFallbackTests
{
    const string Gone = "3f2c9a7e-1b4d-4e8a-9c6f-0a1b2c3d4e5f";

    /// <summary>Fake claude refuses every --resume, in the shape given (see FAKE_NO_SESSION in fake_claude.py).</summary>
    static async Task Refusing(string mode, Func<Task> body)
    {
        Environment.SetEnvironmentVariable("FAKE_NO_SESSION", mode);
        try { await body(); }
        finally { Environment.SetEnvironmentVariable("FAKE_NO_SESSION", null); }
    }

    /// <summary>A chat saved by an earlier run of Darg, with a turn in its transcript and a session to resume.</summary>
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
    [InlineData("result")] // what Claude Code 2.1.326 does: a result line with errors, then exit 1
    [InlineData("exit")]   // stderr and exit 1, no result line
    [InlineData("turn")]   // the session starts, then its first turn fails over the conversation
    public Task A_saved_agent_whose_session_Claude_refuses_carries_on_in_a_fresh_session_from_its_transcript(string mode) => Refusing(mode, async () =>
    {
        // a folder per case: one shared was wiped for the next case while the last one's claude still had it as its folder
        using var app = DargApp.Make($"{nameof(A_saved_agent_whose_session_Claude_refuses_carries_on_in_a_fresh_session_from_its_transcript)}-{mode}");
        var store = AgentStore.Folder("proj", app.Home, app.UserHomeFolder);
        AgentStore.Save(store, Saved(app, "refused"));
        await app.Start();
        var agent = app.Agents.Find("refused")!;
        Assert.NotNull(agent);

        await app.Api("say", new { id = agent.Id, text = "now make it blue" });
        await app.Until(() => agent.SessionId is { } s && s != Gone && agent.IsDone, "the agent to carry on in a new session and finish its turn");

        // Claude was asked to resume the old session, refused, and a fresh session (no --resume) was started
        var starts = app.ClaudeCalls().Where(c => (string?)c["kind"] == "start").Select(c => c["args"]!.AsArray().Select(a => (string)a!).ToList()).ToList();
        Assert.Contains(starts, a => a.IndexOf("--resume") is var i and >= 0 && a[i + 1] == Gone);
        Assert.Contains(app.ClaudeCalls(), c => (string?)c["kind"] == "refused");
        var fresh = starts.Last();
        Assert.DoesNotContain("--resume", fresh);

        // transcript.md beside its record, from its saved items, and the fresh session can read its folder
        var file = ResumeFallback.TranscriptFile(store, agent.Id);
        Assert.True(File.Exists(file), $"{file} was written");
        var transcript = File.ReadAllText(file);
        Assert.Contains("make the logo crisp", transcript);
        Assert.Contains("I sharpened the logo's edges in logo.svg.", transcript);
        Assert.Contains("- Read: logo.svg", transcript);
        Assert.DoesNotContain("now make it blue", transcript); // the new message goes in the opening, not the history
        Assert.Contains(Path.GetDirectoryName(file)!, fresh);

        // its first message names the file, quotes the last exchange and carries what the person sent
        var opening = app.Prompts().Last();
        Assert.Contains(file, opening);
        Assert.Contains("I sharpened the logo's edges in logo.svg.", opening);
        Assert.EndsWith("now make it blue", opening);

        // the transcript says why, and the refusal itself isn't left showing as a failure
        var note = Assert.Single(agent.Items.OfType<NoteItem>(), n => n.Text.StartsWith("Couldn't resume: ", StringComparison.Ordinal));
        Assert.Contains("started fresh from the transcript", note.Text);
        Assert.False(agent.EndedInError);
        Assert.DoesNotContain(agent.Items.OfType<NoteItem>(), n => n.Bad);

        // the new session id is saved
        await app.Until(() => { AgentStore.Flush(); return AgentStore.List(store).Single(r => r.Id == agent.Id).SessionId == agent.SessionId; },
            "the new session id to be saved");
        await app.Api("show", new { project = "proj", section = "Agents", agent = agent.Id });
        app.Shot("fresh");
        Assert.Equal("", app.Crashes());
    });

    [AvaloniaFact]
    public Task What_was_sent_while_the_refused_resume_was_starting_goes_to_the_fresh_session() => Refusing("result", async () =>
    {
        using var app = DargApp.Make();
        var store = AgentStore.Folder("proj", app.Home, app.UserHomeFolder);
        AgentStore.Save(store, Saved(app, "twice"));
        await app.Start();
        var agent = app.Agents.Find("twice")!;

        // the second is held while the conversation is copied in, then sent to the session Claude refuses
        agent.Compose = "now make it blue";
        agent.SendCommand.Execute(null);
        agent.Compose = "and twice as big";
        agent.SendCommand.Execute(null);
        await app.Until(() => agent.SessionId is { } s && s != Gone && agent.IsDone, "the agent to carry on in a new session");

        var opening = app.Prompts().Last();
        Assert.Contains("now make it blue", opening);
        Assert.EndsWith("and twice as big", opening);
        Assert.DoesNotContain("and twice as big", File.ReadAllText(ResumeFallback.TranscriptFile(store, agent.Id)));
        Assert.Equal("", app.Crashes());
    });

    [AvaloniaFact]
    public Task A_saved_agent_with_no_session_at_all_starts_fresh_from_its_transcript() => Refusing("result", async () =>
    {
        using var app = DargApp.Make();
        var store = AgentStore.Folder("proj", app.Home, app.UserHomeFolder);
        AgentStore.Save(store, Saved(app, "nosession", session: null));
        await app.Start();
        var agent = app.Agents.Find("nosession")!;

        await app.Api("say", new { id = agent.Id, text = "now make it blue" });
        await app.Until(() => agent.SessionId is not null && agent.IsDone, "the agent to carry on in a new session");

        Assert.DoesNotContain(app.ClaudeCalls(), c => (string?)c["kind"] == "refused"); // nothing to resume: never asked
        Assert.Contains(agent.Items.OfType<NoteItem>(), n => n.Text.StartsWith("Couldn't resume: " + ResumeFallback.NoSession, StringComparison.Ordinal));
        Assert.True(File.Exists(ResumeFallback.TranscriptFile(store, agent.Id)));
        Assert.Equal("", app.Crashes());
    });

    [AvaloniaFact]
    public async Task A_saved_agent_whose_folder_isnt_on_this_machine_says_so_and_starts_nothing()
    {
        using var app = DargApp.Make();
        var store = AgentStore.Folder("proj", app.Home, app.UserHomeFolder);
        var missing = Path.Combine(app.Repo, ".claude", "worktrees", "wor-9999");
        AgentStore.Save(store, Saved(app, "elsewhere", cwd: missing));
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
        using var app = DargApp.Make();
        var store = AgentStore.Folder("proj", app.Home, app.UserHomeFolder);
        AgentStore.Save(store, Saved(app, "forgotten"));
        var file = ResumeFallback.TranscriptFile(store, "forgotten");
        Directory.CreateDirectory(Path.GetDirectoryName(file)!);
        File.WriteAllText(file, "# Logo chat");
        await app.Start();

        await app.Api("forget-agents", new { ids = "forgotten" });
        // the folder delete and any save in hand finish in the background; on a loaded machine (a full suite beside others,
        // memory over 80% committed) the default 10 s was shorter than they took (WOR-0328)
        AgentStore.Flush(TimeSpan.FromSeconds(120));

        Assert.False(Directory.Exists(Path.GetDirectoryName(file)));
        Assert.False(File.Exists(AgentStore.PathOf(store, "forgotten")));
    }
}
