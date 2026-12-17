using System.Runtime.CompilerServices;
using Avalonia.Headless.XUnit;
using Darg.Core;

namespace Darg.Desktop.Tests;

public sealed class StallStackTests
{
    [MethodImpl(MethodImplOptions.NoInlining)]
    static void HeldOnTheUiThread() => Thread.Sleep(2600);

    [AvaloniaFact]
    public async Task A_held_UI_thread_is_logged_with_its_stack_and_the_machines_load()
    {
        Assert.NotNull(StallWatch.Shared.Sampler);
        var log = StallWatch.Shared.LogFile;
        Assert.NotNull(log);
        var started = DateTime.Now;
        await DargApp.Wait(() => (DateTime.Now - started).TotalMilliseconds > 500, "a few heartbeats first");

        var heldAt = DateTime.Now;
        HeldOnTheUiThread();
        Stall? stall = null;
        await DargApp.Wait(() => (stall = StallWatch.Shared.Recent.LastOrDefault(s => s.At > heldAt && s.Ms >= 2500)) is not null, "the stall to be logged");

        var late = $"late stack for the stall logged at {stall!.At:yyyy-MM-dd HH:mm:ss.fff}";
        string Text() { StallWatch.Shared.Flush(); return File.Exists(log) ? File.ReadAllText(log) : ""; }
        await DargApp.Wait(() => stall.Stacks.Count > 0 || Text().Contains(late), "a stack for it, in the stall or late after it");
        var text = Text();
        var entry = text[text.IndexOf(stall.Line(), StringComparison.Ordinal)..];
        Assert.Contains("HeldOnTheUiThread", stall.Stacks.Count > 0 ? stall.Detail() : entry);
        if (OperatingSystem.IsWindows()) Assert.Matches(@"machine at \d+\.\d s: commit \d+%", stall.Detail());
    }
}
