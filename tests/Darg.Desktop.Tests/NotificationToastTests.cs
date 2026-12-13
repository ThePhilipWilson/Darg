using Avalonia.Headless.XUnit;
using Darg.Core;
using Darg.Desktop.ViewModels;
using Xunit;

namespace Darg.Desktop.Tests;

/// <summary>WOR-0469: only what needs the person (a question, a permission ask, a decision, a failure) is a system toast;
/// a turn that finishes is recorded in the notifications list and nowhere louder.</summary>
public class NotificationToastTests
{
    [AvaloniaFact]
    public async Task Ten_agents_that_finish_are_all_listed_and_none_is_a_toast()
    {
        using var app = DargApp.Make();
        await app.Start();
        var agents = Enumerable.Range(1, 10).Select(i => app.Agents.Start("say hello", app.Repo, name: $"quiet {i}")).ToList();

        await app.Until(() => agents.All(a => a.State == AgentState.Idle), "all ten turns to end");
        await app.Until(() => app.Main.Notifications.Count(n => n.What == NotificationEntry.Finished) == 10, "ten finished entries in the list");
        await DargApp.Settle(300);

        lock (Sandbox.Notifications) Assert.Empty(Sandbox.Notifications);
    }

    [AvaloniaFact]
    public async Task A_question_and_a_failed_turn_each_ping_once_and_a_finished_one_does_not()
    {
        using var app = DargApp.Make();
        await app.Start();
        var quiet = app.Agents.Start("say hello", app.Repo, name: "quiet");
        var failing = app.Agents.Start("FAKE_TURN_ERROR", app.Repo, name: "failing");
        var asking = app.Agents.Start("FAKE_ASK pick", app.Repo, name: "asking");

        await app.Until(() => failing.State == AgentState.Idle && quiet.State == AgentState.Idle && asking.State == AgentState.NeedsYou, "the three to settle");
        await app.Until(() => app.Main.Notifications.Any(n => n.AgentId == quiet.Id && n.What == NotificationEntry.Finished), "the finished entry");
        await DargApp.Settle(300);

        lock (Sandbox.Notifications)
        {
            Assert.DoesNotContain(Sandbox.Notifications, n => n.AgentId == quiet.Id);
            var failed = Assert.Single(Sandbox.Notifications, n => n.AgentId == failing.Id);
            Assert.Contains("stopped with an error", failed.Title);
            var asked = Assert.Single(Sandbox.Notifications, n => n.AgentId == asking.Id);
            Assert.True(asked.NeedsYou);
        }
        Assert.Contains(app.Main.Notifications, n => n.AgentId == failing.Id && n.What == NotificationEntry.Failed);
    }
}
