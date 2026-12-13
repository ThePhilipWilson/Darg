namespace Darg.Core.Platform;

/// <summary>Disk work the UI thread has to start but mustn't sit behind (WOR-0279). On 2026-12-04 the real instance's
/// stalls.log showed the UI thread held 95 s by free-space reads, 86 s by creating one folder, 29 s by writing a 3-line file and
/// 19 s by deleting a folder, all in single calls, because the drive was busy with something else. The work runs on the pool;
/// the caller waits up to <see cref="Wait"/> for it (so a fast disk behaves as if it ran inline, in the app and in tests)
/// and carries on when it doesn't land, the work finishing in the background. The work gets a thread of its own, never a
/// pool thread (WOR-0316): with the pool busy (other agents, a full test run) queued work could wait past <see cref="Wait"/>
/// before it even started, so a quick piece of work counted as slow and its exception never came out.</summary>
public static class UiIo
{
    /// <summary>How long the UI thread waits for one piece of disk work before going on without it.</summary>
    public static TimeSpan Wait { get; set; } = TimeSpan.FromMilliseconds(150);

    /// <summary>Run <paramref name="work"/> on the pool and wait up to <see cref="Wait"/>; true when it finished. Its exception
    /// (finished within the wait) comes out as it would have inline.</summary>
    public static bool Within(Action work)
    {
        var task = Start(work);
        try { return task.Wait(Wait); }
        catch (AggregateException e) { throw e.InnerExceptions[0]; }
    }

    /// <summary>The value of <paramref name="work"/> if it comes within <see cref="Wait"/>, else <paramref name="fallback"/>;
    /// its exception comes out as it would have inline.</summary>
    public static T Within<T>(Func<T> work, T fallback)
    {
        var task = Start(work);
        try { return task.Wait(Wait) ? task.Result : fallback; }
        catch (AggregateException e) { throw e.InnerExceptions[0]; }
    }

    // LongRunning: a dedicated thread, started at once whatever the pool is doing. The callers are few and rare (a folder
    // delete, a free-space read), so a thread each costs nothing that matters.
    static Task Start(Action work) =>
        Task.Factory.StartNew(work, CancellationToken.None, TaskCreationOptions.LongRunning, TaskScheduler.Default);

    static Task<T> Start<T>(Func<T> work) =>
        Task.Factory.StartNew(work, CancellationToken.None, TaskCreationOptions.LongRunning, TaskScheduler.Default);
}
