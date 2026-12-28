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

    public App(DesktopSeams seams) => _seams = seams;

    public App() : this(Real()) { }

    public static DesktopSeams Real() => new(new Darg.Core.Platform.Adapters.SystemShellOpen(), new Darg.Core.Platform.Adapters.SystemProcessStarter(), new Adapters.WindowsToasts(), new Adapters.AvaloniaUiThread(),
        Darg.Core.Platform.Adapters.DiskFileStore.Instance, new Adapters.WindowsMicrophone(), new Darg.Core.Platform.Adapters.SystemEnvironment(), new Darg.Core.Platform.Adapters.SystemMachineReadings(), Darg.Core.Git.Adapters.HubClis.Real);

    public override void Initialize()
    {
        AvaloniaXamlLoader.Load(this);
        try { Darg.Core.Sync.SyncedFolder.MigrateEarly(_seams.Files, _seams.InstanceFolder); } catch (System.Exception e) when (e is System.IO.IOException or System.UnauthorizedAccessException) { }
        ThemeManager.ApplySaved(_seams.InstanceFolder, _seams.Files);
    }

    public override void OnFrameworkInitializationCompleted()
    {
        new Adapters.AvaloniaUiThread().OnUnhandledException(e =>
        {
            try
            {
                var log = System.IO.Path.Combine(_seams.InstanceFolder, "crash.log");
                _seams.Files.AppendAllText(log, $"--- {_seams.Clock.GetLocalNow():yyyy-MM-dd HH:mm:ss}\n{e}\n\n");
            }
            catch (Exception swallowed) when (swallowed is System.ArgumentException or System.NotSupportedException or System.IO.IOException or System.UnauthorizedAccessException) { }
            return true;
        });
        Darg.Core.Platform.StallWatch.Shared.Files ??= _seams.Files;
        Darg.Core.Platform.PerfLog.Shared.Files ??= _seams.Files;
        Darg.Core.Platform.StallWatch.Shared.Files ??= _seams.Files;
        Darg.Core.Platform.PerfLog.Shared.Files ??= _seams.Files;
        try { Darg.Core.Platform.StallWatch.Shared.LogFile ??= System.IO.Path.Combine(_seams.InstanceFolder, "stalls.log"); }
        catch (Exception swallowed) when (swallowed is System.ArgumentException or System.NotSupportedException or System.IO.IOException or System.UnauthorizedAccessException) { }
        if (int.TryParse(_seams.Environment.Variable("DARG_STALL_MS"), out var ms) && ms > 0)
            Darg.Core.Platform.StallWatch.Shared.Threshold = System.TimeSpan.FromMilliseconds(ms);
        Darg.Core.Platform.StallWatch.Shared.Machine = _seams.Readings.Load;
        Darg.Core.Platform.StallWatch.Shared.Ledger = Darg.Core.Platform.TimingLedger.Shared;
        Darg.Desktop.ViewModels.UiTimers.Real.Create(Darg.Core.Platform.StallWatch.Shared.Interval, () => Darg.Core.Platform.StallWatch.Shared.Beat(), priority: Darg.Desktop.UiPriority.Input).Start();
        UiStacks.Start(_seams.Environment, _seams.Readings);
        try { Darg.Core.Platform.PerfLog.Shared.LogFile ??= System.IO.Path.Combine(_seams.InstanceFolder, "perf.log"); }
        catch (Exception swallowed) when (swallowed is System.ArgumentException or System.NotSupportedException or System.IO.IOException or System.UnauthorizedAccessException) { }
        var perfEvery = int.TryParse(_seams.Environment.Variable("DARG_PERF_SECONDS"), out var ps) && ps > 0 ? ps : 60;
        Darg.Core.Platform.PerfLog.Shared.Read ??= () => _seams.Readings.ProcessReading(_seams.Clock);
        Darg.Core.Platform.PerfLog.Shared.Tick();
        _perfTimer?.Dispose();
        _perfTimer = _seams.Clock.CreateTimer(_ => Darg.Core.Platform.PerfLog.Shared.Tick(), null,
            System.TimeSpan.FromSeconds(perfEvery), System.TimeSpan.FromSeconds(perfEvery));
        if (ApplicationLifetime is IClassicDesktopStyleApplicationLifetime desktop)
        {
            desktop.MainWindow = new MainWindow(_seams);
            desktop.Exit += (_, _) => Dispose();
        }


        base.OnFrameworkInitializationCompleted();
    }
}
