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
        // a trivial pool work item every 100 ms, timed from a thread of its own, from before the first start until a second
        // after the last: with each read holding a pool thread these waited seconds once the pool was full, and the pool
        // only grows to fit after that, so a probe taken once all had started would miss it
        var worst = 0L;
        var probing = true;
        var probe = new Thread(() =>
        {
            while (Volatile.Read(ref probing))
            {
                var clock = Stopwatch.StartNew();
                Task.Run(() => { }).Wait(TimeSpan.FromSeconds(30));
                Interlocked.Exchange(ref worst, Math.Max(Interlocked.Read(ref worst), clock.ElapsedMilliseconds));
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

            Assert.True(worst < 200, $"a trivial pool work item waited {worst} ms while 30 sessions started ({ThreadPool.ThreadCount} pool threads, {ThreadPool.PendingWorkItemCount} queued)");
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
        // whose disk other suites keep busy, it can take seconds.
        try
        {
            await Pipes.ReadLines(new StringReader("bad\ngood"), l => { if (l == "bad") throw new InvalidDataException(); after.Add(l); }, "throwing")
                .WaitAsync(TimeSpan.FromSeconds(60));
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
