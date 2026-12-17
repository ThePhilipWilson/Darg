using System.Diagnostics;
using Darg.Core;

namespace Darg.Core.Tests;

/// <summary>WOR-0170: a group ends what its process left running, even once the shell that started it has gone, as an
/// agent's Start-Process'd emulator had. pwsh here is the Microsoft Store's, whose children leave the caller's job, so a
/// job alone missed them.</summary>
public class ChildProcessesTests
{
    /// <summary>pwsh starts each command in <paramref name="commands"/> with Start-Process (hidden) and writes their ids to
    /// a file, then is killed: what it started is nobody's child any more. Returns those processes.</summary>
    static List<Process> LeaveRunning(string dir, Func<Process, IDisposable> watch, out IDisposable group, bool requireLearnt, params string[] commands)
    {
        var pidFile = Path.Combine(dir, "spawned.pid");
        var starts = string.Join("; ", commands.Select(c => $"(Start-Process {c} -WindowStyle Hidden -PassThru).Id"));
        var psi = new ProcessStartInfo("pwsh") { UseShellExecute = false, CreateNoWindow = true };
        foreach (var a in new[] { "-NoProfile", "-NonInteractive", "-Command", $"$ids = @({starts}); $ids -join ',' | Set-Content -LiteralPath '{pidFile}'; Start-Sleep 30" })
            psi.ArgumentList.Add(a);
        using var shell = Process.Start(psi)!;
        group = watch(shell);
        // a Store pwsh starting with three suites on the machine took over 20 s (WOR-0227's QA); the wait costs only a failure
        var until = DateTime.UtcNow.AddSeconds(90);
        string? ids = null;
        while (ids is null && DateTime.UtcNow < until)
        {
            // null until pwsh has written every id (and while it is still writing: the file is locked then)
            try { if (File.Exists(pidFile) && File.ReadAllText(pidFile).Trim() is var t && t.Split(',').Length == commands.Length && t.Split(',').All(i => int.TryParse(i, out _))) ids = t; }
            catch (IOException) { }
            if (ids is null) Thread.Sleep(100);
        }
        Assert.True(ids is not null, $"pwsh never wrote what it started (exited: {shell.HasExited})");
        var left = ids!.Split(',').Select(id => Process.GetProcessById(int.Parse(id))).ToList();
        // WOR-0348: the periodic looks learn what the shell started while it still runs (WOR-0333's quiet skip must not
        // hide a process starting), so Dispose's last look isn't the only chance. Checked before the kill, since the
        // shell's exit makes the next look happen whatever; given long, as the timer's thread can wait under load.
        var watched = (ChildProcesses.ProcessGroup)group;
        var learnt = DateTime.UtcNow.AddSeconds(30);
        while (!left.All(p => watched.Knows(p.Id)) && DateTime.UtcNow < learnt) Thread.Sleep(50);
        // WOR-0435: only a test about the periodic looks asks for it. The group test is about what Dispose ends, and
        // Dispose's own last look learns from the root's id alone, so a timer thread starved for 30 s must not fail it.
        if (requireLearnt) Assert.True(left.All(p => watched.Knows(p.Id)), "the watching never learnt what the shell started while it ran");
        shell.Kill(); // the shell goes first, as an agent's does once its command returns
        shell.WaitForExit(5000);
        return left;
    }

    const string Sleeper = "-FilePath powershell -ArgumentList '-NoProfile','-Command','Start-Sleep 600'"; // not ping: DevServerTests counts those
    const string Waiter = "-FilePath cmd -ArgumentList '/k'"; // waits on its own console for ever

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

            // a process being ended can take seconds to go on a machine short of memory; the wait costs only a failure
            Assert.True(sleeper.WaitForExit(30_000), "the leftover it was told to end is still running");
            Thread.Sleep(500);
            Assert.False(waiter.HasExited); // a daemon an agent's tools started for everyone stays
        }
        finally
        {
            foreach (var p in left) try { if (!p.HasExited) p.Kill(entireProcessTree: true); } catch (Exception) { }
            try { Directory.Delete(dir, true); } catch (IOException) { }
        }
    }

    /// <summary>WOR-0333: the shared look at every process on the machine (about 12 ms of CPU each, every 300 ms) is skipped
    /// for a group none of whose processes can have started anything: an idle session reads as quiet, and one that starts
    /// a process doesn't, so the look still happens then.</summary>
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
            // Mark is what Quiet compares from one look to the next (the shared timer calls Quiet itself meanwhile). cmd is
            // still loading its console on a machine that is paging (WOR-0440: 500 ms plus two seconds of looks wasn't
            // enough, and the cycles it spent starting read as a process at work), so wait for the first two looks to agree
            // rather than for a time: it reads quiet as soon as cmd is idle, and only a cmd that never settles in a minute fails
            var before = group.Mark();
            var quiet = false;
            var settle = DateTime.UtcNow.AddSeconds(60);
            while (!quiet && DateTime.UtcNow < settle) { Thread.Sleep(100); var now = group.Mark(); quiet = now == before; before = now; }
            Assert.True(quiet, "an idle cmd never read as quiet");

            shell.StandardInput.WriteLine("powershell -NoProfile -Command \"Start-Sleep 30\"");
            var until = DateTime.UtcNow.AddSeconds(60); // a Store pwsh takes seconds to start when the machine pages
            while (child is null && DateTime.UtcNow < until)
            {
                Thread.Sleep(50);
                child = Process.GetProcessesByName("powershell").FirstOrDefault(p => ParentOf(p) == shell.Id);
            }
            Assert.NotNull(child);
            Assert.NotEqual(before, group.Mark()); // so Quiet says no, and the look happens
        }
        finally
        {
            group.Dispose();
            try { child?.Kill(); } catch (Exception) { }
            try { shell.Kill(entireProcessTree: true); } catch (Exception) { }
        }
    }

    /// <summary>WOR-0348: a snapshot that failed comes back empty. Learn read that as every process gone, so after
    /// ForgetAfter (20) such looks it had forgotten what the session started, and Dispose then left it running.</summary>
    [Fact]
    public void A_failed_snapshot_forgets_nothing()
    {
        if (!OperatingSystem.IsWindows()) return;
        var psi = new ProcessStartInfo("cmd.exe", "/q /k") { UseShellExecute = false, CreateNoWindow = true, RedirectStandardInput = true };
        using var root = Process.Start(psi)!;
        using var child = Process.Start(psi)!; // started after root, so it can pass for root's child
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

    /// <summary>WOR-0417: a member of the membership job that the watching never linked to the root (an orphaned pipeline
    /// stage) was ended at Dispose only if a fresh snapshot listed it. Under load the snapshot can fail even after its
    /// retries; then the member was dropped and lived on. It is judged by its own handle now.</summary>
    [Fact]
    public void A_member_is_ended_when_the_snapshot_fails()
    {
        if (!OperatingSystem.IsWindows()) return;
        var psi = new ProcessStartInfo("cmd.exe", "/q /k") { UseShellExecute = false, CreateNoWindow = true, RedirectStandardInput = true };
        using var root = Process.Start(psi)!;
        // not root's child, so no look links it: only the job knows it belongs, as with a pipeline stage whose bash has gone
        using var stray = Process.Start(new ProcessStartInfo("ping.exe", "-n 120 127.0.0.1") { UseShellExecute = false, CreateNoWindow = true, RedirectStandardOutput = true })!;
        var group = ChildProcesses.Leftovers(root, name => name.Equals("ping.exe", StringComparison.OrdinalIgnoreCase));
        try
        {
            Assert.True(group.Adopt(stray), "couldn't put the stray in the group's job");
            Assert.False(group.Knows(stray.Id));
            group.Snap = () => []; // every snapshot failing, as on a machine short of commit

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

    // Git's usr/bin bash itself, not bin/bash.exe: that launcher starts it at once, which can be before the test has put
    // the launcher in the group's job (claude.exe is in its job seconds before its first Bash call, so a session can't race)
    const string GitBash = @"C:\Program Files\Git\usr\bin\bash.exe";

    /// <summary>WOR-0312: a Monitor's `tail -f log | grep` outlived its agent by 15 hours. Claude Code ends a Bash call by
    /// killing the shell's process tree, but Git Bash runs each stage of a pipeline by forking a bash that then execs the
    /// program, and that forked bash's Windows process exits as the program starts: tail and grep have no parent left, so
    /// a kill that follows parent ids, Claude Code's or Darg's own, never reaches them.</summary>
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
            // a Monitor's shape; tail as a background job of the pipeline's first stage, which bash runs the same way
            // (fork, then exec), only so its Windows id can be read: other agents' tails run beside the test
            // WOR-0417: it waits for the go file, written once bash is in the group's job, so no stage can start outside it
            var script = $"exec 2>>'{errFile}'; export PATH=/usr/bin:$PATH; until [ -e '{goFile}' ]; do sleep 0.1; done; {{ tail -n +1 -f '{log}' & cat /proc/$!/winpid > '{pidFile}'; wait; }} | grep --line-buffered wor0312-never";
            (shell, group, tail) = StartedPipeline(script, pidFile, errFile, goFile);
            Assert.Equal("tail", tail.ProcessName);
            Assert.Contains(tail.Id, group.MemberIds()); // else the job never had it, and Dispose can't find it
            Thread.Sleep(500);

            shell.Kill(entireProcessTree: true); // as Claude Code ends a Bash call, and as the session's exit ends the rest
            shell.WaitForExit(5000);
            Thread.Sleep(500);
            Assert.False(tail.HasExited); // the leak: the tree kill missed it

            group.Dispose();
            group = null!;

            Assert.True(tail.WaitForExit(5000), "the orphaned tail -f is still running after its session ended");
        }
        finally
        {
            group?.Dispose();
            try { if (tail is { HasExited: false }) tail.Kill(); } catch (Exception) { } // its grep then reads the end and goes
            try { if (shell is { HasExited: false }) shell.Kill(entireProcessTree: true); } catch (Exception) { }
            shell?.Dispose();
            try { Directory.Delete(dir, true); } catch (IOException) { }
        }
    }

    /// <summary>How long Git Bash may take to get a pipeline running (WOR-0369). Under load (commit over 85%, a score of
    /// other bash running) one took over 15 s, then ran in 1 to 2 s a moment later. Each stage is a Cygwin fork, and a fork
    /// that can't get its memory fails with EAGAIN, which bash retries after 1, 2, 4 and 8 s ("fork: retry" on its
    /// stderr): 15 s for one fork that gets through on its last try, and the pipelines here fork three or four times. So
    /// the wait is long, ends early once bash has given up and exited, and says what bash wrote to stderr when it fails;
    /// a run that never gets slow is no slower for it. Three minutes since WOR-0421, so a Monitor (<see cref="MonitorIn"/>)
    /// gets at least three tries of a minute.</summary>
    static readonly TimeSpan BashStarts = TimeSpan.FromMinutes(3);

    /// <summary>What bash said on stderr (its fork retries, say), for a failure's message. Read sharing write and delete
    /// (WOR-0421): bash holds the file open for writing while it runs, and a plain read, which shares reading only, was
    /// refused ("being used by another process") just when the message needed it.</summary>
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

    /// <summary>Starts Git Bash on <paramref name="script"/> in a group of its own and waits, up to <see cref="BashStarts"/>,
    /// for the tail whose Windows id it writes to <paramref name="pidFile"/>. A bash that exits first (it gave up forking:
    /// the machine was out of memory, which says nothing about the leak) is started again while time is left.</summary>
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
                var done = shell.HasExited; // taken before the read, so an id written as bash ends is still read
                try
                {
                    if (File.Exists(pidFile) && int.TryParse(File.ReadAllText(pidFile).Trim(), out var id))
                        return (shell, group, Process.GetProcessById(id));
                }
                catch (Exception e) when (e is IOException or ArgumentException) { }
                if (done || DateTime.UtcNow >= until) break; // bash gave up before writing the tail's id, or time is up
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

    /// <summary>A session (Windows PowerShell, which unlike the Store's pwsh keeps what it starts in the caller's job,
    /// standing for claude.exe) whose Bash call runs a Monitor's `tail -f log | grep`, its group looking for strays every
    /// second.</summary>
    static (Process Session, ChildProcesses.ProcessGroup Group) Session(string dir, string name)
    {
        var log = Path.Combine(dir, name + ".log").Replace('\\', '/');
        File.WriteAllText(log, "start\n");
        var pidFile = Path.Combine(dir, name + ".pid").Replace('\\', '/');
        var psi = new ProcessStartInfo("powershell.exe") { UseShellExecute = false, CreateNoWindow = true };
        // the script goes in through the environment, so PowerShell's quoting never touches it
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

    /// <summary>WOR-0421: a failure's message reads bash's stderr while bash still holds it open for writing.</summary>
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

    /// <summary>How long one try at a Monitor may take before it is started again (WOR-0421): bash forks three times
    /// (cat, then the pipeline's two stages), each retried for up to 15 s on a machine short of memory.</summary>
    static readonly TimeSpan MonitorTry = TimeSpan.FromSeconds(60);

    /// <summary>A <see cref="Session"/> running a Monitor, with its bash (from the id it wrote) and the pipeline's tail,
    /// found among the group's members. WOR-0421: under load (two integration suites beside it) bash wrote its id, then
    /// a fork for the pipeline failed and non-interactive bash gave up and exited, and the wait went on for a tail that
    /// would never come. So a try whose bash (or session) has exited, or that has had <see cref="MonitorTry"/>, is ended and
    /// started again while <see cref="BashStarts"/> lasts; a failure says what each try's bash wrote on stderr.</summary>
    static (Process Session, ChildProcesses.ProcessGroup Group, Process Bash, Process Tail) MonitorIn(string dir, string name)
    {
        var until = DateTime.UtcNow + BashStarts;
        var tries = new List<string>();
        while (true)
        {
            var file = tries.Count == 0 ? name : $"{name}-{tries.Count + 1}"; // a try of its own files: an old bash may hold its stderr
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

    /// <summary>WOR-0330: when a Monitor expires or is stopped, Claude Code kills its bash, but the exec'd tail and grep
    /// have no Windows parent and lived on, a pair per Monitor, while the agent ran. The live session's group now ends
    /// them within its look's interval; a Monitor whose bash still runs is left alone.</summary>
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
            Thread.Sleep(2500); // a look or two with both live: neither is a stray
            Assert.True(!expiredTail.HasExited, $"the expired Monitor's tail {expiredTail.Id} ended while its bash {expiredBash.Id} ran (bash exited: {expiredBash.HasExited}){Looks()}");
            Assert.True(!liveTail.HasExited, $"the live Monitor's tail {liveTail.Id} ended while its bash {liveBash.Id} ran (bash exited: {liveBash.HasExited}){Looks()}");

            expiredBash.Kill(entireProcessTree: true); // as Claude Code ends an expired Monitor's Bash call
            expiredBash.WaitForExit(5000);

            // a look a second, but each look runs Git Bash's ps, which a loaded machine can hold up to its 10 s timeout
            // (WOR-0369); without the stray look it never ends at all
            Assert.True(expiredTail.WaitForExit(30_000), "the expired Monitor's tail -f is still running" + Looks());
            Assert.True(!expiredSession.HasExited, "the expired Monitor's session ended" + Looks()); // the session runs on
            Thread.Sleep(2500); // more looks
            Assert.True(!liveTail.HasExited, $"the live Monitor's tail {liveTail.Id} ended while its bash {liveBash.Id} ran (bash exited: {liveBash.HasExited}){Looks()}"); // a stage whose bash is alive is never ended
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

    /// <summary>ps's table without the line for Windows id <paramref name="win"/>.</summary>
    static string Without(string table, int win) =>
        string.Join('\n', table.Split('\n').Where(l =>
        {
            var f = l.TrimStart(' ', 'S', 'I', 'O', 'Z').Split(' ', StringSplitOptions.RemoveEmptyEntries);
            return !(f.Length >= 4 && int.TryParse(f[3], out var w) && w == win);
        }));

    /// <summary>WOR-0375: under memory load a stray look's reading can come back short (ps missing the live bash, or an
    /// empty process snapshot), which read as the bash gone and ended a Monitor still running. One short reading is now
    /// read again before anything is ended; a bash missing from every reading still has its stages ended.</summary>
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
            // every other reading short: ps without the bash, or no processes at all
            ChildProcesses.Reading = (table, running) => Interlocked.Increment(ref readings) % 2 == 1
                ? (readings % 4 == 1 ? (Without(table, bash.Id), running) : (table, new HashSet<int>()))
                : (table, running);
            var until = DateTime.UtcNow.AddSeconds(60);
            while (Volatile.Read(ref readings) < 6 && DateTime.UtcNow < until && !tail.HasExited) Thread.Sleep(200);
            Assert.True(!tail.HasExited, $"the live Monitor's tail {tail.Id} was ended on a short reading (bash exited: {bash.HasExited}){Looks()}");
            Assert.True(readings >= 6, $"only {readings} readings in 60 s{Looks()}");

            // the check is no blindfold: a bash no reading lists has its tail ended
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
        // 27000's bash is listed and running; 31952's and 45148's (104704) isn't listed; 22222's (100000) is listed but
        // its Windows process (11111) is gone, a stale entry; 999 isn't one of ps's at all
        HashSet<int> running = [33824, 27000, 31952, 45148, 22222, 999];
        Assert.Equal([31952, 45148, 22222], ChildProcesses.Orphans(ps, [27000, 31952, 45148, 22222, 999], running));
        running.Add(11111);
        Assert.Equal([31952, 45148], ChildProcesses.Orphans(ps, [27000, 31952, 45148, 22222, 999], running));
    }
}
