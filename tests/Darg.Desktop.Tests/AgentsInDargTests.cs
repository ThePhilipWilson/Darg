using Avalonia.Headless.XUnit;
using System.Text.Json;
using Darg.Core;
using Darg.Desktop.ViewModels;

namespace Darg.Desktop.Tests;

/// <summary>AGE-0003: saved agents and a project's Fettle chats live in its .darg, a folder each, moved in from the
/// instance folder once; a chat of no project stays in the instance; a resumed Fettle chat works across this machine's
/// projects, not the folders it was saved with.</summary>
public class AgentsInDargTests
{
    static readonly JsonSerializerOptions Camel = new() { PropertyNamingPolicy = JsonNamingPolicy.CamelCase, WriteIndented = true };

    /// <summary>A record as Darg wrote it before AGE-0003 (and AGE-0001): a flat file with absolute paths.</summary>
    static void Old(string folder, object record, string id)
    {
        Directory.CreateDirectory(folder);
        File.WriteAllText(Path.Combine(folder, id + ".json"), JsonSerializer.Serialize(record, Camel));
    }

    [AvaloniaFact]
    public async Task Old_agents_and_chats_move_into_dot_darg_once_and_a_resumed_chat_gets_this_machines_folders()
    {
        using var app = DargApp.Make();
        var then = DateTime.Now.AddHours(-2);
        var agents = Path.Combine(app.Home, "agents");
        Old(Path.Combine(agents, "proj"), new
        {
            id = "old-agent", name = "An old agent", cwd = app.Repo, purpose = "chat", sessionId = "s-agent",
            args = new[] { "--add-dir", app.Docs }, created = then, updated = then,
            items = new[] { new { kind = "user", text = "look at the docs" }, new { kind = "text", text = "Looked." } },
        }, "old-agent");
        // saved on the other machine: its folders aren't here
        Old(Path.Combine(agents, "~bench"), new
        {
            id = "old-chat", name = "An old chat", cwd = app.Home, project = "proj", sessionId = "s-chat",
            args = new[] { "--add-dir", "Z:/elsewhere/Gone", "--append-system-prompt-file", "Z:/elsewhere/fettle-briefing.md" },
            created = then, updated = then, items = new[] { new { kind = "user", text = "what's on the board" } },
        }, "old-chat");
        Old(Path.Combine(agents, "~bench"), new
        {
            id = "loose-chat", name = "A chat of no project", cwd = app.Home, sessionId = "s-loose",
            created = then.AddMinutes(-5), updated = then.AddMinutes(-5), items = new[] { new { kind = "user", text = "hello" } },
        }, "loose-chat");

        await app.Start();

        var agentFile = Path.Combine(app.Repo, ".darg", "agents", "old-agent", "agent.json");
        var chatFile = Path.Combine(app.Repo, ".darg", "chats", "old-chat", "chat.json");
        var looseFile = Path.Combine(app.Home, "synced", "chats", "loose-chat", "chat.json");
        Assert.True(File.Exists(agentFile), "the agent's file in .darg/agents");
        Assert.True(File.Exists(chatFile), "the project's chat in .darg/chats");
        Assert.True(File.Exists(looseFile), "the chat of no project in synced/chats");
        Assert.False(Directory.Exists(Path.Combine(agents, "proj")), "the old agents folder");
        Assert.False(Directory.Exists(Path.Combine(agents, "~bench")), "the old chats folder");
        Assert.Contains("\"{repo:repo}\"", File.ReadAllText(agentFile)); // its paths as tokens (AGE-0001)
        Assert.Contains("Moved 1 saved agent and 2 Fettle chats", app.Main.FooterLine);

        var agent = Assert.Single(app.Agents.Agents, a => a.Id == "old-agent");
        Assert.Equal("An old agent", agent.Name);
        Assert.Equal(app.Repo, agent.Cwd);
        Assert.Contains(agent.Items.OfType<TextItem>(), t => t.Text == "Looked.");
        var fettle = app.Main.Mascot;
        Assert.Contains(fettle.Chats, c => c.Id == "old-chat" && c.Name == "An old chat");
        Assert.Contains(fettle.Chats, c => c.Id == "loose-chat");

        // a second start moves nothing
        await app.Reopen();
        Assert.DoesNotContain("Moved", app.Main.FooterLine);
        Assert.True(File.Exists(agentFile) && File.Exists(chatFile) && File.Exists(looseFile), "the files where they were");
        Assert.Single(app.Agents.Agents, a => a.Id == "old-agent");
        fettle = app.Main.Mascot;
        Assert.Contains(fettle.Chats, c => c.Id == "old-chat");

        // forgetting deletes the agent's folder, and a chat's
        app.Agents.ForgetCommand.Execute(app.Agents.Agents.Single(a => a.Id == "old-agent"));
        fettle.ForgetChat("loose-chat");
        AgentStore.Flush();
        Assert.False(Directory.Exists(Path.GetDirectoryName(agentFile)), "the forgotten agent's folder");
        Assert.False(Directory.Exists(Path.GetDirectoryName(looseFile)), "the forgotten chat's folder");

        // the old chat carries on with this instance's projects and briefing, not the folders it was saved with
        fettle.SelectedChat = fettle.Chats.Single(c => c.Id == "old-chat");
        Assert.Equal("old-chat", fettle.Agent?.Id);
        fettle.Compose = "and now?";
        fettle.SendCommand.Execute(null);
        await app.Until(() => app.ClaudeCalls().Any(c => (string?)c["kind"] == "start"), "the chat's session to resume");
        var args = app.ClaudeCalls().First(c => (string?)c["kind"] == "start")["args"]!.AsArray().Select(a => (string)a!).ToList();
        Assert.Equal("s-chat", args[args.IndexOf("--resume") + 1]);
        Assert.DoesNotContain("Z:/elsewhere/Gone", args);
        Assert.Contains(app.Repo, args);
        Assert.Equal(Path.Combine(app.Home, "fettle-briefing.md"), args[args.IndexOf("--append-system-prompt-file") + 1]);
        await app.Until(() => app.Prompts().Any(p => p.Contains("and now?")), "the message to reach it");
        await app.Until(() => !fettle.Agent!.Working, "its turn to end");
        AgentStore.Flush();
        Assert.True(File.Exists(chatFile), "the chat saved where it lives");
        Assert.Equal("", app.Crashes());
    }

    [AvaloniaFact]
    public async Task A_chat_of_no_project_moves_to_the_project_it_carries_on_in()
    {
        using var app = DargApp.Make();
        var loose = AgentStore.ChatsFolder(null, app.Home, app.UserHomeFolder);
        // a picture a tool sent back, in the chat's own folder (AGE-0004): it goes with the chat
        var preview = Path.Combine(Directory.CreateDirectory(AgentStore.PicturesFolder(loose, "drifter")).FullName, "shot.png");
        File.WriteAllBytes(preview, Convert.FromBase64String("iVBORw0KGgoAAAANSUhEUgAAAAEAAAABCAYAAAAfFcSJAAAADUlEQVR42mP8z8BQDwAEhQGAhKmMIQAAAABJRU5ErkJggg=="));
        AgentStore.Save(loose, new AgentRecord { Id = "drifter", Name = "A drifting chat", Cwd = app.Home, SessionId = "s-drift", Created = DateTime.Now, Updated = DateTime.Now,
            Items = [new ItemRecord { Kind = "tool", Name = "mcp__x__shot", Summary = "", Images = [preview] }] });
        await app.Start();
        var fettle = app.Main.Mascot;
        fettle.SelectedChat = fettle.Chats.Single(c => c.Id == "drifter");
        fettle.Compose = "carry on";
        fettle.SendCommand.Execute(null);
        await app.Until(() => app.Prompts().Any(p => p.Contains("carry on")), "the message to reach it");
        await app.Until(() => !fettle.Agent!.Working, "its turn to end");
        AgentStore.Flush();
        Assert.Equal("proj", fettle.Agent!.Project);
        Assert.True(File.Exists(AgentStore.PathOf(AgentStore.ChatsFolder("proj", app.Home, app.UserHomeFolder), "drifter")), "saved in the project's .darg/chats");
        Assert.False(Directory.Exists(AgentStore.AgentFolder(loose, "drifter")), "and no longer in the instance's");
        var moved = Path.Combine(AgentStore.PicturesFolder(AgentStore.ChatsFolder("proj", app.Home, app.UserHomeFolder), "drifter"), "shot.png");
        Assert.True(File.Exists(moved), "its picture went with it");
        Assert.Equal(moved, fettle.Agent.Items.OfType<ToolItem>().First(t => t.Name == "mcp__x__shot").Gallery.Single().File);
        var saved = AgentStore.List(AgentStore.ChatsFolder("proj", app.Home, app.UserHomeFolder)).Single(r => r.Id == "drifter");
        Assert.Equal([moved], saved.Items.First(i => i.Name == "mcp__x__shot").Images);
        Assert.Equal("", app.Crashes());
    }
}
