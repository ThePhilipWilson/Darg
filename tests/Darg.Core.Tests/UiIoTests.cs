using Darg.Core.Platform.Adapters;
using Darg.Core;

namespace Darg.Core.Tests;

/// <summary>WOR-0279: disk work the UI thread starts doesn't hold it when the drive is slow. Run alone (WOR-0316): one
/// test fills the thread pool, which would starve the timing tests of other classes running beside it.</summary>
[Collection(Alone)]
public sealed class UiIoTests : IDisposable
{
    public const string Alone = "UiIoTests alone";

    readonly string _root = Directory.CreateTempSubdirectory("wb-uiio-").FullName;
    readonly TimeSpan _wait = UiIo.Wait;
    public void Dispose() { UiIo.Wait = _wait; try { Directory.Delete(_root, true); } catch (IOException) { } }

    [Fact]
    public void Work_that_is_quick_has_finished_when_the_call_returns()
    {
        var done = false;
        Assert.True(UiIo.Within(() => done = true));
        Assert.True(done);
        Assert.Equal(7, UiIo.Within(() => 7, -1));
    }

    [Fact]
    public void Work_that_is_slow_is_left_to_finish_in_the_background()
    {
        UiIo.Wait = TimeSpan.FromMilliseconds(30);
        using var release = new ManualResetEventSlim();
        var finished = false;
        var watch = System.Diagnostics.Stopwatch.StartNew();
        Assert.False(UiIo.Within(() => { release.Wait(); finished = true; }));
        Assert.True(watch.ElapsedMilliseconds < 2000);
        Assert.Equal(-1, UiIo.Within(() => { release.Wait(); return 5; }, -1));
        release.Set();
        SpinWait.SpinUntil(() => finished, 5000);
        Assert.True(finished);
    }

    [Fact]
    public void An_error_inside_the_wait_comes_out_as_it_would_inline()
    {
        Assert.Throws<IOException>(() => UiIo.Within(() => throw new IOException("busy")));
    }

    [Fact] // WOR-0316: queued on the pool, the work waited for a free pool thread, past the wait under a full test run
    public void The_work_runs_on_a_thread_of_its_own_not_the_pool()
    {
        bool? onPool = null;
        Assert.True(UiIo.Within(() => onPool = Thread.CurrentThread.IsThreadPoolThread));
        Assert.False(onPool);
        Assert.False(UiIo.Within(() => Thread.CurrentThread.IsThreadPoolThread, true));
    }

    [Fact] // WOR-0316: an error (and a quick answer) still comes out with every pool thread held
    public void An_error_inside_the_wait_comes_out_with_the_pool_full()
    {
        // Never disposed: the items queued behind the running ones reach the gate after the test has returned, and a
        // disposed ManualResetEventSlim threw on a bare pool thread there, which crashed the whole test run.
        var gate = new TaskCompletionSource();
        ThreadPool.GetMinThreads(out var workers, out _);
        try
        {
            // More blocked items than threads: whatever isn't running yet sits ahead of anything queued after it
            for (var i = 0; i < workers + 16; i++)
                ThreadPool.UnsafeQueueUserWorkItem(_ => gate.Task.Wait(), null);
            Assert.Throws<IOException>(() => UiIo.Within(() => throw new IOException("busy")));
            Assert.Equal(7, UiIo.Within(() => 7, -1));
        }
        finally { gate.SetResult(); }
    }

    [Fact]
    public void Shown_boards_saved_later_read_back_at_once_and_reach_the_file()
    {
        Assert.Empty(ShownBoards.Load(DiskFileStore.Instance, "p", _root));
        ShownBoards.SaveLater(DiskFileStore.Instance, "p", ["Art", "Notes"], _root);
        Assert.Equal(["Art", "Notes"], ShownBoards.Load(DiskFileStore.Instance, "p", _root)); // from memory, whether or not written yet
        ShownBoards.SaveLater(DiskFileStore.Instance, "p", [], _root);
        Assert.Empty(ShownBoards.Load(DiskFileStore.Instance, "p", _root));
        ShownBoards.SaveLater(DiskFileStore.Instance, "p", ["Last"], _root);
        ShownBoards.Flush();
        Assert.Equal(["Last"], File.ReadAllLines(ShownBoards.FileFor("p", _root)));
        Assert.Equal(["Last"], ShownBoards.Load(DiskFileStore.Instance, "p", _root));
    }

    [Fact]
    public void An_agents_folder_path_is_known_before_the_folder_is_made()
    {
        var path = ArtifactStore.AgentPath("p", "abc", _root);
        Assert.False(Directory.Exists(path));
        Assert.Equal(path, ArtifactStore.AgentFolder("p", "abc", _root, DiskFileStore.Instance));
        Assert.True(Directory.Exists(path));
    }
}

[CollectionDefinition(UiIoTests.Alone, DisableParallelization = true)]
public sealed class UiIoAlone;
