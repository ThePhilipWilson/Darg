using Avalonia.Headless.XUnit;

namespace Darg.Desktop.Tests;

/// <summary>WOR-0387: a wait that runs out while a fake claude Darg has started hasn't yet logged its start goes on (up to
/// <see cref="DargApp.FakeStartSeconds"/>), since on a paging machine python took over 30 s to start and failed
/// QueueSweepTests and AgentCapTests with Darg's part done; a wait on anything else still fails at its own limit.</summary>
public class FakeStartWaitTests
{
    [AvaloniaFact]
    public async Task A_wait_goes_on_while_a_started_fake_claude_is_still_coming_up_and_no_longer()
    {
        using var app = DargApp.Make();
        var card = app.Card("a slow start", "To Do");
        await app.Start();

        // nothing started: a wait that never holds fails at its own limit
        var clock = System.Diagnostics.Stopwatch.StartNew();
        await Assert.ThrowsAsync<TimeoutException>(() => app.Until(() => false, "nothing", 2));
        Assert.True(clock.Elapsed < TimeSpan.FromSeconds(10), $"took {clock.Elapsed}");

        Environment.SetEnvironmentVariable("FAKE_START_SECONDS", "8");
        try
        {
            await app.Api("work-on", new { project = "proj", card = card.Id });
            // 3 s is past by the time the fake logs its start: the wait carries on while it comes up
            await app.Until(() => app.Prompts().Any(p => p.Contains(card.Id)), "the slow fake to be sent its card", 3);
        }
        finally { Environment.SetEnvironmentVariable("FAKE_START_SECONDS", null); }

        // once it has started, a wait that never holds fails at its own limit again
        clock.Restart();
        await Assert.ThrowsAsync<TimeoutException>(() => app.Until(() => false, "nothing again", 2));
        Assert.True(clock.Elapsed < TimeSpan.FromSeconds(10), $"took {clock.Elapsed}");
    }
}
