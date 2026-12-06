using Avalonia;
using System;

namespace Darg.Desktop;

class Program
{
    // Initialization code. Don't use any Avalonia, third-party APIs or any
    // SynchronizationContext-reliant code before AppMain is called: things aren't initialized
    // yet and stuff might break.
    [STAThread]
    public static void Main(string[] args)
    {
        // too many agents' copies at once ran the machine out of memory (WOR-0170): say why in crash.log, where agents look
        var refusal = Darg.Core.Copies.Refusal(Environment.ProcessPath ?? "", Darg.Core.Copies.OthersRunning(),
            Darg.Core.Copies.Max(Environment.GetEnvironmentVariable(Darg.Core.Copies.MaxVar)), Darg.Core.Copies.Exempt);
        if (refusal is not null)
        {
            Console.Error.WriteLine(refusal);
            try
            {
                var folder = Darg.Core.InstanceConfig.Folder();
                System.IO.Directory.CreateDirectory(folder);
                System.IO.File.AppendAllText(System.IO.Path.Combine(folder, "crash.log"), $"--- {DateTime.Now:yyyy-MM-dd HH:mm:ss}\n{refusal}\n\n");
            }
            catch (Exception) { }
            Environment.Exit(3);
        }
        // how this run began and ends goes to exits.log, and a crash off the UI thread to crash.log (WOR-0258: a close
        // nobody could explain was taken for a crash, and only the UI thread's exceptions were logged)
        var instance = Darg.Core.InstanceConfig.Folder();
        Darg.Core.ExitLog.Begin(instance, Environment.ProcessPath ?? "");
        AppDomain.CurrentDomain.UnhandledException += (_, e) =>
        {
            try { System.IO.File.AppendAllText(System.IO.Path.Combine(instance, "crash.log"), $"--- {DateTime.Now:yyyy-MM-dd HH:mm:ss} (off the UI thread; Darg ends)\n{e.ExceptionObject}\n\n"); }
            catch (Exception) { }
            var ex = e.ExceptionObject as Exception;
            Darg.Core.ExitLog.Write(instance, $"crashed: {ex?.GetType().Name ?? "unknown"}: {ex?.Message.Split('\n')[0]} (crash.log has the stack)");
        };
        AppDomain.CurrentDomain.ProcessExit += (_, _) => Darg.Core.ExitLog.Write(instance, $"ended (exit code {Environment.ExitCode})");
        Darg.Core.ChildProcesses.TieToThisProcess();
        // one hidden console every claude shares, in place of a conhost each (WOR-0327); agents started before it's made
        // get a console of their own, as before
        System.Threading.Tasks.Task.Run(() =>
        {
            if (!Darg.Core.SharedConsole.Make() && Darg.Core.SharedConsole.Why is { } why)
                Darg.Core.ExitLog.Write(instance, $"no shared console: {why}");
        });
        // a published copy says where it is, so the live copy and debug builds find it for an installed wait (WOR-0248)
        System.Threading.Tasks.Task.Run(() => Darg.Core.InstalledCopy.NoteThisCopy());
        Notifier.Init();
        BuildAvaloniaApp().StartWithClassicDesktopLifetime(args);
    }

    // Avalonia configuration, don't remove; also used by visual designer.
    public static AppBuilder BuildAvaloniaApp()
        => AppBuilder.Configure<App>()
            .UsePlatformDetect()
#if DEBUG
            .WithDeveloperTools()
#endif
            .WithInterFont()
            .LogToTrace();
}
