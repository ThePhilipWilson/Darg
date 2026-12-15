using System;
using System.Linq;
using System.Text;
using System.Threading;
using Microsoft.Diagnostics.Runtime;

namespace Darg.Desktop;

/// <summary>Takes the UI thread's managed stack from another thread (WOR-0161), for <see cref="Darg.Core.Platform.StallWatch"/>
/// to log while the UI thread is held: ClrMD snapshots this process (PssCaptureSnapshot on Windows, a cheap
/// copy-on-write clone) and walks the UI thread in the snapshot, so the app itself is never suspended. It only runs
/// once the UI thread has been held a second, so its cost (tens of ms, on the watchdog thread) is never paid in
/// normal use. A watchdog thread calls <see cref="Darg.Core.Platform.StallWatch.Watch"/> every 250 ms.</summary>
public static class UiStacks
{
    static int _uiThread;

    /// <summary>Called on the UI thread: remembers which thread that is and starts the watchdog. DARG_STACKS=0 leaves it off.</summary>
    public static void Start(Darg.Core.Platform.IEnvironment env, Darg.Core.Platform.IMachineReadings readings)
    {
        if (env.Variable("DARG_STACKS") == "0") return;
        _uiThread = Environment.CurrentManagedThreadId;
        // DARG_STACK_MS: take the first stack sooner than a second, to catch the stalls of 300 to 900 ms that add up
        if (int.TryParse(env.Variable("DARG_STACK_MS"), out var after) && after >= 100)
            Darg.Core.Platform.StallWatch.Shared.SampleAfter = TimeSpan.FromMilliseconds(after);
        Darg.Core.Platform.StallWatch.Shared.Sampler = () => Take(_uiThread, env.ProcessId);
        Darg.Core.Platform.StallWatch.Shared.WatchEvery = TimeSpan.FromMilliseconds(250);
        new Thread(() =>
        {
            while (true)
            {
                Thread.Sleep(Darg.Core.Platform.StallWatch.Shared.WatchEvery);
                Darg.Core.Platform.StallWatch.Shared.Watch();
            }
        }) { IsBackground = true, Name = "Darg stall watchdog", Priority = ThreadPriority.AboveNormal }.Start();
        // the first snapshot in a process loads ClrMD and the DAC: about 200 ms on a quiet machine, 5.5 s measured with
        // the drive busy with agents' builds, by when a stall had often ended and its stack was lost (WOR-0301). So
        // take one, of nothing in particular, once start-up is over, on a thread of its own so the watchdog never waits on it.
        new Thread(() =>
        {
            Thread.Sleep(TimeSpan.FromSeconds(20));
            try { Take(_uiThread, env.ProcessId); } catch (Exception swallowed) { System.Diagnostics.Trace.WriteLine($"UiStacks: {swallowed.Message}"); }
            // and the machine reading's PDH counters: 650 to 700 ms cold, about 120 ms warm (WOR-0301, QA)
            try { readings.Load(); } catch (Exception swallowed) { System.Diagnostics.Trace.WriteLine($"UiStacks: {swallowed.Message}"); }
        }) { IsBackground = true, Name = "Darg stall watchdog warm-up", Priority = ThreadPriority.BelowNormal }.Start();
    }

    /// <summary>A thread's stack (the UI thread's, for the watchdog), innermost frame first, up to 40 frames; framework frames kept, since a stall
    /// in layout or in a wait is only told apart by them.</summary>
    public static string? Take(int managedThreadId, int processId)
    {
        using var target = DataTarget.CreateSnapshotAndAttach(processId);
        var runtime = target.ClrVersions.FirstOrDefault()?.CreateRuntime();
        if (runtime is null) return "(no .NET runtime found in the snapshot)";
        using (runtime)
        {
            var thread = runtime.Threads.FirstOrDefault(t => t.ManagedThreadId == managedThreadId);
            if (thread is null) return $"(thread {managedThreadId} wasn't in the snapshot)";
            var sb = new StringBuilder();
            var n = 0;
            foreach (var f in thread.EnumerateStackTrace())
            {
                var name = f.Method?.Signature ?? (f.FrameName is { Length: > 0 } fn ? $"[{fn}]" : null);
                if (name is null) continue;
                sb.Append(name).Append('\n');
                if (++n == 40) { sb.Append("…\n"); break; }
            }
            return n == 0 ? "(no managed frames: the UI thread was in native code with none above it)" : sb.ToString();
        }
    }
}
