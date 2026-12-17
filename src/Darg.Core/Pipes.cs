using System.Diagnostics;

namespace Darg.Core.Platform;

public static partial class Pipes
{
    const int StackSize = 256 * 1024;

    static long _running;

    public static long Running => Interlocked.Read(ref _running);

    public static event Action<string, Exception>? Failed;

    internal static void Fail(string name, Exception e)
    {
        Trace.WriteLine($"Pipe {name}: {e}");
        try { Failed?.Invoke(name, e); } catch (Exception swallowed) { System.Diagnostics.Trace.WriteLine($"Pipes: {swallowed.Message}"); }
    }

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
