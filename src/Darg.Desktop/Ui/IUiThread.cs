namespace Darg.Desktop;

public enum UiPriority { Loaded, Normal, Input, Background }

public interface IUiThread
{
    bool CheckAccess();

    void Post(Action action, UiPriority priority = UiPriority.Normal);

    T Invoke<T>(Func<T> func);

    Task InvokeAsync(Action action);

    Task<T> InvokeAsync<T>(Func<T> func);

    Task InvokeAsync(Func<Task> func);

    Task<T> InvokeAsync<T>(Func<Task<T>> func);
}

public static class UiThreads
{
    public static IUiThread Real { get; } = new Adapters.AvaloniaUiThread();
}
