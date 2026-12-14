namespace Darg.Desktop.ViewModels;

/// <summary>Makes the repeating timers the UI features run on the UI thread (WOR-0491). A feature takes this instead of
/// reaching for a dispatcher timer, so a test advances it with <c>FakeUiTimers</c> rather than waiting.</summary>
public interface IUiTimers
{
    /// <summary>A timer that calls <paramref name="tick"/> on the UI thread every <paramref name="interval"/> once started.
    /// It is made stopped. <paramref name="render"/>: at the priority animation frames run at, else in the background.</summary>
    IUiTimer Create(TimeSpan interval, Action tick, bool render = false);
}

/// <summary>One repeating UI-thread timer.</summary>
public interface IUiTimer
{
    TimeSpan Interval { get; set; }
    bool IsEnabled { get; }
    void Start();
    void Stop();
}

/// <summary>The real timers every feature uses unless a test hands it a fake.</summary>
public static class UiTimers
{
    public static IUiTimers Real { get; } = new Adapters.DispatcherUiTimers();
}
