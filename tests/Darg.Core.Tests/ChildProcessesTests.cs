#pragma warning disable RS0030, SEAM001 // contract test of ChildProcesses with real processes and a real Git Bash, which are the thing under test
using System.Diagnostics;
using Darg.Core;

namespace Darg.Core.Tests;

public class ChildProcessesTests
{
    static List<Process> LeaveRunning(string dir, Func<Process, IDisposable> watch, out IDisposable group, bool requireLearnt, params string[] commands)
    {
        var pidFile = Path.Combine(dir, "spawned.pid");
        var starts = string.Join("; ", commands.Select(c => $"(Start-Process {c} -WindowStyle Hidden -PassThru).Id"));
        var psi = new ProcessStartInfo("pwsh") { UseShellExecute = false, CreateNoWindow = true };
        foreach (var a in new[] { "-NoProfile", "-NonInteractive", "-Command", $"$ids = @({starts}); $ids -join ',' | Set-Content -LiteralPath '{pidFile}'; Start-Sleep 30" })
            psi.ArgumentList.Add(a);
        using var shell = Process.Start(psi)!;
        group = watch(shell);
        var until = DateTime.UtcNow.AddSeconds(90);
        string? ids = null;
        while (ids is null && DateTime.UtcNow < until)
        {
            try { if (File.Exists(pidFile) && File.ReadAllText(pidFile).Trim() is var t && t.Split(',').Length == commands.Length && t.Split(',').All(i => int.TryParse(i, out _))) ids = t; }
            catch (IOException) { }
            if (ids is null) Thread.Sleep(100);
        }
        Assert.True(ids is not null, $"pwsh never wrote what it started (exited: {shell.HasExited})");
        var left = ids!.Split(',').Select(id => Process.GetProcessById(int.Parse(id))).ToList();
        var watched = (ChildProcesses.ProcessGroup)group;
        var learnt = DateTime.UtcNow.AddSeconds(30);
        while (!left.All(p => watched.Knows(p.Id)) && DateTime.UtcNow < learnt) Thread.Sleep(50);
        if (requireLearnt) Assert.True(left.All(p => watched.Knows(p.Id)), "the watching never learnt what the shell started while it ran");
        shell.Kill();
        shell.WaitForExit(5000);
        return left;
    }

    const string Sleeper = "-FilePath powershell -ArgumentList '-NoProfile','-Command','Start-Sleep 600'";
    const string Waiter = "-FilePath cmd -ArgumentList '/k'";

    [Fact]
    public void A_group_ends_what_its_process_started_and_let_go()
    {
        if (!OperatingSystem.IsWindows()) return;
        var dir = Directory.CreateTempSubdirectory("darg-group-").FullName;
        List<Process> left = [];
        try
        {
            left = LeaveRunning(dir, p => ChildProcesses.Group(p, allowBreakaway: true), out var group, false, Sleeper);
            Assert.False(left[0].HasExited);

            group.Dispose();

            Assert.True(left[0].WaitForExit(30_000), "the process the shell let go of is still running");
        }
        finally
        {
            foreach (var p in left) try { if (!p.HasExited) p.Kill(); } catch (Exception) { }
            try { Directory.Delete(dir, true); } catch (IOException) { }
        }
    }

    [Fact]
    public void Leftovers_ends_only_what_it_is_told_to()
    {
        if (!OperatingSystem.IsWindows()) return;
        var dir = Directory.CreateTempSubdirectory("darg-leftovers-").FullName;
        List<Process> left = [];
        try
        {
            left = LeaveRunning(dir, p => ChildProcesses.Leftovers(p, n => n.Equals("powershell.exe", StringComparison.OrdinalIgnoreCase)),
                out var group, true, Sleeper, Waiter);
            var (sleeper, waiter) = (left[0], left[1]);
            Assert.False(sleeper.HasExited);
            Assert.False(waiter.HasExited);
            group.Dispose();

            Assert.True(sleeper.WaitForExit(30_000), "the leftover it was told to end is still running");
            Thread.Sleep(500);
            Assert.False(waiter.HasExited);
        }
        finally
        {
            foreach (var p in left) try { if (!p.HasExited) p.Kill(entireProcessTree: true); } catch (Exception) { }
            try { Directory.Delete(dir, true); } catch (IOException) { }
        }
    }

    [Fact]
    public void A_group_reads_quiet_while_idle_and_not_once_it_starts_a_process()
    {
        if (!OperatingSystem.IsWindows()) return;
        var psi = new ProcessStartInfo("cmd.exe", "/q /k") { UseShellExecute = false, CreateNoWindow = true, RedirectStandardInput = true, RedirectStandardOutput = true };
        using var shell = Process.Start(psi)!;
        Process? child = null;
        var group = ChildProcesses.Leftovers(shell, _ => false);
        try
        {
            var before = group.Mark();
            var quiet = false;
            var settle = DateTime.UtcNow.AddSeconds(60);
            while (!quiet && DateTime.UtcNow < settle) { Thread.Sleep(100); var now = group.Mark(); quiet = now == before; before = now; }
            Assert.True(quiet, "an idle cmd never read as quiet");

            shell.StandardInput.WriteLine("powershell -NoProfile -Command \"Start-Sleep 30\"");
            var until = DateTime.UtcNow.AddSeconds(60);
            while (child is null && DateTime.UtcNow < until)
            {
                Thread.Sleep(50);
                child = Process.GetProcessesByName("powershell").FirstOrDefault(p => ParentOf(p) == shell.Id);
            }
            Assert.NotNull(child);
            Assert.NotEqual(before, group.Mark());
        }
        finally
        {
            group.Dispose();
            try { child?.Kill(); } catch (Exception) { }
            try { shell.Kill(entireProcessTree: true); } catch (Exception) { }
        }
    }

    [Fact]
    public void A_failed_snapshot_forgets_nothing()
    {
        if (!OperatingSystem.IsWindows()) return;
        var psi = new ProcessStartInfo("cmd.exe", "/q /k") { UseShellExecute = false, CreateNoWindow = true, RedirectStandardInput = true };
        using var root = Process.Start(psi)!;
        using var child = Process.Start(psi)!;
        var group = ChildProcesses.Leftovers(root, _ => false);
        try
        {
            group.Learn([(root.Id, 0, "cmd.exe"), (child.Id, root.Id, "cmd.exe")]);
            Assert.True(group.Knows(child.Id));

            for (var i = 0; i < 25; i++) group.Learn([]);

            Assert.True(group.Knows(child.Id), "empty snapshots made the group forget a running child");
        }
        finally
        {
            group.Dispose();
            foreach (var p in new[] { child, root }) try { p.Kill(); } catch (Exception) { }
        }
    }

    [Fact]
    public void A_member_is_ended_when_the_snapshot_fails()
    {
        if (!OperatingSystem.IsWindows()) return;
        var psi = new ProcessStartInfo("cmd.exe", "/q /k") { UseShellExecute = false, CreateNoWindow = true, RedirectStandardInput = true };
        using var root = Process.Start(psi)!;
        using var stray = Process.Start(new ProcessStartInfo("ping.exe", "-n 120 127.0.0.1") { UseShellExecute = false, CreateNoWindow = true, RedirectStandardOutput = true })!;
        var group = ChildProcesses.Leftovers(root, name => name.Equals("ping.exe", StringComparison.OrdinalIgnoreCase));
        try
        {
            Assert.True(group.Adopt(stray), "couldn't put the stray in the group's job");
            Assert.False(group.Knows(stray.Id));
            group.Snap = () => [];

            group.Dispose();

            Assert.True(stray.WaitForExit(5000), "a job member the snapshot didn't list outlived Dispose");
        }
        finally
        {
            group.Dispose();
            foreach (var p in new[] { stray, root }) try { p.Kill(); } catch (Exception) { }
        }
    }

    static int ParentOf(Process p) =>
        ChildProcesses.Snapshot().FirstOrDefault(s => s.Id == p.Id).Parent;

    const string GitBash = @"C:\Program Files\Git\usr\bin\bash.exe";

    [Fact]
    public void A_pipeline_stage_Git_Bash_ran_outlives_a_tree_kill_and_ends_with_its_session()
    {
        if (!OperatingSystem.IsWindows() || !File.Exists(GitBash)) return;
        var dir = Directory.CreateTempSubdirectory("darg-msys-").FullName;
        var log = Path.Combine(dir, "x.log").Replace('\\', '/');
        File.WriteAllText(log, "start\n");
        var pidFile = Path.Combine(dir, "winpid").Replace('\\', '/');
        var errFile = Path.Combine(dir, "bash.err").Replace('\\', '/');
        var goFile = Path.Combine(dir, "go").Replace('\\', '/');
        Process shell = null!;
        ChildProcesses.ProcessGroup group = null!;
        Process? tail = null;
        try
        {
            var script = $"exec 2>>'{errFile}'; export PATH=/usr/bin:$PATH; until [ -e '{goFile}' ]; do sleep 0.1; done; {{ tail -n +1 -f '{log}' & cat /proc/$!/winpid > '{pidFile}'; wait; }} | grep --line-buffered wor0312-never";
            (shell, group, tail) = StartedPipeline(script, pidFile, errFile, goFile);
            Assert.Equal("tail", tail.ProcessName);
            Assert.Contains(tail.Id, group.MemberIds());
            Thread.Sleep(500);

            shell.Kill(entireProcessTree: true);
            shell.WaitForExit(5000);
            Thread.Sleep(500);
            Assert.False(tail.HasExited);

            group.Dispose();
            group = null!;

            Assert.True(tail.WaitForExit(5000), "the orphaned tail -f is still running after its session ended");
        }
        finally
        {
            group?.Dispose();
            try { if (tail is { HasExited: false }) tail.Kill(); } catch (Exception) { }
            try { if (shell is { HasExited: false }) shell.Kill(entireProcessTree: true); } catch (Exception) { }
            shell?.Dispose();
            try { Directory.Delete(dir, true); } catch (IOException) { }
        }
    }

    static readonly TimeSpan BashStarts = TimeSpan.FromMinutes(3);

    static string BashSaid(string errFile)
    {
        try
        {
            if (!File.Exists(errFile)) return "nothing on stderr";
            using var f = new FileStream(errFile, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete);
            var s = new StreamReader(f).ReadToEnd().Trim();
            return s.Length == 0 ? "nothing on stderr" : "stderr: " + s;
        }
        catch (IOException e) { return "stderr unreadable: " + e.Message; }
    }

    static (Process Shell, ChildProcesses.ProcessGroup Group, Process Tail) StartedPipeline(string script, string pidFile, string errFile, string? goFile = null)
    {
        var until = DateTime.UtcNow + BashStarts;
        var tries = 0;
        while (true)
        {
            tries++;
            try { File.Delete(pidFile); if (goFile is not null) File.Delete(goFile); } catch (IOException) { }
            var psi = new ProcessStartInfo(GitBash) { UseShellExecute = false, CreateNoWindow = true };
            psi.ArgumentList.Add("-c");
            psi.ArgumentList.Add(script);
            var shell = Process.Start(psi)!;
            var group = ChildProcesses.Leftovers(shell, AgentSession.IsLeftBehind);
            if (goFile is not null) File.WriteAllText(goFile, "");
            while (true)
            {
                var done = shell.HasExited;
                try
                {
                    if (File.Exists(pidFile) && int.TryParse(File.ReadAllText(pidFile).Trim(), out var id))
                        return (shell, group, Process.GetProcessById(id));
                }
                catch (Exception e) when (e is IOException or ArgumentException) { }
                if (done || DateTime.UtcNow >= until) break;
                Thread.Sleep(100);
            }
            var exited = shell.HasExited ? $"exited {shell.ExitCode}" : "still running";
            group.Dispose();
            try { if (!shell.HasExited) shell.Kill(entireProcessTree: true); } catch (Exception) { }
            shell.Dispose();
            if (DateTime.UtcNow >= until)
                Assert.Fail($"Git Bash didn't start the pipeline's tail in {BashStarts.TotalSeconds:0} s ({tries} tries; the last {exited}, {BashSaid(errFile)})");
        }
    }

    static (Process Session, ChildProcesses.ProcessGroup Group) Session(string dir, string name)
    {
        var log = Path.Combine(dir, name + ".log").Replace('\\', '/');
        File.WriteAllText(log, "start\n");
        var pidFile = Path.Combine(dir, name + ".pid").Replace('\\', '/');
        var psi = new ProcessStartInfo("powershell.exe") { UseShellExecute = false, CreateNoWindow = true };
        psi.Environment["WOR0330_SCRIPT"] =
            $"exec 2>>\"{pidFile}.err\"; export PATH=/usr/bin:$PATH; cat /proc/$$/winpid > \"{pidFile}\"; tail -n +1 -f \"{log}\" | grep --line-buffered wor0330-never";
        foreach (var a in new[] { "-NoProfile", "-NonInteractive", "-Command", $"& '{GitBash}' -c $env:WOR0330_SCRIPT; Start-Sleep 600" })
            psi.ArgumentList.Add(a);
        var session = Process.Start(psi)!;
        var group = ChildProcesses.Leftovers(session, AgentSession.IsLeftBehind);
        group.StrayEvery = TimeSpan.FromSeconds(1);
        group.NextStrayLook = DateTime.UtcNow;
        return (session, group);
    }

    [Fact]
    public void Bashs_stderr_is_read_while_bash_holds_it()
    {
        var file = Path.Combine(Directory.CreateTempSubdirectory("darg-err-").FullName, "x.err");
        using (var w = new FileStream(file, FileMode.Append, FileAccess.Write, FileShare.ReadWrite))
        {
            w.Write("bash: fork: retry: Resource temporarily unavailable\n"u8);
            w.Flush();
            Assert.Equal("stderr: bash: fork: retry: Resource temporarily unavailable", BashSaid(file));
        }
        Directory.Delete(Path.GetDirectoryName(file)!, true);
    }

    static readonly TimeSpan MonitorTry = TimeSpan.FromSeconds(60);

    static (Process Session, ChildProcesses.ProcessGroup Group, Process Bash, Process Tail) MonitorIn(string dir, string name)
    {
        var until = DateTime.UtcNow + BashStarts;
        var tries = new List<string>();
        while (true)
        {
            var file = tries.Count == 0 ? name : $"{name}-{tries.Count + 1}";
            var (session, group) = Session(dir, file);
            var pidFile = Path.Combine(dir, file + ".pid");
            var tryUntil = Min(until, DateTime.UtcNow + MonitorTry);
            Process? bash = null, tail = null;
            string why;
            while (true)
            {
                var sessionDone = session.HasExited;
                try { if (bash is null && File.Exists(pidFile) && int.TryParse(File.ReadAllText(pidFile).Trim(), out var id)) bash = Process.GetProcessById(id); }
                catch (Exception e) when (e is IOException or ArgumentException) { }
                var names = ChildProcesses.Snapshot().ToDictionary(s => s.Id, s => s.Name);
                var t = group.MemberIds().FirstOrDefault(m => names.GetValueOrDefault(m) == "tail.exe");
                if (t != 0 && tail is null) try { tail = Process.GetProcessById(t); } catch (ArgumentException) { }
                if (bash is not null && tail is not null) return (session, group, bash, tail);
                var bashDone = bash is { HasExited: true };
                if (bashDone || sessionDone || DateTime.UtcNow >= tryUntil)
                {
                    var members = string.Join(", ", group.MemberIds().Select(m => names.GetValueOrDefault(m, "?") + " " + m));
                    why = (bashDone ? $"bash exited {bash!.ExitCode}" : sessionDone ? $"session exited {session.ExitCode}"
                            : $"bash {(bash is null ? "not found" : "found")}, tail not found in {MonitorTry.TotalSeconds:0} s")
                        + $"; members: {(members.Length == 0 ? "none" : members)}; {BashSaid(pidFile + ".err")}";
                    break;
                }
                Thread.Sleep(100);
            }
            tries.Add($"try {tries.Count + 1}: {why}");
            group.Dispose();
            try { if (!session.HasExited) session.Kill(entireProcessTree: true); } catch (Exception) { }
            try { if (bash is { HasExited: false }) bash.Kill(entireProcessTree: true); } catch (Exception) { }
            session.Dispose();
            if (DateTime.UtcNow >= until)
                Assert.Fail($"Git Bash didn't start the {name} Monitor in {BashStarts.TotalSeconds:0} s:\n{string.Join("\n", tries)}");
        }
    }

    static DateTime Min(DateTime a, DateTime b) => a < b ? a : b;

    [Fact]
    public void An_expired_Monitors_tail_ends_while_its_session_runs_and_a_live_one_stays()
    {
        if (!OperatingSystem.IsWindows() || !File.Exists(GitBash)) return;
        var dir = Directory.CreateTempSubdirectory("darg-stray-").FullName;
        var looks = new System.Collections.Concurrent.ConcurrentQueue<string>();
        ChildProcesses.StrayLooked = s => looks.Enqueue($"{DateTime.Now:HH:mm:ss.fff} {s}");
        string Looks() => "\nlooks:\n" + string.Join("\n", looks);
        Process? expiredSession = null, liveSession = null, expiredTail = null, liveTail = null;
        ChildProcesses.ProcessGroup? expiredGroup = null, liveGroup = null;
        try
        {
            (expiredSession, expiredGroup, var expiredBash, expiredTail) = MonitorIn(dir, "expired");
            (liveSession, liveGroup, var liveBash, liveTail) = MonitorIn(dir, "live");
            Thread.Sleep(2500);
            Assert.True(!expiredTail.HasExited, $"the expired Monitor's tail {expiredTail.Id} ended while its bash {expiredBash.Id} ran (bash exited: {expiredBash.HasExited}){Looks()}");
            Assert.True(!liveTail.HasExited, $"the live Monitor's tail {liveTail.Id} ended while its bash {liveBash.Id} ran (bash exited: {liveBash.HasExited}){Looks()}");

            expiredBash.Kill(entireProcessTree: true);
            expiredBash.WaitForExit(5000);

            Assert.True(expiredTail.WaitForExit(30_000), "the expired Monitor's tail -f is still running" + Looks());
            Assert.True(!expiredSession.HasExited, "the expired Monitor's session ended" + Looks());
            Thread.Sleep(2500);
            Assert.True(!liveTail.HasExited, $"the live Monitor's tail {liveTail.Id} ended while its bash {liveBash.Id} ran (bash exited: {liveBash.HasExited}){Looks()}");
        }
        finally
        {
            ChildProcesses.StrayLooked = null;
            expiredGroup?.Dispose();
            liveGroup?.Dispose();
            foreach (var p in new[] { expiredTail, liveTail, expiredSession, liveSession })
                try { if (p is { HasExited: false }) p.Kill(entireProcessTree: true); } catch (Exception) { }
            try { Directory.Delete(dir, true); } catch (IOException) { }
        }
    }

    static string Without(string table, int win) =>
        string.Join('\n', table.Split('\n').Where(l =>
        {
            var f = l.TrimStart(' ', 'S', 'I', 'O', 'Z').Split(' ', StringSplitOptions.RemoveEmptyEntries);
            return !(f.Length >= 4 && int.TryParse(f[3], out var w) && w == win);
        }));

    [Fact]
    public void A_live_Monitor_outlives_a_short_reading_and_a_gone_bash_still_ends_it()
    {
        if (!OperatingSystem.IsWindows() || !File.Exists(GitBash)) return;
        var dir = Directory.CreateTempSubdirectory("darg-stray-").FullName;
        var looks = new System.Collections.Concurrent.ConcurrentQueue<string>();
        ChildProcesses.StrayLooked = s => looks.Enqueue($"{DateTime.Now:HH:mm:ss.fff} {s}");
        string Looks() => "\nlooks:\n" + string.Join("\n", looks);
        Process? session = null, tail = null;
        ChildProcesses.ProcessGroup? group = null;
        try
        {
            (session, group, var bash, tail) = MonitorIn(dir, "live");
            var readings = 0;
            ChildProcesses.Reading = (table, running) => Interlocked.Increment(ref readings) % 2 == 1
                ? (readings % 4 == 1 ? (Without(table, bash.Id), running) : (table, new HashSet<int>()))
                : (table, running);
            var until = DateTime.UtcNow.AddSeconds(60);
            while (Volatile.Read(ref readings) < 6 && DateTime.UtcNow < until && !tail.HasExited) Thread.Sleep(200);
            Assert.True(!tail.HasExited, $"the live Monitor's tail {tail.Id} was ended on a short reading (bash exited: {bash.HasExited}){Looks()}");
            Assert.True(readings >= 6, $"only {readings} readings in 60 s{Looks()}");

            ChildProcesses.Reading = (table, running) => (Without(table, bash.Id), running);
            Assert.True(tail.WaitForExit(30_000), $"the tail of a bash no reading lists is still running{Looks()}");
        }
        finally
        {
            ChildProcesses.Reading = null;
            ChildProcesses.StrayLooked = null;
            group?.Dispose();
            foreach (var p in new[] { tail, session })
                try { if (p is { HasExited: false }) p.Kill(entireProcessTree: true); } catch (Exception) { }
            try { Directory.Delete(dir, true); } catch (IOException) { }
        }
    }

    [Fact]
    public void Orphans_are_stages_whose_cygwin_parent_ps_no_longer_lists()
    {
        const string ps = """
                  PID    PPID    PGID     WINPID   TTY         UID    STIME COMMAND
               108311       1  108310      33824  ?         197609 08:58:43 /usr/bin/bash
               108314  108311  108310      27000  ?         197609 08:58:43 /usr/bin/tail
            S  104705  104704  104705      31952  ?         197609 01:12:44 /usr/bin/tail
               104706  104704  104705      45148  ?         197609 01:12:44 /usr/bin/grep
               100000       1  100000      11111  ?         197609 00:10:00 /usr/bin/bash
               100002  100000  100000      22222  ?         197609 00:10:00 /usr/bin/tail
            """;
        HashSet<int> running = [33824, 27000, 31952, 45148, 22222, 999];
        Assert.Equal([31952, 45148, 22222], ChildProcesses.Orphans(ps, [27000, 31952, 45148, 22222, 999], running));
        running.Add(11111);
        Assert.Equal([31952, 45148], ChildProcesses.Orphans(ps, [27000, 31952, 45148, 22222, 999], running));
    }
}
