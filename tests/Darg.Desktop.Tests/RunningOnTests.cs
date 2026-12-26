using System.Net;
using System.Text;
using System.Text.Json.Nodes;
using Avalonia.Headless.XUnit;
using Darg.Core;
using Darg.Desktop.ViewModels;

namespace Darg.Desktop.Tests;

public class RunningOnTests
{
    static readonly MachineMark Mac = new("the-mac-id", "STUDIO", "mac");

    static AgentRecord OnTheMac(DargApp app, DateTimeOffset? since, string? cardId = null, string id = "macagent")
    {
        var r = new AgentRecord
        {
            Id = id, Name = "Tidy the docs", Cwd = app.Repo, CardId = cardId, Purpose = AgentPurposes.Chat, SessionId = "sess-mac",
            Machine = Mac, TurnStarted = since, Created = DateTime.Now.AddMinutes(-30), Updated = DateTime.Now.AddMinutes(-2),
            Items = [new() { Kind = "user", Text = "tidy the docs" }, new() { Kind = "text", Text = "Tidying them on the Mac." }],
        };
        AgentStore.Save(AgentStore.Folder("proj", app.Home, app.UserHomeFolder), r);
        return r;
    }

    static string Clock(DateTimeOffset t) => t.ToLocalTime().ToString(
        t.ToLocalTime().Date == DateTime.Today ? "HH:mm" : "ddd HH:mm", System.Globalization.CultureInfo.InvariantCulture);

    static int Resumes(DargApp app, string session) =>
        app.ClaudeCalls().Count(c => (string?)c["kind"] == "start" && c["args"]!.AsArray().Select(a => (string?)a).ToList() is var args
            && args.IndexOf("--resume") is var i and >= 0 && i + 1 < args.Count && args[i + 1] == session);

    [AvaloniaFact]
    public async Task A_record_running_on_another_machine_lists_where_and_refuses_say()
    {
        using var app = DargApp.Make();
        var since = DateTimeOffset.Now.AddMinutes(-3);
        OnTheMac(app, since);
        await app.Start();
        await app.Api("show", new { project = "proj", agent = "macagent" });

        var agent = app.Agents.Find("macagent")!;
        var line = $"Running on the Mac since {Clock(since)}";
        Assert.Equal(line, agent.StateText);
        Assert.Equal(line, agent.RunningOn);
        Assert.False(agent.CanCompose);
        Assert.True(agent.IsLiveOnCard);
        app.Shot("running-on-the-mac");

        var listed = JsonNode.Parse(await app.Api("agents", new { project = "proj" }))!.AsArray().Single(a => (string?)a!["id"] == "macagent")!;
        Assert.Equal(line, (string?)listed["runningOn"]!["text"]);
        Assert.Equal("the Mac", (string?)listed["runningOn"]!["machine"]);
        var one = JsonNode.Parse(await app.Api("agent", new { id = "macagent" }))!;
        Assert.Equal(line, (string?)one["runningOn"]!["text"]);

        var refused = await Assert.ThrowsAsync<InvalidOperationException>(() => app.Api("say", new { id = "macagent", text = "carry on" }));
        Assert.Contains("running on the Mac since", refused.Message);
        agent.Compose = "carry on";
        agent.SendCommand.Execute(null);
        await DargApp.Settle(300);
        Assert.Equal("carry on", agent.Compose);
        Assert.Equal(0, Resumes(app, "sess-mac"));
        Assert.Equal("", app.Crashes());
    }

    [AvaloniaFact]
    public async Task Once_the_mark_clears_a_message_carries_it_on_here_and_the_transcript_says_so()
    {
        using var app = DargApp.Make();
        var r = OnTheMac(app, DateTimeOffset.Now.AddMinutes(-3));
        await app.Start();
        Assert.True(app.Agents.Find("macagent")!.RunningElsewhere);

        r.TurnStarted = null;
        r.Updated = DateTime.Now;
        r.Items.Add(new ItemRecord { Kind = "note", Text = "Turn done" });
        AgentStore.Save(AgentStore.Folder("proj", app.Home, app.UserHomeFolder), r);
        await app.Until(() => app.Agents.Find("macagent") is { RunningElsewhere: false, CanCompose: true }, "the record's cleared mark to reach the list");
        var agent = app.Agents.Find("macagent")!;
        Assert.Contains(agent.Items, i => i is NoteItem { Text: "Turn done" });

        await app.Api("say", new { id = "macagent", text = "now finish the index" });
        await app.Until(() => Resumes(app, "sess-mac") == 1, "its session to be resumed here");
        Assert.Contains(agent.Items, i => i is NoteItem { Text: "Carried on from the Mac." });
        await app.Until(() => agent.State == AgentState.Idle, "the turn to end");
        AgentStore.Flush();
        var saved = AgentStore.Read(AgentStore.PathOf(AgentStore.Folder("proj", app.Home, app.UserHomeFolder), "macagent"), PathTokens.ForStore(AgentStore.Folder("proj", app.Home, app.UserHomeFolder), AgentStore.PlaceOf(AgentStore.Folder("proj", app.Home, app.UserHomeFolder))?.Home))!;
        Assert.Equal(Machines.This(app.Env, app.Home, Darg.Core.Platform.Adapters.DiskFileStore.Instance).Id, saved.Machine?.Id);
        Assert.Null(saved.TurnStarted);
        Assert.Equal("", app.Crashes());
    }

    [AvaloniaFact]
    public async Task Take_over_asks_once_then_the_agent_is_this_machines()
    {
        using var app = DargApp.Make();
        OnTheMac(app, DateTimeOffset.Now.AddHours(-5));
        await app.Start();
        await app.Api("show", new { project = "proj", agent = "macagent" });
        var agent = app.Agents.Find("macagent")!;

        agent.AskTakeOverCommand.Execute(null);
        Assert.True(agent.ConfirmingTakeOver);
        Assert.True(agent.RunningElsewhere);
        await DargApp.Settle();
        app.Shot("take-over-asks");
        agent.TakeOverCommand.Execute(null);
        Assert.False(agent.RunningElsewhere);
        Assert.True(agent.CanCompose);
        Assert.Contains(agent.Items, i => i is NoteItem n && n.Text.StartsWith("Taken over from the Mac", StringComparison.Ordinal));
        AgentStore.Flush();
        var saved = AgentStore.Read(AgentStore.PathOf(AgentStore.Folder("proj", app.Home, app.UserHomeFolder), "macagent"), PathTokens.ForStore(AgentStore.Folder("proj", app.Home, app.UserHomeFolder), AgentStore.PlaceOf(AgentStore.Folder("proj", app.Home, app.UserHomeFolder))?.Home))!;
        Assert.Equal(Machines.This(app.Env, app.Home, Darg.Core.Platform.Adapters.DiskFileStore.Instance).Id, saved.Machine?.Id);
        Assert.Null(saved.TurnStarted);

        await app.Api("say", new { id = "macagent", text = "carry on here" });
        await app.Until(() => Resumes(app, "sess-mac") == 1, "its session to be resumed here");
        Assert.Equal("", app.Crashes());
    }

    [AvaloniaFact]
    public async Task A_live_agent_whose_record_is_rewritten_to_another_machine_ends_its_session()
    {
        using var app = DargApp.Make();
        using var turns = app.HoldTurns();
        await app.Start();
        await app.Api("start-agent", new { project = "proj", prompt = "look at the code", name = "Look at the code" });
        var agent = app.Agents.Agents.Single();
        await app.Until(() => agent.SessionId is not null && agent.State == AgentState.Working, "the agent to be mid-turn");
        var store = AgentStore.Folder("proj", app.Home, app.UserHomeFolder);
        AgentStore.Flush();
        var mine = AgentStore.Read(AgentStore.PathOf(store, agent.Id), PathTokens.ForStore(store, AgentStore.PlaceOf(store)?.Home))!;
        Assert.Equal(Machines.This(app.Env, app.Home, Darg.Core.Platform.Adapters.DiskFileStore.Instance).Id, mine.Machine?.Id);
        Assert.NotNull(mine.TurnStarted);

        mine.Machine = Mac;
        mine.TurnStarted = DateTimeOffset.Now;
        mine.Updated = DateTime.Now.AddSeconds(1);
        AgentStore.Save(store, mine);

        await app.Until(() => !agent.Open, "its session here to end");
        await app.Until(() => app.Agents.Find(agent.Id) is { RunningElsewhere: true }, "the list to read it again from the Mac's record");
        var now = app.Agents.Find(agent.Id)!;
        Assert.Contains(now.Items, i => i is NoteItem n && n.Text.StartsWith("Taken over on the Mac", StringComparison.Ordinal));
        Assert.False(now.Open);
        turns.Release();
        await DargApp.Settle(1500);
        AgentStore.Flush();
        Assert.Equal(Mac.Id, AgentStore.Read(AgentStore.PathOf(store, agent.Id), PathTokens.ForStore(store, AgentStore.PlaceOf(store)?.Home))!.Machine?.Id);
        Assert.Equal("", app.Crashes());
    }

    [AvaloniaFact]
    public async Task A_decision_for_an_agent_running_elsewhere_and_a_page_it_made_are_refused()
    {
        using var app = DargApp.Make();
        var card = app.Card("voice mode", BoardStore.AttentionName,
            "Dictate into the box.\n\n## Decision\n\n**Question:** Which microphone next?\n**Asked by:** agent macagent, 2026-11-29 08:00\n\n" +
            "- **The USB one** (recommended): try it and say how it went.\n- **The headset**: try that instead.\n\n**Context:** the built-in one failed.\n");
        var since = DateTimeOffset.Now.AddMinutes(-3);
        OnTheMac(app, since, card.Id);
        await app.Start();

        var need = JsonNode.Parse(await app.Api("needs-you", new { project = "proj" }))!.AsArray().Single(n => (string?)n!["card"] == card.Id)!;
        Assert.Equal($"Running on the Mac since {Clock(since)}", (string?)need["runningOn"]!["text"]);
        var refused = await Assert.ThrowsAsync<InvalidOperationException>(() => app.Api("decide", new { project = "proj", card = card.Id, answer = "The USB one" }));
        Assert.Contains("running on the Mac since", refused.Message);
        Assert.DoesNotContain("**Answer:**", File.ReadAllText(Path.Combine(app.BoardFolder, "items", card.File)));

        var server = ArtifactHost.Server!;
        var token = server.ApiUrl.TrimEnd('/').Split('/')[^1];
        using var http = new HttpClient();
        var sent = await http.PostAsync($"{server.Root}reply/{token}/proj/macagent/page.html", new StringContent("picked: 3", Encoding.UTF8, "text/plain"));
        Assert.Equal(HttpStatusCode.Conflict, sent.StatusCode);
        Assert.Contains("running on the Mac since", await sent.Content.ReadAsStringAsync());
        await DargApp.Settle(300);
        Assert.DoesNotContain(app.Agents.Find("macagent")!.Items, i => i is UserItem u && u.Text.Contains("picked: 3"));
        Assert.Equal(0, Resumes(app, "sess-mac"));
        Assert.Equal("", app.Crashes());
    }
}
