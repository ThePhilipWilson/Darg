using Avalonia.Threading;

namespace Darg.Desktop.Adapters;

/// <summary>The one place the UI dispatcher is reached (WOR-0493): <see cref="IUiThread"/> over Avalonia's
/// <c>Dispatcher.UIThread</c>. Built by the composition root (the window); nothing else makes one.</summary>
public sealed class AvaloniaUiThread : IUiThread
{
    public bool CheckAccess() => Dispatcher.UIThread.CheckAccess();

    public void Post(Action action, UiPriority priority = UiPriority.Normal) =>
        Dispatcher.UIThread.Post(action, priority switch { UiPriority.Background => DispatcherPriority.Background, UiPriority.Input => DispatcherPriority.Input, UiPriority.Loaded => DispatcherPriority.Loaded, _ => DispatcherPriority.Default });

    public T Invoke<T>(Func<T> func) => Dispatcher.UIThread.CheckAccess() ? func() : Dispatcher.UIThread.Invoke(func);

    public Task InvokeAsync(Action action) => Dispatcher.UIThread.InvokeAsync(action).GetTask();

    public Task<T> InvokeAsync<T>(Func<T> func) => Dispatcher.UIThread.InvokeAsync(func).GetTask();

    public Task InvokeAsync(Func<Task> func) => Dispatcher.UIThread.InvokeAsync(func);

    public Task<T> InvokeAsync<T>(Func<Task<T>> func) => Dispatcher.UIThread.InvokeAsync(func);

    /// <summary>A bug in one view must not take the app down: the handler gets each exception thrown on the UI thread and
    /// says whether it dealt with it (the app logs it to crash.log and carries on). Only the app's startup sets it.</summary>
    public void OnUnhandledException(Func<Exception, bool> handled) =>
        Dispatcher.UIThread.UnhandledException += (_, e) => { if (handled(e.Exception)) e.Handled = true; };
}
