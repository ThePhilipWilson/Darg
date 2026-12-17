using Avalonia.Headless.XUnit;
using Darg.Core;
using Darg.Desktop.ViewModels;

namespace Darg.Desktop.Tests;

/// <summary>AGE-0005: an agent's Claude conversation goes into its .darg folder's session/ when a turn ends, and a saved
/// one is copied in under this machine's key before --resume when Claude's folder here doesn't have it.</summary>
public class SessionCarryTests
{
    [AvaloniaFact]
    public async Task After_a_turn_the_agents_conversation_is_kept_in_its_session_folder()
    {
        using var app = DargApp.Make();
        await app.Start();

        await app.Api("start-agent", new { project = "proj", prompt = "look at the code" });
        var agent = Assert.Single(app.Agents.Agents);
        await app.Until(() => agent.State == AgentState.Idle, "the agent's turn to end");
        AgentStore.Flush();

        var sid = Assert.IsType<string>(agent.SessionId);
        var claudes = SessionCarry.ConversationFile(SessionCarry.Projects(app.Env), agent.Cwd, sid);
        Assert.StartsWith(Path.GetFullPath(Sandbox.RunFolder), Path.GetFullPath(claudes), StringComparison.OrdinalIgnoreCase); // never the real ~/.claude
        Assert.True(File.Exists(claudes), "fake claude wrote its conversation under the sandbox's Claude folder");
        var kept = Path.Combine(AgentStore.AgentFolder(AgentStore.Folder("proj", app.Home, app.UserHomeFolder), agent.Id), "session", sid + ".jsonl");
        Assert.True(File.Exists(kept), "the conversation in the agent's .darg folder");
        Assert.StartsWith(Path.Combine(app.Repo, ".darg", "agents"), kept);
        Assert.Equal(File.ReadAllText(claudes), File.ReadAllText(kept));
        Assert.Contains("look at the code", File.ReadAllText(kept));
        Assert.Equal("", app.Crashes());
    }

    [AvaloniaFact]
    public async Task A_conversation_saved_on_the_other_machine_is_brought_in_before_the_agent_resumes()
    {
        using var app = DargApp.Make();
        var sid = "carried-" + Guid.NewGuid().ToString("N");
        var store = AgentStore.Folder("proj", app.Home, app.UserHomeFolder);
        var then = DateTime.Now.AddHours(-1);
        AgentStore.Save(store, new AgentRecord
        {
            Id = "carried", Name = "Carried over from the PC", Cwd = app.Repo, Purpose = AgentPurposes.Chat, SessionId = sid, Created = then, Updated = then,
            Items = [new ItemRecord { Kind = "user", Text = "look at the docs" }, new ItemRecord { Kind = "text", Text = "Looked." }],
        });
        // its conversation as the other machine's turn end kept it, synced in with .darg; Claude here has none
        var saved = Path.Combine(AgentStore.AgentFolder(store, "carried"), "session", sid + ".jsonl");
        Directory.CreateDirectory(Path.GetDirectoryName(saved)!);
        File.WriteAllText(saved, "{\"type\":\"user\",\"message\":{\"content\":\"look at the docs\"},\"cwd\":\"D:\\\\elsewhere\"}\n");
        var length = new FileInfo(saved).Length;
        var local = SessionCarry.ConversationFile(SessionCarry.Projects(app.Env), app.Repo, sid);
        Assert.False(File.Exists(local));

        await app.Start();
        var agent = app.Agents.Agents.Single(a => a.Id == "carried");
        agent.Compose = "carry on from there";
        agent.SendCommand.Execute(null);
        await app.Until(() => app.ClaudeCalls().Any(c => (string?)c["kind"] == "start"), "its session to resume");
        var start = app.ClaudeCalls().First(c => (string?)c["kind"] == "start");
        var args = start["args"]!.AsArray().Select(a => (string)a!).ToList();
        Assert.Equal(sid, args[args.IndexOf("--resume") + 1]);
        Assert.Equal(length, (long?)start["conversation"]); // claude found the saved conversation under its own key as it started
        Assert.Contains(agent.Items.OfType<NoteItem>(), n => n.Text.StartsWith("Brought its conversation in", StringComparison.Ordinal));
        await app.Until(() => app.Prompts().Any(p => p.Contains("carry on from there")), "the message to reach it");
        await app.Until(() => agent.State == AgentState.Idle, "its turn to end");
        AgentStore.Flush();

        // and this machine's turn is kept back into session/, for the other machine
        Assert.Contains("carry on from there", File.ReadAllText(saved));
        Assert.Equal(File.ReadAllText(local), File.ReadAllText(saved));
        Assert.Equal("", app.Crashes());
    }
}
