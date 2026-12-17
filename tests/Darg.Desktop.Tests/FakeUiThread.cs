using Darg.Desktop;

namespace Darg.Desktop.Tests;

public sealed class FakeUiThread : IUiThread
{
    readonly int _uiThread = Environment.CurrentManagedThreadId;
    readonly object _lock = new();
    readonly List<(UiPriority Priority, long Seq, Action Run)> _queue = [];
    long _seq;

    public int Pending { get { lock (_lock) return _queue.Count; } }

    public bool CheckAccess() => Environment.CurrentManagedThreadId == _uiThread;

    public void Post(Action action, UiPriority priority = UiPriority.Normal)
    {
        lock (_lock) _queue.Add((priority, _seq++, action));
    }

    public void RunPending()
    {
        while (true)
        {
            Action run;
            lock (_lock)
            {
                if (_queue.Count == 0) return;
                var next = _queue.OrderBy(q => q.Priority).ThenBy(q => q.Seq).First();
                _queue.Remove(next);
                run = next.Run;
            }
            run();
        }
    }

    public T Invoke<T>(Func<T> func)
    {
        if (CheckAccess()) return func();
        return InvokeAsync(func).GetAwaiter().GetResult();
    }

    public Task InvokeAsync(Action action) => InvokeAsync((Func<object?>)(() => { action(); return null; }));

    public Task<T> InvokeAsync<T>(Func<T> func)
    {
        var done = new TaskCompletionSource<T>(TaskCreationOptions.RunContinuationsAsynchronously);
        Post(() =>
        {
            try { done.SetResult(func()); }
            catch (Exception e) { done.SetException(e); }
        });
        return done.Task;
    }

    public Task InvokeAsync(Func<Task> func) => InvokeAsync<Task>(func).Unwrap();

    public Task<T> InvokeAsync<T>(Func<Task<T>> func) => InvokeAsync<Task<T>>(func).Unwrap();
}