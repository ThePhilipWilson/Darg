using Avalonia.Headless.XUnit;
using Darg.Core;
using Darg.Desktop.ViewModels;
using Xunit;

namespace Darg.Desktop.Tests;

public class AwayRecapTests
{
    [Fact]
    public void Lines_are_one_per_project_with_counts()
    {
        var at = DateTime.Now;
        var items = new[]
        {
            new AwayRecap.Item("a", "Alpha", AwayRecap.Kind.Finished, "x", at), new AwayRecap.Item("a", "Alpha", AwayRecap.Kind.Finished, "y", at),
            new AwayRecap.Item("a", "Alpha", AwayRecap.Kind.NeedsYou, "z", at), new AwayRecap.Item("b", "Beta", AwayRecap.Kind.Failed, "w", at),
        };
        var lines = AwayRecap.Lines(items);
        Assert.Equal(2, lines.Count);
        Assert.Equal("Alpha: 1 needs you, 2 finished", lines[0].Line);
        Assert.Equal("Beta: 1 failed", lines[1].Line);
        Assert.Equal(AwayRecap.Kind.NeedsYou, AwayRecap.KindOf("has a question"));
        Assert.Equal(AwayRecap.Kind.Failed, AwayRecap.KindOf("stopped with an error"));
        Assert.True(AwayRecap.IsRoutine("finished"));
    }

    [AvaloniaFact]
    public async Task Finishes_while_away_make_no_toasts_and_come_back_as_one_recap_line()
    {
        using var app = DargApp.Make();
        await app.Start();
        var away = AwayRecap.AwayAfter;
        AwayRecap.AwayAfter = TimeSpan.Zero;
        try
        {
            app.Main.WindowActive = true;
            app.Main.WindowActive = false;
            var before = Sandbox.Notifications.Count;
            var agents = Enumerable.Range(0, 3).Select(i => app.Agents.Start("say hello", app.Repo, name: "hello" + i)).ToList();
            await app.Until(() => agents.All(a => a.State == AgentState.Idle), "the turns to end");
            await app.Until(() => app.Main.Notifications.Count(n => n.What == "finished") >= 3, "the finishes to be logged");
            lock (Sandbox.Notifications) Assert.Equal(before, Sandbox.Notifications.Count);

            app.Main.WindowActive = true;

            var recap = app.Main.Notifications.Where(n => n.What == AwayRecap.Heading).ToList();
            Assert.Single(recap);
            Assert.Contains("3 finished", recap[0].Detail);
            Assert.True(app.Main.ShowNotifications);
        }
        finally { AwayRecap.AwayAfter = away; }
    }

    [AvaloniaFact]
    public async Task A_short_look_away_still_toasts()
    {
        using var app = DargApp.Make();
        await app.Start();
        app.Main.WindowActive = true;
        app.Main.WindowActive = false;
        var agent = app.Agents.Start("FAKE_TURN_ERROR", app.Repo, name: "hello");
        await app.Until(() => { lock (Sandbox.Notifications) return Sandbox.Notifications.Any(n => n.AgentId == agent.Id && n.Title.Contains("stopped with an error")); }, "the toast");
    }
}
