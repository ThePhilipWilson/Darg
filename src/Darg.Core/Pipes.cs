using System.Diagnostics;

namespace Darg.Core.Platform;

/// <summary>Reading and writing a child process's pipes on threads of their own (WOR-0331). On Windows a redirected
/// process pipe is opened for synchronous I/O, so an awaited <c>ReadLineAsync</c> or <c>ReadToEndAsync</c> on it is a
/// blocking read on a thread-pool thread, held until the child writes or ends. Each agent session held two for its
/// whole life, so from about 8 agents the pool (its minimum is the core count) was full and everything else Darg runs
/// off the UI thread queued: the API timed out, starting work took 30 s, every <c>UiIo.Within</c> became its full wait
/// (docs/agent-cost.md, How many at once). Every child Darg reads goes through here instead: a background thread per
/// pipe, reading synchronously, so a waiting read costs a thread that does nothing else and never the pool.</summary>
public static partial class Pipes
{
    /// <summary>A pipe thread's stack. Reading lines needs little, and many sessions mean many threads.</summary>
    const int StackSize = 256 * 1024;

    static long _running;

    /// <summary>Pipe threads running now, for the tests and perf.log.</summary>
    public static long Running => Interlocked.Read(ref _running);

    /// <summary>Raised (on the pipe's thread) with the pipe's name and what a pipe thread or a line's handler threw.</summary>
    public static event Action<string, Exception>? Failed;

    internal static void Fail(string name, Exception e)
    {
        Trace.WriteLine($"Pipe {name}: {e}");
        try { Failed?.Invoke(name, e); } catch (Exception swallowed) { System.Diagnostics.Trace.WriteLine($"Pipes: {swallowed.Message}"); }
    }

    /// <summary>Run <paramref name="body"/> on a background thread of its own named <paramref name="name"/>. What it
    /// throws is kept from ending the app (an unhandled exception on a thread of its own would, where on the pool it only
    /// faulted a task nobody read): it goes to <see cref="Failed"/> and the trace.</summary>
    public static Thread Start(string name, Action body)
    {
        var t = new Thread(() =>
        {
            Interlocked.Increment(ref _running);
            try { body(); }
            catch (Exception e) { Fail(name, e); }
            finally { Interlocked.Decrement(ref _running); }
        }, StackSize) { IsBackground = true, Name = name };
        t.Start();
        return t;
    }

    /// <summary>Everything <paramref name="reader"/> gives until it ends, read on a thread of its own: what
    /// <c>ReadToEndAsync</c> gave, without holding a pool thread. A read that fails faults the task, as it did.</summary>
    public static Task<string> ReadToEnd(TextReader reader, string name = "pipe")
    {
        var done = new TaskCompletionSource<string>(TaskCreationOptions.RunContinuationsAsynchronously);
        Start(name, () =>
        {
            try { done.SetResult(reader.ReadToEnd()); }
            catch (Exception e) { done.SetException(e); }
        });
        return done.Task;
    }

    /// <summary>The bytes of <paramref name="from"/> copied into <paramref name="to"/> until it ends, on a thread of its
    /// own: what <c>CopyToAsync</c> did, without holding a pool thread.</summary>
    public static Task CopyTo(Stream from, Stream to, string name = "pipe")
    {
        var done = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        Start(name, () =>
        {
            try { from.CopyTo(to); done.SetResult(); }
            catch (Exception e) { done.SetException(e); }
        });
        return done.Task;
    }

    /// <summary>Every byte <paramref name="from"/> gives until it ends, on a thread of its own, in a buffer the task owns (so no stream the
    /// caller must dispose is handed to a task that may outlive it, CA2025).</summary>
    public static Task<byte[]> ReadBytes(Stream from, string name = "pipe")
    {
        var done = new TaskCompletionSource<byte[]>(TaskCreationOptions.RunContinuationsAsynchronously);
        Start(name, () =>
        {
            try { using var buffer = new MemoryStream(); from.CopyTo(buffer); done.SetResult(buffer.ToArray()); }
            catch (Exception e) { done.SetException(e); }
        });
        return done.Task;
    }

    /// <summary>Each line <paramref name="reader"/> gives, handed to <paramref name="line"/> on a thread of its own, in
    /// order; the task ends when the pipe does (or a read fails: the child has gone). A line whose handler throws is
    /// passed (<see cref="Failed"/>) and reading goes on, so the child never blocks on a pipe nobody reads.</summary>
    public static Task ReadLines(TextReader reader, Action<string> line, string name = "pipe")
    {
        var done = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        Start(name, () =>
        {
            try
            {
                string? l;
                while ((l = reader.ReadLine()) is not null)
                    try { line(l); }
                    catch (Exception e) { Fail(name, e); }
            }
            catch (Exception e) when (e is IOException or ObjectDisposedException or InvalidOperationException) { }
            finally { done.SetResult(); }
        });
        return done.Task;
    }
}
