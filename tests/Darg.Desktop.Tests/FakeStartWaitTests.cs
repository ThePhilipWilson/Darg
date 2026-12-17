using Avalonia.Headless.XUnit;

namespace Darg.Desktop.Tests;

public class FakeStartWaitTests
{
    [AvaloniaFact]
    public async Task A_wait_goes_on_while_a_started_fake_claude_is_still_coming_up_and_no_longer()
    {
        using var app = DargApp.Make();
        var card = app.Card("a slow start", "To Do");
        await app.Start();

        var clock = System.Diagnostics.Stopwatch.StartNew();
        await Assert.ThrowsAsync<TimeoutException>(() => app.Until(() => false, "nothing", 2));
        Assert.True(clock.Elapsed < TimeSpan.FromSeconds(10), $"took {clock.Elapsed}");

        Environment.SetEnvironmentVariable("FAKE_START_SECONDS", "8");
        try
        {
            await app.Api("work-on", new { project = "proj", card = card.Id });
            await app.Until(() => app.Prompts().Any(p => p.Contains(card.Id)), "the slow fake to be sent its card", 3);
        }
        finally { Environment.SetEnvironmentVariable("FAKE_START_SECONDS", null); }

        clock.Restart();
        await Assert.ThrowsAsync<TimeoutException>(() => app.Until(() => false, "nothing again", 2));
        Assert.True(clock.Elapsed < TimeSpan.FromSeconds(10), $"took {clock.Elapsed}");
    }
}
