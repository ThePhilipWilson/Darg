using Darg.Core;

namespace Darg.Core.Tests;

/// <summary>WOR-0406: a burst writer's Flush (closing: running-agents.json, usage.json) writes at once with every pool thread
/// held, and never alongside the writer's own loop. Run with UiIoTests, alone: filling the pool would starve the timing tests
/// of other classes running beside it.</summary>
[Collection(UiIoTests.Alone)]
public sealed class BurstWriterPoolTests : IDisposable
{
    readonly string _root = Directory.CreateTempSubdirectory("wb-burst-").FullName;
    public void Dispose() { try { Directory.Delete(_root, true); } catch (IOException) { } }

    /// <summary>Holds every pool thread, with more items queued behind them, until disposed. The gate is never disposed:
    /// queued items reach it after the test returns (see UiIoTests).</summary>
    sealed class FullPool : IDisposable
    {
        readonly TaskCompletionSource _gate = new();
        public FullPool()
        {
            ThreadPool.GetMinThreads(out var workers, out _);
            for (var i = 0; i < workers + 16; i++)
                ThreadPool.UnsafeQueueUserWorkItem(_ => _gate.Task.Wait(), null);
        }
        public void Dispose() => _gate.TrySetResult();
    }

    [Fact]
    public void Flush_writes_the_file_at_once_with_the_pool_full()
    {
        var file = Path.Combine(_root, "state.json");
        var text = "";
        var writer = new BurstWriter(() => File.WriteAllText(file, text), TimeSpan.FromHours(1));
        using (new FullPool())
        {
            text = "first";
            writer.Ask();
            var watch = System.Diagnostics.Stopwatch.StartNew();
            writer.Flush();
            Assert.True(watch.ElapsedMilliseconds < 2000, $"Flush took {watch.ElapsedMilliseconds} ms");
            Assert.Equal("first", File.ReadAllText(file));
            Assert.Equal(1, writer.Writes);

            text = "second";
            writer.Ask();
            writer.Flush();
            Assert.Equal("second", File.ReadAllText(file));
            Assert.Equal(2, writer.Writes);
        }
    }

    [Fact]
    public void Flush_and_the_loop_never_write_at_the_same_time_with_the_pool_full()
    {
        var inside = 0;
        var most = 0;
        int byLoop = 0, byFlush = 0;
        var flushing = new ThreadLocal<bool>();
        var writer = new BurstWriter(() =>
        {
            var now = Interlocked.Increment(ref inside);
            InterlockedMax(ref most, now);
            if (flushing.Value) Interlocked.Increment(ref byFlush); else Interlocked.Increment(ref byLoop);
            Thread.Sleep(3); // long enough for a second writer to overlap if it could
            Interlocked.Decrement(ref inside);
        }, TimeSpan.FromMilliseconds(1));

        using (new FullPool())
        {
            // Threads of their own (the pool is held), for a while: some only ask, so the loop writes, and some ask and
            // flush, so Flush writes on the caller while the loop may be writing too
            var until = Environment.TickCount64 + 1500;
            var threads = Enumerable.Range(0, 8).Select(n => new Thread(() =>
            {
                while (Environment.TickCount64 < until)
                {
                    writer.Ask();
                    if (n % 2 == 0)
                    {
                        flushing.Value = true;
                        writer.Flush(TimeSpan.FromSeconds(30));
                        flushing.Value = false;
                    }
                    Thread.Sleep(1);
                }
            }) { IsBackground = true }).ToList();
            threads.ForEach(t => t.Start());
            foreach (var t in threads) Assert.True(t.Join(TimeSpan.FromSeconds(60)), "an asking thread never finished");
            writer.Flush(TimeSpan.FromSeconds(30));
        }

        // Both kinds of write ran, so the race was really there to lose
        Assert.True(byLoop > 0, "the loop never wrote");
        Assert.True(byFlush > 0, "no Flush wrote");
        Assert.Equal(1, most);
    }

    static void InterlockedMax(ref int target, int value)
    {
        int seen;
        while (value > (seen = Volatile.Read(ref target)) && Interlocked.CompareExchange(ref target, value, seen) != seen) { }
    }
}
