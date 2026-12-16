using Avalonia;
using Avalonia.Controls.ApplicationLifetimes;
using Avalonia.Markup.Xaml;

namespace Darg.Desktop;

public partial class App : Application, System.IDisposable
{
    System.Threading.ITimer? _perfTimer;

    public void Dispose()
    {
        _perfTimer?.Dispose();
        _perfTimer = null;
    }
    readonly DesktopSeams _seams;

    /// <summary>The root: the outside systems the window and everything under it are built on.</summary>
    public App(DesktopSeams seams) => _seams = seams;

    /// <summary>Only for what makes an App without saying how (Avalonia's loader); Program builds the real one.</summary>
    public App() : this(Real()) { }

    /// <summary>The real outside systems, made once (a composition root, as Program is), with this process's environment and this machine's readings (WOR-0498).</summary>
    public static DesktopSeams Real() => new(new Darg.Core.Platform.Adapters.SystemShellOpen(), new Darg.Core.Platform.Adapters.SystemProcessStarter(), new Adapters.WindowsToasts(), new Adapters.AvaloniaUiThread(),
        Darg.Core.Platform.Adapters.DiskFileStore.Instance, new Adapters.WindowsMicrophone(), new Darg.Core.Platform.Adapters.SystemEnvironment(), new Darg.Core.Platform.Adapters.SystemMachineReadings(), Darg.Core.Git.Adapters.HubClis.Real);

    public override void Initialize()
    {
        AvaloniaXamlLoader.Load(this);
        // settings.json and the rest into the instance's synced/ first (PER-0001), so the theme read next is the one kept
        try { Darg.Core.Sync.SyncedFolder.MigrateEarly(_seams.InstanceFolder); } catch (System.Exception e) when (e is System.IO.IOException or System.UnauthorizedAccessException) { }
        // the theme picked in Settings, before any view asks for a colour
        ThemeManager.ApplySaved(_seams.InstanceFolder);
    }

    public override void OnFrameworkInitializationCompleted()
    {
        // A bug in one view must not take the whole app (and every agent and console) down: log it to
        // crash.log in the instance folder and carry on.
        new Adapters.AvaloniaUiThread().OnUnhandledException(e =>
        {
            try
            {
                var log = System.IO.Path.Combine(_seams.InstanceFolder, "crash.log");
                System.IO.File.AppendAllText(log, $"--- {System.DateTime.Now:yyyy-MM-dd HH:mm:ss}\n{e}\n\n");
            }
            catch (Exception swallowed) when (swallowed is System.ArgumentException or System.NotSupportedException or System.IO.IOException or System.UnauthorizedAccessException) { }
            return true;
        });
        // a heartbeat on the UI thread: any gap over 200 ms (a freeze) goes to stalls.log with what ran in it (WOR-0076).
        // Only when nothing set it first: the integration tests' Sandbox points it (and perf.log) into its run folder before
        // the app starts, so a test run never writes into the real instance's logs (WOR-0341)
        try { Darg.Core.Platform.StallWatch.Shared.LogFile ??= System.IO.Path.Combine(_seams.InstanceFolder, "stalls.log"); }
        catch (Exception swallowed) when (swallowed is System.ArgumentException or System.NotSupportedException or System.IO.IOException or System.UnauthorizedAccessException) { }
        // DARG_STALL_MS: a lower threshold, to look at smaller hitches
        if (int.TryParse(_seams.Environment.Variable("DARG_STALL_MS"), out var ms) && ms > 0)
            Darg.Core.Platform.StallWatch.Shared.Threshold = System.TimeSpan.FromMilliseconds(ms);
        // a stall held past a second says how loaded the machine was (commit, page reads, each disk's queue), so one with no stack still says whether memory or the drive held it (WOR-0301)
        Darg.Core.Platform.StallWatch.Shared.Machine = _seams.Readings.Load;
        new Avalonia.Threading.DispatcherTimer(Darg.Core.Platform.StallWatch.Shared.Interval, Avalonia.Threading.DispatcherPriority.Input,
            (_, _) => Darg.Core.Platform.StallWatch.Shared.Beat()).Start();
        // held over a second: the UI thread's stack goes under the stall in stalls.log; and once a minute, what the
        // app was busy with (CPU, memory, GC, sections, file watchers, API calls) goes to perf.log (WOR-0161)
        UiStacks.Start(_seams.Environment, _seams.Readings);
        try { Darg.Core.Platform.PerfLog.Shared.LogFile ??= System.IO.Path.Combine(_seams.InstanceFolder, "perf.log"); }
        catch (Exception swallowed) when (swallowed is System.ArgumentException or System.NotSupportedException or System.IO.IOException or System.UnauthorizedAccessException) { }
        var perfEvery = int.TryParse(_seams.Environment.Variable("DARG_PERF_SECONDS"), out var ps) && ps > 0 ? ps : 60;
        Darg.Core.Platform.PerfLog.Shared.Tick();
        _perfTimer?.Dispose();
        _perfTimer = System.TimeProvider.System.CreateTimer(_ => Darg.Core.Platform.PerfLog.Shared.Tick(), null,
            System.TimeSpan.FromSeconds(perfEvery), System.TimeSpan.FromSeconds(perfEvery));
        if (ApplicationLifetime is IClassicDesktopStyleApplicationLifetime desktop)
        {
            desktop.MainWindow = new MainWindow(_seams);
            desktop.Exit += (_, _) => Dispose();
        }


        base.OnFrameworkInitializationCompleted();
    }
}
