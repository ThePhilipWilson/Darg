using Avalonia.Headless.XUnit;
using Darg.Core;
using Darg.Desktop.ViewModels;
using Xunit;

namespace Darg.Desktop.Tests;

/// <summary>WOR-0308: clicking a notification opens what it is about, whatever is on screen: the agent while it is listed,
/// else (a card agent is forgotten once its turn ends) its card's newest report, else the card; a card's decision opens
/// the card; and a click that came before the window existed (a toast clicked while Darg was closed) isn't lost.</summary>
public class NotificationClickTests
{
    /// <summary>A card agent's long turn ends: the notification it raised, once the agent has left the list.</summary>
    static async Task<Notifier.Notification> FinishedAndForgotten(DargApp app, Card card)
    {
        await app.Api("work-on", new { project = "proj", card = card.Id });
        var agent = app.Agents.ForCard(card.Id)!;
        // a finished turn is listed, not toasted (WOR-0469): click the list's entry as a toast's click would
        await app.Until(() => app.Main.Notifications.Any(n => n.AgentId == agent.Id && n.What == NotificationEntry.Finished), "the finished entry in the list");
        await app.Until(() => !app.Agents.Agents.Contains(agent), "the finished task agent to leave the list (WOR-0183)");
        var e = app.Main.Notifications.Last(n => n.AgentId == agent.Id && n.What == NotificationEntry.Finished);
        return new Notifier.Notification(e.ProjectId, e.AgentId, e.Title, e.Project, e.Detail, false, e.CardId);
    }

    /// <summary>Somewhere else on screen, with Setup over the tabs, so the click has to move both.</summary>
    static void LookElsewhere(DargApp app)
    {
        app.Project.OpenCommand.Execute(nameof(Section.Home));
        app.Main.OpenSetupCommand.Execute(null);
        Assert.NotNull(app.Main.Setup);
    }

    [AvaloniaFact]
    public async Task A_finished_card_agents_notification_carries_its_card_and_opens_its_report_once_the_agent_is_gone()
    {
        using var app = DargApp.Make();
        var card = app.Card("tidy the footer", "To Do");
        await app.Start();
        var note = await FinishedAndForgotten(app, card);
        Assert.Equal(card.Id, note.CardId);
        Assert.Contains(app.Main.Notifications, n => n.AgentId == note.AgentId && n.CardId == card.Id);
        lock (Sandbox.Notifications) Assert.DoesNotContain(Sandbox.Notifications, n => n.AgentId == note.AgentId); // listed, never toasted (WOR-0469)
        var report = Path.Combine(app.Project.Reports!.Folder, $"20261205-0900-{card.Id}.md");
        File.WriteAllText(report, $"---\ncard: {card.Id}\ntitle: tidy the footer\ndate: 2026-12-05 09:00\n---\n\n## Done\n\nTidied.\n");
        LookElsewhere(app);

        app.Toasts.Click(note);

        await app.Until(() => app.Project.Section == Section.Reports && app.Project.Reports.Selected?.Report.Card == card.Id, "the card's report to open");
        Assert.Null(app.Main.Setup);
        app.Shot("report-opened");
    }

    [AvaloniaFact]
    public async Task A_finished_card_agents_notification_opens_the_card_when_it_has_no_report()
    {
        using var app = DargApp.Make();
        var card = app.Card("tidy the header", "To Do");
        await app.Start();
        var note = await FinishedAndForgotten(app, card);
        foreach (var f in Directory.GetFiles(app.Project.Reports!.Folder, $"*{card.Id}*")) File.Delete(f); // whatever the fake wrote
        LookElsewhere(app);

        app.Toasts.Click(note);

        await app.Until(() => app.Project.Section == Section.Board && app.Board.Editor?.CardId == card.Id, "the card's panel to open");
        Assert.Null(app.Main.Setup);
    }

    [AvaloniaFact]
    public async Task A_listed_agents_notification_opens_the_agent()
    {
        using var app = DargApp.Make();
        await app.Start();
        var agent = app.Agents.Start("say hello", app.Repo, name: "hello");
        await app.Until(() => agent.State == AgentState.Idle, "the turn to end");
        LookElsewhere(app);

        app.Toasts.Click(new Notifier.Notification("proj", agent.Id, "hello: has a question", "Proj", "", NeedsYou: true));

        await app.Until(() => app.Project.Section == Section.Agents && app.Agents.Selected == agent, "the agent to open");
        Assert.Null(app.Main.Setup);
    }

    [AvaloniaFact]
    public async Task An_agent_gone_with_no_card_opens_the_projects_agents()
    {
        using var app = DargApp.Make();
        await app.Start();
        LookElsewhere(app);

        app.Toasts.Click(new Notifier.Notification("proj", "no-such-agent", "x: finished", "Proj", ""));

        await app.Until(() => app.Project.Section == Section.Agents, "the Agents section to open");
        Assert.Null(app.Main.Setup);
    }

    [AvaloniaFact]
    public async Task A_cards_decision_notification_opens_the_card_from_another_section()
    {
        using var app = DargApp.Make();
        var card = app.Card("voice mode", BoardStore.AttentionName);
        await app.Start();
        LookElsewhere(app);

        app.Toasts.Click(new Notifier.Notification("proj", MainViewModel.CardPrefix + card.Id, "needs your decision", "Proj", "", NeedsYou: true));

        await app.Until(() => app.Project.Section == Section.Board && app.Board.Editor?.CardId == card.Id, "the card's panel to open");
        Assert.Null(app.Main.Setup);
    }

    [AvaloniaFact]
    public async Task A_click_before_the_window_exists_opens_its_card_once_it_does()
    {
        using var app = DargApp.Make();
        var card = app.Card("voice mode", BoardStore.AttentionName);
        // Windows starts Darg for a toast clicked while it was closed, and reports the click before any window
        app.Toasts.Click(new Notifier.Notification("proj", MainViewModel.CardPrefix + card.Id, "needs your decision", "Proj", "", NeedsYou: true));

        await app.Start();

        await app.Until(() => app.Project.Section == Section.Board && app.Board.Editor?.CardId == card.Id, "the card's panel to open");
    }
}
