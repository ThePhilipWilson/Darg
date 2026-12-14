namespace Darg.Desktop;

/// <summary>How urgently a posted piece of work runs (WOR-0493): after what is already queued at Normal, or after
/// layout and input have had their turn at Background.</summary>
public enum UiPriority { Normal, Background }

/// <summary>The UI thread as a view model sees it (WOR-0493, seam 4a): post work to it, run work on it and wait for the
/// result, ask whether this is it. The real one is <c>AvaloniaUiThread</c> under Ui/Adapters; tests use a fake that
/// runs what was posted when they say so, so a view model needs no window, no Skia and no dispatcher loop.</summary>
public interface IUiThread
{
    /// <summary>True when the caller is already on the UI thread.</summary>
    bool CheckAccess();

    /// <summary>Queue the work to run on the UI thread, in the order posted within its priority; never runs it inline.</summary>
    void Post(Action action, UiPriority priority = UiPriority.Normal);

    /// <summary>Run the work on the UI thread; the task ends when it has.</summary>
    Task InvokeAsync(Action action);

    /// <summary>Run the work on the UI thread and give back what it returned.</summary>
    Task<T> InvokeAsync<T>(Func<T> func);

    /// <summary>Run the work on the UI thread; the task ends when the work's own task has.</summary>
    Task InvokeAsync(Func<Task> func);

    /// <summary>Run the work on the UI thread; the task gives back what the work's own task returned.</summary>
    Task<T> InvokeAsync<T>(Func<Task<T>> func);
}
