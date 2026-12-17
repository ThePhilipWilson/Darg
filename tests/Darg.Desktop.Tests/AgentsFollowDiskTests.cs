using Avalonia.Headless.XUnit;
using System.Text.Json;
using Darg.Core;
using Darg.Core.Tests;
using Darg.Desktop.ViewModels;

namespace Darg.Desktop.Tests;

public class AgentsFollowDiskTests
{
    static readonly JsonSerializerOptions Camel = new() { PropertyNamingPolicy = JsonNamingPolicy.CamelCase, WriteIndented = true };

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
        var store = AgentStore.Folder("proj", app.Home, app.UserHomeFolder);
        var then = DateTime.Now.AddHours(-1);
        Arrive(store, AgentStore.AgentFile, "kept", "Kept agent", then, "Before the pull.", app.Repo);
        Arrive(store, AgentStore.AgentFile, "doomed", "Doomed agent", then.AddMinutes(-1), "Soon gone.", app.Repo);
        await app.Start();
        var agents = app.Agents;
        Assert.NotNull(agents.Find("kept"));
        Assert.NotNull(agents.Find("doomed"));
        agents.Selected = agents.Find("kept");

        Arrive(store, AgentStore.AgentFile, "arrived", "Arrived agent", DateTime.Now, "Made on the other machine.", app.Repo);
        await app.Until(() => agents.Find("arrived") is not null, "the new record to be listed", 60);
        Assert.Contains(agents.Find("arrived")!.Items.OfType<TextItem>(), t => t.Text == "Made on the other machine.");
        Assert.Contains(agents.Listed, a => a.Id == "arrived");

        Arrive(store, AgentStore.AgentFile, "kept", "Kept agent, carried on", DateTime.Now, "After the pull.", app.Repo);
        await app.Until(() => agents.Find("kept")?.Items.OfType<TextItem>().Any(t => t.Text == "After the pull.") == true, "the changed record to be read again", 60);
        var kept = agents.Find("kept")!;
        Assert.Equal("Kept agent, carried on", kept.Name);
        Assert.Same(kept, agents.Shown);
        Assert.Single(agents.Agents, a => a.Id == "kept");

        Directory.Delete(AgentStore.AgentFolder(store, "doomed"), recursive: true);
        await app.Until(() => agents.Find("doomed") is null, "the deleted record to leave the list", 60);
        Assert.DoesNotContain(agents.Listed, a => a.Id == "doomed");

        var live = agents.Start("say hi", name: "Live agent", purpose: AgentPurposes.Chat);
        await app.Until(() => live.State == AgentState.Idle, "the live agent's first turn to end", 120);
        AgentStore.Flush();
        var liveFile = AgentStore.PathOf(store, live.Id);
        Assert.True(File.Exists(liveFile), "the live agent saved");
        Directory.Delete(AgentStore.AgentFolder(store, live.Id), recursive: true);
        await Task.Delay(AgentsViewModel.FollowAfter * 3);
        await agents.FollowNow();
        Assert.Same(live, agents.Find(live.Id));
        Assert.False(File.Exists(liveFile), "not written back before it saves");
        live.Say("again", "again");
        await app.Until(() => live.State == AgentState.Idle && app.Prompts().Any(p => p.Contains("again")), "its next turn to end", 120);
        AgentStore.Flush();
        Assert.True(File.Exists(liveFile), "its next save wrote it back");
        await agents.FollowNow();
        Assert.Same(live, agents.Find(live.Id));
        Assert.Equal("", app.Crashes());
    }

    [AvaloniaFact]
    public async Task A_turn_ending_reads_no_other_agents_file_and_a_change_from_elsewhere_reads_only_that_one()
    {
        using var app = DargApp.Make();
        var probe = new FakeAgentStoreProbe();
        app.Services = app.Services with { StoreProbe = probe };
        var store = AgentStore.Folder("proj", app.Home, app.UserHomeFolder);
        var then = DateTime.Now.AddHours(-1);
        string[] others = ["other-1", "other-2", "other-3", "other-4"];
        for (var i = 0; i < others.Length; i++)
        {
            Arrive(store, AgentStore.AgentFile, others[i], "Other agent " + i, then.AddMinutes(-i), "Old reply.", app.Repo);
            File.SetLastWriteTimeUtc(AgentStore.PathOf(store, others[i]), DateTime.UtcNow.AddMinutes(-10 - i));
        }
        await app.Start();
        var agents = app.Agents;
        Assert.All(others, id => Assert.NotNull(agents.Find(id)));

        var mine = Path.GetFullPath(store);
        var reads = new List<string>();
        void Count(string f) { if (f.StartsWith(mine, StringComparison.OrdinalIgnoreCase)) lock (reads) reads.Add(Path.GetFileName(Path.GetDirectoryName(f))!); }
        probe.OnRead = Count;
        try
        {
            var follows = 0;
            agents.StoreFollowed += _ => follows++;
            var live = agents.Start("say hi", name: "Live agent", purpose: AgentPurposes.Chat);
            await app.Until(() => live.State == AgentState.Idle, "the agent's turn to end", 120);
            AgentStore.Flush();
            await Task.Delay(AgentsViewModel.FollowAfter * 3);
            await agents.FollowNow();
            lock (reads) Assert.DoesNotContain(reads, id => others.Contains(id));
            lock (reads) reads.Clear();

            Arrive(store, AgentStore.AgentFile, "other-2", "Other agent, carried on elsewhere", DateTime.Now, "New reply.", app.Repo);
            await app.Until(() => agents.Find("other-2")?.Items.OfType<TextItem>().Any(t => t.Text == "New reply.") == true, "the changed record to be read again", 60);
            await agents.FollowNow();
            lock (reads) Assert.Equal(["other-2"], reads.Distinct());
        }
        finally { probe.Off(); }
        Assert.Equal("", app.Crashes());
    }

    [AvaloniaFact]
    public async Task Fettle_chats_follow_records_added_changed_and_deleted_on_disk()
    {
        using var app = DargApp.Make();
        var chats = AgentStore.ChatsFolder("proj", app.Home, app.UserHomeFolder);
        var then = DateTime.Now.AddHours(-1);
        Arrive(chats, AgentStore.ChatFile, "chat-a", "First chat", then, "An old answer.", app.Home, project: "proj");
        await app.Start();
        var fettle = app.Main.Mascot;
        await app.Until(() => fettle.Agent?.Id == "chat-a", "the saved chat to open");

        Arrive(chats, AgentStore.ChatFile, "chat-b", "Second chat", then.AddMinutes(-10), "Another answer.", app.Home, project: "proj");
        await app.Until(() => fettle.Chats.Any(c => c.Id == "chat-b"), "the new chat to be listed", 60);
        Assert.Equal("chat-a", fettle.SelectedChat?.Id);

        Arrive(chats, AgentStore.ChatFile, "chat-a", "First chat, carried on", DateTime.Now, "A new answer.", app.Home, project: "proj");
        await app.Until(() => fettle.Agent?.Items.OfType<TextItem>().Any(t => t.Text == "A new answer.") == true, "the open chat to be read again", 60);
        await app.Until(() => fettle.Chats.Any(c => c.Id == "chat-a" && c.Name == "First chat, carried on"), "its entry renamed", 60);

        Directory.Delete(AgentStore.AgentFolder(chats, "chat-b"), recursive: true);
        await app.Until(() => fettle.Chats.All(c => c.Id != "chat-b"), "the deleted chat to leave the list", 60);
        Directory.Delete(AgentStore.AgentFolder(chats, "chat-a"), recursive: true);
        await app.Until(() => fettle.Agent is null && fettle.Chats.Count == 0, "the open chat, not live, to be let go", 60);
        Assert.Equal("", app.Crashes());
    }

    [AvaloniaFact]
    public async Task A_forgotten_agent_whose_folder_delete_is_slow_is_never_listed_again()
    {
        using var app = DargApp.Make();
        var probe = new FakeAgentStoreProbe();
        app.Services = app.Services with { StoreProbe = probe };
        var store = AgentStore.Folder("proj", app.Home, app.UserHomeFolder);
        Arrive(store, AgentStore.AgentFile, "slowgone", "Slow to go", DateTime.Now.AddHours(-1), "Done.", app.Repo);
        await app.Start();
        var agents = app.Agents;
        var doomed = agents.Find("slowgone");
        Assert.NotNull(doomed);
        var file = AgentStore.PathOf(store, "slowgone");
        using var release = new ManualResetEventSlim();
        probe.BeforeDelete = p => { if (string.Equals(p, file, StringComparison.OrdinalIgnoreCase)) release.Wait(TimeSpan.FromSeconds(30)); };
        try
        {
            agents.ForgetCommand.Execute(doomed);
            Assert.Null(agents.Find("slowgone"));
            Assert.True(File.Exists(file), "the delete is still held");
            await Task.Delay(AgentsViewModel.FollowAfter * 3);
            await agents.FollowNow();
            Assert.Null(agents.Find("slowgone"));
            Assert.DoesNotContain(agents.Listed, a => a.Id == "slowgone");
        }
        finally { release.Set(); probe.Off(); }
        await app.Until(() => !Directory.Exists(AgentStore.AgentFolder(store, "slowgone")), "the folder to go", 60);
        await agents.FollowNow();
        Assert.Null(agents.Find("slowgone"));
        Assert.Equal("", app.Crashes());
    }
}
