// WOR-0315: does awaiting ReadLineAsync on a redirected child's stdout hold a thread-pool thread on Windows? Starts n
// children (python sleeping 25 s) and reads their stdout and stderr as AgentSession does, then times how long a trivial
// pool work item waits. "threads" reads each pipe on a thread of its own instead (the fix, WOR-0331).
//   dotnet run tools/perf/poolcheck.cs -- 40            # 2026-12-05: waited 25.2 s (until the children exited)
//   dotnet run tools/perf/poolcheck.cs -- 40 threads    # 15 ms
using System.Diagnostics;
int n = args.Length > 0 ? int.Parse(args[0]) : 30;
Console.WriteLine($"before: pool {ThreadPool.ThreadCount} threads, {ThreadPool.PendingWorkItemCount} queued");
var procs = new List<Process>();
for (int i = 0; i < n; i++)
{
    var psi = new ProcessStartInfo("python", "-c \"import time; time.sleep(25)\"") { RedirectStandardOutput = true, RedirectStandardError = true, UseShellExecute = false, CreateNoWindow = true };
    var p = Process.Start(psi)!; procs.Add(p);
    if (args.Length > 1 && args[1] == "threads") // the fix: a thread of its own per pipe, reading synchronously
    {
        new Thread(() => { while (p.StandardOutput.ReadLine() is not null) { } }) { IsBackground = true }.Start();
        new Thread(() => { while (p.StandardError.ReadLine() is not null) { } }) { IsBackground = true }.Start();
        continue;
    }
    _ = Task.Run(async () => { while (await p.StandardOutput.ReadLineAsync() is not null) { } });
    _ = Task.Run(async () => { while (await p.StandardError.ReadLineAsync() is not null) { } });
}
for (int s = 0; s < 8; s++)
{
    var sw = Stopwatch.StartNew();
    await Task.Run(() => { }); // how long a trivial work item waits for a pool thread
    Console.WriteLine($"t={s * 2}s: pool {ThreadPool.ThreadCount} threads, {ThreadPool.PendingWorkItemCount} queued, a trivial work item waited {sw.ElapsedMilliseconds} ms");
    await Task.Delay(2000);
}
foreach (var p in procs) try { p.Kill(); } catch { }
