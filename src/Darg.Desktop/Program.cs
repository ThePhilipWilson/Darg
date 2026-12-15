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
        var seams = App.Real(); // the real outside systems, made once here (toasts first: Windows says a clicked toast started Darg before any window)
        var env = seams.Environment;
        var refusal = Darg.Core.Platform.Copies.Refusal(env.ProcessPath ?? "", Darg.Core.Platform.Copies.OthersRunning(),
            Darg.Core.Platform.Copies.Max(env.Variable(Darg.Core.Platform.Copies.MaxVar)), Darg.Core.Platform.Copies.Exempt);
        if (refusal is not null)
        {
            Console.Error.WriteLine(refusal);
            try
            {
                var folder = seams.InstanceFolder;
                System.IO.Directory.CreateDirectory(folder);
                System.IO.File.AppendAllText(System.IO.Path.Combine(folder, "crash.log"), $"--- {DateTime.Now:yyyy-MM-dd HH:mm:ss}\n{refusal}\n\n");
            }
            catch (Exception swallowed) when (swallowed is System.ArgumentException or System.NotSupportedException or System.IO.IOException or System.UnauthorizedAccessException) { }
            env.Exit(3);
        }
        // how this run began and ends goes to exits.log, and a crash off the UI thread to crash.log (WOR-0258: a close
        // nobody could explain was taken for a crash, and only the UI thread's exceptions were logged)
        var instance = seams.InstanceFolder;
        Darg.Core.Platform.ExitLog.Begin(instance, env.ProcessPath ?? "", env);
        AppDomain.CurrentDomain.UnhandledException += (_, e) =>
        {
            try { System.IO.File.AppendAllText(System.IO.Path.Combine(instance, "crash.log"), $"--- {DateTime.Now:yyyy-MM-dd HH:mm:ss} (off the UI thread; Darg ends)\n{e.ExceptionObject}\n\n"); }
            catch (Exception swallowed) when (swallowed is System.ArgumentException or System.NotSupportedException or System.IO.IOException or System.UnauthorizedAccessException) { }
            var ex = e.ExceptionObject as Exception;
            Darg.Core.Platform.ExitLog.Write(instance, $"crashed: {ex?.GetType().Name ?? "unknown"}: {ex?.Message.Split('\n')[0]} (crash.log has the stack)", env);
        };
        AppDomain.CurrentDomain.ProcessExit += (_, _) => Darg.Core.Platform.ExitLog.Write(instance, $"ended (exit code {env.ExitCode})", env);
        Darg.Core.Platform.ChildProcesses.TieToThisProcess();
        // one hidden console every claude shares, in place of a conhost each (WOR-0327); agents started before it's made
        // get a console of their own, as before
        System.Threading.Tasks.Task.Run(() =>
        {
            if (!Darg.Core.Platform.SharedConsole.Make() && Darg.Core.Platform.SharedConsole.Why is { } why)
                Darg.Core.Platform.ExitLog.Write(instance, $"no shared console: {why}", env);
        });
        // a published copy says where it is, so the live copy and debug builds find it for an installed wait (WOR-0248)
        System.Threading.Tasks.Task.Run(() => Darg.Core.Boards.InstalledCopy.NoteThisCopy());

        BuildAvaloniaApp(seams).StartWithClassicDesktopLifetime(args);
    }

    // Avalonia configuration, don't remove; also used by visual designer.
    public static AppBuilder BuildAvaloniaApp()
        => BuildAvaloniaApp(App.Real());

    static AppBuilder BuildAvaloniaApp(DesktopSeams seams)
        => AppBuilder.Configure(() => new App(seams))
            .UsePlatformDetect()
#if DEBUG
            .WithDeveloperTools()
#endif
            .WithInterFont()
            .LogToTrace();
}
