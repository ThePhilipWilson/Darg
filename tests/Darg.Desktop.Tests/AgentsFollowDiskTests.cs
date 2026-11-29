using Avalonia.Headless.XUnit;
using System.Text.Json;
using Darg.Core;
using Darg.Desktop.ViewModels;

namespace Darg.Desktop.Tests;

/// <summary>AGE-0007: the Agents list and Fettle's chats follow their folders while Darg runs: a record a pull adds is
/// listed, one changed elsewhere is read again, one deleted leaves the list, and a live agent's deleted record comes back
/// with its next save.</summary>
public class AgentsFollowDiskTests
{
    static readonly JsonSerializerOptions Camel = new() { PropertyNamingPolicy = JsonNamingPolicy.CamelCase, WriteIndented = true };

    /// <summary>A record written as another machine's Darg (through a pull) would leave it: straight into the folder, not
    /// through this app's store.</summary>
    static void Arrive(string store, string file, string id, string name, DateTime updated, string reply, string cwd, string? project = null)
    {
        var dir = Path.Combine(store, id);
        Directory.CreateDirectory(dir);
        File.WriteAllText(Path.Combine(dir, file), JsonSerializer.Serialize(new
        {
            id, name, cwd, project, purpose = project is null ? "chat" : null, sessionId = "s-" + id, created = updated.AddMinutes(-5), updated,
            items = new object[] { new { kind = "user", text = "hello" }, new { kind = "text", text = reply } },
        }, Camel));
    }

    [AvaloniaFact]
    public async Task The_agents_list_follows_records_added_changed_and_deleted_on_disk()
    {
        using var app = DargApp.Make();
        var store = AgentStore.Folder("proj", app.Home);
        var then = DateTime.Now.AddHours(-1);
        Arrive(store, AgentStore.AgentFile, "kept", "Kept agent", then, "Before the pull.", app.Repo);
        Arrive(store, AgentStore.AgentFile, "doomed", "Doomed agent", then.AddMinutes(-1), "Soon gone.", app.Repo);
        await app.Start();
        var agents = app.Agents;
        Assert.NotNull(agents.Find("kept"));
        Assert.NotNull(agents.Find("doomed"));
        agents.Selected = agents.Find("kept");

        // a new record appears
        Arrive(store, AgentStore.AgentFile, "arrived", "Arrived agent", DateTime.Now, "Made on the other machine.", app.Repo);
        await app.Until(() => agents.Find("arrived") is not null, "the new record to be listed", 10);
        Assert.Contains(agents.Find("arrived")!.Items.OfType<TextItem>(), t => t.Text == "Made on the other machine.");
        Assert.Contains(agents.Listed, a => a.Id == "arrived");

        // a saved one changed elsewhere is read again, and stays the one shown
        Arrive(store, AgentStore.AgentFile, "kept", "Kept agent, carried on", DateTime.Now, "After the pull.", app.Repo);
        await app.Until(() => agents.Find("kept")?.Items.OfType<TextItem>().Any(t => t.Text == "After the pull.") == true, "the changed record to be read again", 10);
        var kept = agents.Find("kept")!;
        Assert.Equal("Kept agent, carried on", kept.Name);
        Assert.Same(kept, agents.Shown);
        Assert.Single(agents.Agents, a => a.Id == "kept");

        // a deleted one leaves the list
        Directory.Delete(AgentStore.AgentFolder(store, "doomed"), recursive: true);
        await app.Until(() => agents.Find("doomed") is null, "the deleted record to leave the list", 10);
        Assert.DoesNotContain(agents.Listed, a => a.Id == "doomed");

        // a live agent's deleted record stays listed and comes back with its next save
        var live = agents.Start("say hi", name: "Live agent", purpose: AgentPurposes.Chat);
        await app.Until(() => live.State == AgentState.Idle, "the live agent's first turn to end");
        AgentStore.Flush();
        var liveFile = AgentStore.PathOf(store, live.Id);
        Assert.True(File.Exists(liveFile), "the live agent saved");
        Directory.Delete(AgentStore.AgentFolder(store, live.Id), recursive: true);
        await Task.Delay(AgentsViewModel.FollowAfter * 3); // the watcher's read lands
        await agents.FollowNow();
        Assert.Same(live, agents.Find(live.Id));
        Assert.False(File.Exists(liveFile), "not written back before it saves");
        live.Say("again", "again");
        await app.Until(() => live.State == AgentState.Idle && app.Prompts().Any(p => p.Contains("again")), "its next turn to end");
        AgentStore.Flush();
        Assert.True(File.Exists(liveFile), "its next save wrote it back");
        await agents.FollowNow();
        Assert.Same(live, agents.Find(live.Id));
        Assert.Equal("", app.Crashes());
    }

    [AvaloniaFact]
    public async Task Fettle_chats_follow_records_added_changed_and_deleted_on_disk()
    {
        using var app = DargApp.Make();
        var chats = AgentStore.ChatsFolder("proj", app.Home);
        var then = DateTime.Now.AddHours(-1);
        Arrive(chats, AgentStore.ChatFile, "chat-a", "First chat", then, "An old answer.", app.Home, project: "proj");
        await app.Start();
        var fettle = app.Main.Mascot;
        await app.Until(() => fettle.Agent?.Id == "chat-a", "the saved chat to open");

        Arrive(chats, AgentStore.ChatFile, "chat-b", "Second chat", then.AddMinutes(-10), "Another answer.", app.Home, project: "proj");
        await app.Until(() => fettle.Chats.Any(c => c.Id == "chat-b"), "the new chat to be listed", 10);
        Assert.Equal("chat-a", fettle.SelectedChat?.Id); // the open chat stays picked

        Arrive(chats, AgentStore.ChatFile, "chat-a", "First chat, carried on", DateTime.Now, "A new answer.", app.Home, project: "proj");
        await app.Until(() => fettle.Agent?.Items.OfType<TextItem>().Any(t => t.Text == "A new answer.") == true, "the open chat to be read again", 10);
        await app.Until(() => fettle.Chats.Any(c => c.Id == "chat-a" && c.Name == "First chat, carried on"), "its entry renamed", 10);

        Directory.Delete(AgentStore.AgentFolder(chats, "chat-b"), recursive: true);
        await app.Until(() => fettle.Chats.All(c => c.Id != "chat-b"), "the deleted chat to leave the list", 10);
        Directory.Delete(AgentStore.AgentFolder(chats, "chat-a"), recursive: true);
        await app.Until(() => fettle.Agent is null && fettle.Chats.Count == 0, "the open chat, not live, to be let go", 10);
        Assert.Equal("", app.Crashes());
    }
}
