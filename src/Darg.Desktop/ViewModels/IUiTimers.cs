namespace Darg.Desktop.ViewModels;

public interface IUiTimers
{
    IUiTimer Create(TimeSpan interval, Action tick, bool render = false);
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
}
