using System;
using System.Linq;
using System.Text;
using System.Threading;
using Microsoft.Diagnostics.Runtime;

namespace Darg.Desktop;

public static class UiStacks
{
    static int _uiThread;

    public static void Start(Darg.Core.Platform.IEnvironment env, Darg.Core.Platform.IMachineReadings readings)
    {
        if (env.Variable("DARG_STACKS") == "0") return;
        _uiThread = Environment.CurrentManagedThreadId;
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
        new Thread(() =>
        {
            Thread.Sleep(TimeSpan.FromSeconds(20));
            try { Take(_uiThread, env.ProcessId); } catch (Exception swallowed) { System.Diagnostics.Trace.WriteLine($"UiStacks: {swallowed.Message}"); }
            try { readings.Load(); } catch (Exception swallowed) { System.Diagnostics.Trace.WriteLine($"UiStacks: {swallowed.Message}"); }
        }) { IsBackground = true, Name = "Darg stall watchdog warm-up", Priority = ThreadPriority.BelowNormal }.Start();
    }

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
