namespace Darg.Desktop.ViewModels;

public interface IUiTimers
{
    IUiTimer Create(TimeSpan interval, Action tick, bool render = false, UiPriority? priority = null);
}

public interface IUiTimer
{
    TimeSpan Interval { get; set; }
    bool IsEnabled { get; }
    void Start();
    void Stop();
}

public static class UiTimers
{
    public static IUiTimers Real { get; } = new Adapters.DispatcherUiTimers();

    public static IDisposable Once(this IUiTimers timers, TimeSpan after, Action action)
    {
        IUiTimer? t = null;
        t = timers.Create(after, () => { t!.Stop(); action(); });
        t.Start();
        return new Cancel(t);
    }

    sealed class Cancel(IUiTimer timer) : IDisposable
    {
        public void Dispose() => timer.Stop();
    }
}
