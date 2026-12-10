using System.Diagnostics;
using System.Text;
using Darg.Core;

namespace Darg.Core.Tests;

/// <summary>WOR-0331: each agent's pipes are read on threads of their own. On Windows a redirected pipe is synchronous,
/// so an awaited ReadLineAsync held a pool thread for the session's life; from about 8 agents the pool was full and
/// every other pool job waited (25 s at 40 children in docs/agent-cost.md's check).</summary>
[Collection(Alone)]
public sealed class PipeThreadTests
{
    /// <summary>Run with no other test at once (xunit runs it after the parallel ones): it times the pool, which the
    /// rest of the suite starting up fills by itself, and its 30 python starts slow any timing test beside it.</summary>
    public const string Alone = "PipeThreadTests alone";

    static string Repo()
    {
        var dir = AppContext.BaseDirectory;
        while (dir is not null && !File.Exists(Path.Combine(dir, "Darg.sln"))) dir = Path.GetDirectoryName(dir);
        return dir ?? throw new DirectoryNotFoundException("no Darg.sln above the test's folder");
    }

    /// <summary>fake claude, started as AgentSession starts claude: it answers initialize and waits for a message, so its
    /// session's reads wait on its pipes, as an idle agent's do.</summary>
    static ProcessStartInfo FakeClaude(string cwd)
    {
        var python = Environment.GetEnvironmentVariable("DARG_TEST_PYTHON") ?? (OperatingSystem.IsWindows() ? "python" : "python3");
        var psi = new ProcessStartInfo(python)
        {
            WorkingDirectory = cwd, UseShellExecute = false, CreateNoWindow = true,
            RedirectStandardInput = true, RedirectStandardOutput = true, RedirectStandardError = true,
            StandardOutputEncoding = Encoding.UTF8, StandardErrorEncoding = Encoding.UTF8,
        };
        psi.ArgumentList.Add(Path.Combine(Repo(), "tools", "perf", "fake_claude.py"));
        foreach (var a in new[] { "-p", "--input-format", "stream-json", "--output-format", "stream-json", "--verbose" }) psi.ArgumentList.Add(a);
        psi.Environment["CLAUDE_CONFIG_DIR"] = Path.Combine(cwd, "_claude");
        psi.Environment.Remove("FAKE_LOG");
        return psi;
    }

    [Fact]
    public async Task Thirty_sessions_leave_the_thread_pool_free()
    {
        var dir = Directory.CreateTempSubdirectory("darg-pipes-").FullName;
        var sessions = new List<AgentSession>();
        // Every 100 ms, from a thread of its own, from before the first start until a second after the last: how many pool
        // threads are busy (ThreadPool.GetAvailableThreads is the most minus those processing work), and a trivial pool work
        // item, timed. With each read holding a pool thread the busy count climbed past the pool's minimum and the work item
        // waited seconds behind it. A probe taken once all had started would miss it, as the pool grows to fit after.
        //
        // The test judges by the busy count, not by the wait (WOR-0402): the pool makes a thread at once while fewer than
        // its minimum are busy, so below that a work item can't queue behind blocked reads, and a slow one is the machine.
        // Judged by the wait (under 200 ms), it failed in a full unit run beside another suite at 268 ms with 6 pool
        // threads and nothing queued. The wait is kept for the message, and one the 30 s bound cut off fails outright.
        ThreadPool.GetMinThreads(out var minWorkers, out _);
        ThreadPool.GetMaxThreads(out var maxWorkers, out _);
        var worst = 0L;
        var mostBusy = 0;
        var cutOff = false;
        var probing = true;
        var probe = new Thread(() =>
        {
            while (Volatile.Read(ref probing))
            {
                ThreadPool.GetAvailableThreads(out var free, out _);
                var busy = maxWorkers - free;
                var clock = Stopwatch.StartNew();
                if (!Task.Run(() => { }).Wait(TimeSpan.FromSeconds(30))) Volatile.Write(ref cutOff, true);
                ThreadPool.GetAvailableThreads(out free, out _);
                busy = Math.Max(busy, maxWorkers - free);
                Interlocked.Exchange(ref worst, Math.Max(Interlocked.Read(ref worst), clock.ElapsedMilliseconds));
                Interlocked.Exchange(ref mostBusy, Math.Max(Volatile.Read(ref mostBusy), busy));
                Thread.Sleep(100);
            }
        }) { IsBackground = true };
        try
        {
            probe.Start();
            // one at a time, so the probe never waits behind 30 process starts (WOR-0307 starts each on the pool)
            for (var i = 0; i < 30; i++)
            {
                var s = AgentSession.Run(FakeClaude(dir));
                sessions.Add(s);
                Assert.True(await s.Starting.WaitAsync(TimeSpan.FromSeconds(60)), "a fake claude didn't start");
            }
            Assert.All(sessions, s => Assert.True(s.Running, "a fake claude exited"));
            await Task.Delay(1000); // each session's reads are waiting on its pipes now
            Volatile.Write(ref probing, false);
            probe.Join(TimeSpan.FromSeconds(35));

            var seen = $"at most {mostBusy} pool threads busy of a minimum of {minWorkers}, a trivial pool work item waited up to {worst} ms ({ThreadPool.ThreadCount} pool threads, {ThreadPool.PendingWorkItemCount} queued at the end)";
            Assert.False(cutOff, $"a trivial pool work item waited over 30 s while 30 sessions started: {seen}");
            // fine, a few are busy: a start on the pool at a time (WOR-0307), the probe's item, whatever an earlier test left
            // running. With reads held on the pool every thread up to the minimum is taken and the rest of the reads queue
            // (with Pipes.Start put on the pool, 16 busy of 16 and 16 pipe bodies running), so reaching it is the failure
            Assert.True(mostBusy < minWorkers, $"the pool filled while 30 sessions started: {seen}");
            Assert.True(Pipes.Running >= 90, $"expected a thread per pipe (3 a session), saw {Pipes.Running}");
        }
        finally
        {
            await Task.WhenAll(sessions.Select(s => s.DisposeAsync().AsTask()));
            try { Directory.Delete(dir, true); } catch (IOException) { } catch (UnauthorizedAccessException) { }
        }
    }

    [Fact]
    public async Task ReadToEnd_and_ReadLines_give_what_the_pipe_held()
    {
        Assert.Equal("a\nb\n", await Pipes.ReadToEnd(new StringReader("a\nb\n")));
        var lines = new List<string>();
        await Pipes.ReadLines(new StringReader("one\ntwo"), lines.Add);
        Assert.Equal(["one", "two"], lines);

        // a handler that throws neither ends the reading nor escapes the thread (which would end the app)
        var after = new List<string>();
        var failed = 0;
        void Count(string name, Exception e) { if (name == "throwing") Interlocked.Increment(ref failed); }
        Pipes.Failed += Count;
        // the bound only turns a hang into a failure. It was 5 s, and a full suite beside other agents' suites ran past it
        // (WOR-0381). This read can't hang: StringReader never blocks and ReadLines ends its task in a finally. The one
        // thing it does that the two unbounded reads above don't is Pipes.Fail: Trace.WriteLine(e.ToString()) builds the
        // exception's text with file and line (the stack-trace and metadata assemblies, the PDB read from disk) and writes
        // it out with OutputDebugString. That took ~40 ms cold and ~8 ms warm on an idle machine; on one short of memory,
        // whose disk other suites keep busy, it can take seconds. In 41 full Core runs with a second suite beside them
        // (2026-12-08 to 10) the whole test took under 0.4 s in 39, 5.3 s in one and 54 s in one, both with commit at
        // 88 to 91%, so 60 s (the first fix) was too close: 5 min, which only a hang reaches.
        try
        {
            await Pipes.ReadLines(new StringReader("bad\ngood"), l => { if (l == "bad") throw new InvalidDataException(); after.Add(l); }, "throwing")
                .WaitAsync(TimeSpan.FromMinutes(5));
        }
        finally { Pipes.Failed -= Count; }
        Assert.Equal(["good"], after);
        Assert.Equal(1, failed);
        using var to = new MemoryStream();
        await Pipes.CopyTo(new MemoryStream([1, 2, 3]), to);
        Assert.Equal([1, 2, 3], to.ToArray());
    }

    /// <summary>The rule in CLAUDE.md, held: no code reads a child's pipe through the pool. Every shape it was found in:
    /// an async read on <c>StandardOutput</c> / <c>StandardError</c> itself or its <c>BaseStream</c>, the
    /// <c>Begin…ReadLine</c> events, and an async read on a reader taken from one into a variable (a file that names a
    /// child's pipe and also reads asynchronously). Pipes.cs is the one place that may name them.</summary>
    [Fact]
    public void No_code_reads_a_childs_pipe_on_the_pool()
    {
        var d = new DirectoryInfo(AppContext.BaseDirectory);
        while (d is not null && !File.Exists(Path.Combine(d.FullName, "Darg.sln"))) d = d.Parent;
        Assert.NotNull(d);
        var sep = Path.DirectorySeparatorChar;
        var files = Directory.EnumerateFiles(Path.Combine(d!.FullName, "src"), "*.cs", SearchOption.AllDirectories)
            .Where(f => !f.Contains($"{sep}obj{sep}") && !f.Contains($"{sep}bin{sep}") && Path.GetFileName(f) != "Pipes.cs");
        var pipe = new System.Text.RegularExpressions.Regex(@"\.Standard(Output|Error)\b");
        var asyncRead = new System.Text.RegularExpressions.Regex(@"\b(ReadLineAsync|ReadToEndAsync|ReadAsync|CopyToAsync|ReadBlockAsync)\s*\(");
        var begin = new System.Text.RegularExpressions.Regex(@"\bBegin(Output|Error)ReadLine\s*\(");
        var found = new List<string>();
        foreach (var f in files)
        {
            var lines = File.ReadAllLines(f);
            var namesPipe = lines.Any(l => pipe.IsMatch(l));
            for (var i = 0; i < lines.Length; i++)
                if (begin.IsMatch(lines[i]) || (namesPipe && asyncRead.IsMatch(lines[i])))
                    found.Add($"{Path.GetFileName(f)}:{i + 1}: {lines[i].Trim()}");
        }
        Assert.Empty(found);
    }
}

[CollectionDefinition(PipeThreadTests.Alone, DisableParallelization = true)]
public sealed class PipeThreadsAlone;
