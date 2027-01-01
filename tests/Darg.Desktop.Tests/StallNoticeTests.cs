using Avalonia.Headless.XUnit;
using Darg.Core;
using Darg.Core.Agents;
using Darg.Desktop.ViewModels;
using Xunit;

namespace Darg.Desktop.Tests;

public class StallNoticeTests
{
    static readonly IFileStore Files = Darg.Core.Platform.Adapters.DiskFileStore.Instance;

    static readonly TimeSpan ShortFloor = TimeSpan.FromMinutes(1);

    [AvaloniaFact]
    public async Task A_held_turn_past_the_limit_notifies_once_naming_the_card_and_the_limit_and_keeps_running()
    {
        var before = StallLimits.Floor;
        StallLimits.Floor = ShortFloor;
        try
        {
            using var app = DargApp.Make();
            var silence = Path.Combine(app.Folder, "stall-silence");
            Files.WriteAllText(silence, "");
            var card = app.Card("slow work FAKE_QUIET " + silence, "To Do", "The work.");
            using var turns = app.HoldTurns();
            await app.Start();
            await app.Api("work-on", new { project = "proj", card = card.Id });
            var a = app.Agents.Agents.Single(x => x.CardId == card.Id);
            var clock = app.Clock;
            a.Clock = clock;
            await app.Until(() => a.Working && a.StateLine.StartsWith("thinking", StringComparison.Ordinal), "the agent to be holding after its first tool");
            await DargApp.Settle(1500);

            clock.Shift(ShortFloor - TimeSpan.FromSeconds(5));
            await DargApp.Settle(1500);
            Assert.DoesNotContain(app.Main.Notifications, n => n.AgentId == a.Id && n.What == NotificationEntry.Stalled);

            clock.Shift(TimeSpan.FromSeconds(10));
            await app.Until(() => app.Main.Notifications.Any(n => n.AgentId == a.Id && n.What == NotificationEntry.Stalled), "the stall notification");
            await DargApp.Settle(2500);
            var told = Assert.Single(app.Main.Notifications, n => n.AgentId == a.Id && n.What == NotificationEntry.Stalled);
            Assert.Contains(card.Id, told.Detail);
            Assert.Contains("too few work steps", told.Detail);
            Assert.Contains("the limit is the 1 min minimum", told.Detail);
            Assert.True(a.Working);

            Files.Delete(silence);
            turns.Release();
        }
        finally { StallLimits.Floor = before; }
    }

    [AvaloniaFact]
    public async Task A_pending_question_or_a_background_task_is_not_a_stall()
    {
        var before = StallLimits.Floor;
        StallLimits.Floor = ShortFloor;
        try
        {
            using var app = DargApp.Make();
            await app.Start();
            var job = Path.Combine(app.Folder, "stall-job");
            Files.WriteAllText(job, "");
            var asking = app.Agents.Start("FAKE_ASK pick", app.Repo, name: "asking");
            var waiting = app.Agents.Start("start the job FAKE_BACKGROUND " + job, app.Repo, name: "waits on a job");
            await app.Until(() => asking.State == AgentState.NeedsYou && waiting.State == AgentState.Idle && waiting.Background.Count == 1, "both to be waiting");
            var clock = app.Clock;
            asking.Clock = clock;
            waiting.Clock = clock;
            clock.Shift(TimeSpan.FromHours(2));
            await DargApp.Settle(2500);
            lock (Sandbox.Notifications)
            {
                Assert.DoesNotContain(Sandbox.Notifications, n => n.Title.Contains(NotificationEntry.Stalled, StringComparison.Ordinal));
            }
            Files.Delete(job);
        }
        finally { StallLimits.Floor = before; }
    }

    [Fact]
    public void The_limit_is_three_times_the_90th_percentile_per_kind_but_never_under_the_floor()
    {
        var lines = new List<string>();
        var start = new DateTime(2027, 1, 1, 9, 0, 0);
        foreach (var (id, kind, gap) in new[] { ("w", "work", TimeSpan.FromMinutes(6)), ("q", "qa", TimeSpan.FromSeconds(5)) })
        {
            var at = start;
            lines.Add($"{at:yyyy-MM-dd HH:mm:ss.fff} {id} +0.00 s turn 1 +0.00 s · message sent");
            lines.Add($"{at:yyyy-MM-dd HH:mm:ss.fff} {id} +0.00 s · agent {kind}");
            for (var i = 0; i < 31; i++)
            {
                at += gap;
                lines.Add($"{at:yyyy-MM-dd HH:mm:ss.fff} {id} +1.00 s turn 1 +1.00 s · first tool result");
            }
            at += TimeSpan.FromHours(3);
            lines.Add($"{at:yyyy-MM-dd HH:mm:ss.fff} {id} +1.00 s turn 1 +1.00 s · turn end (1.00 s, no tools)");
        }
        var measured = StallLimits.Gaps(lines);

        var work = StallLimits.Limit("work", measured);
        Assert.Equal(TimeSpan.FromMinutes(18), work.Limit);
        Assert.Equal(TimeSpan.FromMinutes(6), work.P90);
        Assert.Contains("work agents usually take 6 min between steps", work.Reason);
        Assert.Contains("the limit is 18 min", work.Reason);

        var qa = StallLimits.Limit("qa", measured);
        Assert.Equal(StallLimits.Floor, qa.Limit);
        Assert.Equal(TimeSpan.FromSeconds(5), qa.P90);

        var unknown = StallLimits.Limit("flow", measured);
        Assert.Equal(StallLimits.Floor, unknown.Limit);
        Assert.Null(unknown.P90);
        Assert.Contains("too few flow steps", unknown.Reason);
    }
}


