using System.Diagnostics;
using System.Text.Json;
using Darg.Core;

namespace Darg.Core.Tests;

/// <summary>The test assembly's entry point, which the test runner never calls. A test that needs Core's code in a process
/// of its own runs `dotnet exec Darg.Core.Tests.dll &lt;check&gt; ...` (WOR-0327: a process with no console, as Darg is,
/// which the test host isn't).</summary>
public static class Program
{
    public static int Main(string[] args)
    {
        if (args is ["shared-console", var result]) return SharedConsoleCheck(result);
        return 0;
    }

    /// <summary>Make the shared console, start three children through <see cref="SharedConsole.Use"/>, and write what
    /// happened: whether it had a console before, made one, how many conhosts the children made, and how many processes
    /// are on its console.</summary>
    static int SharedConsoleCheck(string result)
    {
        var report = new Dictionary<string, object?>();
        try
        {
            report["before"] = SharedConsole.ConsoleProcesses();
            report["made"] = SharedConsole.Make();
            report["why"] = SharedConsole.Why;
            var kids = new List<Process>();
            for (var i = 0; i < 3; i++)
            {
                var psi = new ProcessStartInfo(Path.Combine(Environment.SystemDirectory, "cmd.exe"), "/d /c ping -n 4 127.0.0.1 >nul")
                { UseShellExecute = false, CreateNoWindow = true };
                SharedConsole.Use(psi);
                report["createNoWindow"] = psi.CreateNoWindow;
                kids.Add(Process.Start(psi)!);
            }
            Thread.Sleep(1500);
            var ids = kids.Select(k => k.Id).ToHashSet();
            // a console's conhost is started by the process the console was made for
            report["conhosts"] = ChildProcesses.Snapshot().Count(p => p.Name.Equals("conhost.exe", StringComparison.OrdinalIgnoreCase) && ids.Contains(p.Parent));
            report["on"] = SharedConsole.ConsoleProcesses();
            // WOR-0395: a child Windows couldn't start for want of memory isn't on the console; the test runs it again
            report["startFailed"] = kids.Any(k => k.HasExited && StartFailure.Is(k.ExitCode, "", ""));
            foreach (var k in kids) k.WaitForExit(10_000);
        }
        catch (Exception e) { report["error"] = e.ToString(); }
        File.WriteAllText(result + ".tmp", JsonSerializer.Serialize(report));
        File.Move(result + ".tmp", result, true);
        return 0;
    }
}
