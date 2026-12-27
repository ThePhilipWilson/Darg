using Avalonia;
using System;

namespace Darg.Desktop;

class Program
{
    [STAThread]
    public static void Main(string[] args)
    {
        var seams = App.Real();
        var env = seams.Environment;
        var refusal = Darg.Core.Platform.Copies.Refusal(env.ProcessPath ?? "", Darg.Core.Platform.Copies.OthersRunning(seams.Processes, env),
            Darg.Core.Platform.Copies.Max(env.Variable(Darg.Core.Platform.Copies.MaxVar)), exe => Darg.Core.Platform.Copies.Exempt(seams.Files, exe));
        if (refusal is not null)
        {
            Console.Error.WriteLine(refusal);
            try
            {
                var folder = seams.InstanceFolder;
                seams.Files.CreateDirectory(folder);
                seams.Files.AppendAllText(System.IO.Path.Combine(folder, "crash.log"), $"--- {seams.Clock.GetLocalNow():yyyy-MM-dd HH:mm:ss}\n{refusal}\n\n");
            }
            catch (Exception swallowed) when (swallowed is System.ArgumentException or System.NotSupportedException or System.IO.IOException or System.UnauthorizedAccessException) { }
            env.Exit(3);
        }
        var instance = seams.InstanceFolder;
        Darg.Core.Platform.ExitLog.Begin(instance, env.ProcessPath ?? "", env, seams.Files, seams.Clock, seams.Processes);
        AppDomain.CurrentDomain.UnhandledException += (_, e) =>
        {
            try { seams.Files.AppendAllText(System.IO.Path.Combine(instance, "crash.log"), $"--- {TimeProvider.System.GetLocalNow():yyyy-MM-dd HH:mm:ss} (off the UI thread; Darg ends)\n{e.ExceptionObject}\n\n"); }
            catch (Exception swallowed) when (swallowed is System.ArgumentException or System.NotSupportedException or System.IO.IOException or System.UnauthorizedAccessException) { }
            var ex = e.ExceptionObject as Exception;
            Darg.Core.Platform.ExitLog.Write(instance, $"crashed: {ex?.GetType().Name ?? "unknown"}: {ex?.Message.Split('\n')[0]} (crash.log has the stack)", env, seams.Files, seams.Clock);
        };
        AppDomain.CurrentDomain.ProcessExit += (_, _) => Darg.Core.Platform.ExitLog.Write(instance, $"ended (exit code {env.ExitCode})", env, seams.Files, seams.Clock);
        Darg.Core.Platform.ChildProcesses.TieToThisProcess();
        System.Threading.Tasks.Task.Run(() =>
        {
            if (!Darg.Core.Platform.SharedConsole.Make() && Darg.Core.Platform.SharedConsole.Why is { } why)
                Darg.Core.Platform.ExitLog.Write(instance, $"no shared console: {why}", env, seams.Files, seams.Clock);
        });
        System.Threading.Tasks.Task.Run(() => Darg.Core.Boards.InstalledCopy.NoteThisCopy(seams.Installed));

        BuildAvaloniaApp(seams).StartWithClassicDesktopLifetime(args);
    }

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
