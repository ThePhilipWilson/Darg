using System.Runtime.CompilerServices;
using Avalonia.Headless.XUnit;
using Darg.Core;

namespace Darg.Desktop.Tests;

/// <summary>WOR-0301: the real watchdog (UiStacks, started by App) on a stall of the UI thread: the stall carries the
/// stack that names what held it, or a late stack after it in stalls.log, and the machine's load read at the first look.</summary>
public sealed class StallStackTests
{
    [MethodImpl(MethodImplOptions.NoInlining)]
    static void HeldOnTheUiThread() => Thread.Sleep(2600);

    [AvaloniaFact]
    public async Task A_held_UI_thread_is_logged_with_its_stack_and_the_machines_load()
    {
        Assert.NotNull(StallWatch.Shared.Sampler); // App started the watchdog
        var log = StallWatch.Shared.LogFile;
        Assert.NotNull(log);
        var started = DateTime.Now;
        await DargApp.Wait(() => (DateTime.Now - started).TotalMilliseconds > 500, "a few heartbeats first");

        var heldAt = DateTime.Now;
        HeldOnTheUiThread();
        Stall? stall = null;
        await DargApp.Wait(() => (stall = StallWatch.Shared.Recent.LastOrDefault(s => s.At > heldAt && s.Ms >= 2500)) is not null, "the stall to be logged");

        // its own stack, or, when the snapshot came back after the stall ended, a late stack naming it under it
        var late = $"late stack for the stall logged at {stall!.At:yyyy-MM-dd HH:mm:ss.fff}";
        string Text() { StallWatch.Shared.Flush(); return File.Exists(log) ? File.ReadAllText(log) : ""; }
        await DargApp.Wait(() => stall.Stacks.Count > 0 || Text().Contains(late), "a stack for it, in the stall or late after it");
        var text = Text();
        var entry = text[text.IndexOf(stall.Line(), StringComparison.Ordinal)..];
        Assert.Contains("HeldOnTheUiThread", stall.Stacks.Count > 0 ? stall.Detail() : entry);
        if (OperatingSystem.IsWindows()) Assert.Matches(@"machine at \d+\.\d s: commit \d+%", stall.Detail());
    }
}
