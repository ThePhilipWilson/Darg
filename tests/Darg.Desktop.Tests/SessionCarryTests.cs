using Avalonia.Headless.XUnit;
using Darg.Core;
using Darg.Desktop.ViewModels;

namespace Darg.Desktop.Tests;

public class SessionCarryTests
{
    static IFileStore Disk => Darg.Core.Platform.Adapters.DiskFileStore.Instance;
    static string Folder(string path) { Disk.CreateDirectory(path); return path; }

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
        Assert.StartsWith(Path.GetFullPath(Sandbox.RunFolder), Path.GetFullPath(claudes), StringComparison.OrdinalIgnoreCase);
        Assert.True(Disk.Exists(claudes), "fake claude wrote its conversation under the sandbox's Claude folder");
        var kept = Path.Combine(AgentStore.AgentFolder(AgentStore.Folder("proj", app.Home, app.UserHomeFolder), agent.Id), "session", sid + ".jsonl");
        Assert.True(Disk.Exists(kept), "the conversation in the agent's .darg folder");
        Assert.StartsWith(Path.Combine(app.Repo, ".darg", "agents"), kept);
        Assert.Equal(Disk.ReadAllText(claudes), Disk.ReadAllText(kept));
        Assert.Contains("look at the code", Disk.ReadAllText(kept));
        Assert.Equal("", app.Crashes());
    }

    [AvaloniaFact]
    public async Task A_conversation_saved_on_the_other_machine_is_brought_in_before_the_agent_resumes()
    {
        using var app = DargApp.Make();
        var sid = "carried-" + Guid.NewGuid().ToString("N");
        var store = AgentStore.Folder("proj", app.Home, app.UserHomeFolder);
        var then = app.Clock.GetLocalNow().DateTime.AddHours(-1);
        AgentStore.Save(store, new AgentRecord
        {
            Id = "carried", Name = "Carried over from the PC", Cwd = app.Repo, Purpose = AgentPurposes.Chat, SessionId = sid, Created = then, Updated = then,
            Items = [new ItemRecord { Kind = "user", Text = "look at the docs" }, new ItemRecord { Kind = "text", Text = "Looked." }],
        });
        var saved = Path.Combine(AgentStore.AgentFolder(store, "carried"), "session", sid + ".jsonl");
        Disk.CreateDirectory(Path.GetDirectoryName(saved)!);
        Disk.WriteAllText(saved, "{\"type\":\"user\",\"message\":{\"content\":\"look at the docs\"},\"cwd\":\"D:\\\\elsewhere\"}\n");
        var length = Disk.Stamp(saved).Length;
        var local = SessionCarry.ConversationFile(SessionCarry.Projects(app.Env), app.Repo, sid);
        Assert.False(Disk.Exists(local));

        await app.Start();
        var agent = app.Agents.Agents.Single(a => a.Id == "carried");
        agent.Compose = "carry on from there";
        agent.SendCommand.Execute(null);
        await app.Until(() => app.ClaudeCalls().Any(c => (string?)c["kind"] == "start"), "its session to resume");
        var start = app.ClaudeCalls().First(c => (string?)c["kind"] == "start");
        var args = start["args"]!.AsArray().Select(a => (string)a!).ToList();
        Assert.Equal(sid, args[args.IndexOf("--resume") + 1]);
        Assert.Equal(length, (long?)start["conversation"]);
        Assert.Contains(agent.Items.OfType<NoteItem>(), n => n.Text.StartsWith("Brought its conversation in", StringComparison.Ordinal));
        await app.Until(() => app.Prompts().Any(p => p.Contains("carry on from there")), "the message to reach it");
        await app.Until(() => agent.State == AgentState.Idle, "its turn to end");
        AgentStore.Flush();

        Assert.Contains("carry on from there", Disk.ReadAllText(saved));
        Assert.Equal(Disk.ReadAllText(local), Disk.ReadAllText(saved));
        Assert.Equal("", app.Crashes());
    }
}
