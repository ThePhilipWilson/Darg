namespace Darg.Core.Platform;

public static class UiIo
{
    public static TimeSpan Wait { get; set; } = TimeSpan.FromMilliseconds(150);

    public static bool Within(Action work)
    {
        var task = Start(work);
        try { return task.Wait(Wait); }
        catch (AggregateException e) { throw e.InnerExceptions[0]; }
    }

    public static T Within<T>(Func<T> work, T fallback)
    {
        var task = Start(work);
        try { return task.Wait(Wait) ? task.Result : fallback; }
        catch (AggregateException e) { throw e.InnerExceptions[0]; }
    }

    static Task Start(Action work) =>
        Task.Factory.StartNew(work, CancellationToken.None, TaskCreationOptions.LongRunning, TaskScheduler.Default);

    static Task<T> Start<T>(Func<T> work) =>
        Task.Factory.StartNew(work, CancellationToken.None, TaskCreationOptions.LongRunning, TaskScheduler.Default);
}
