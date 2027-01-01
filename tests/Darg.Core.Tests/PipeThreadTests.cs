#pragma warning disable RS0030, SEAM001 // contract test of Pipes on real child processes, which are the thing under test
using System.Diagnostics;
using System.Text;
using Darg.Core;

namespace Darg.Core.Tests;

[Collection(Alone)]
public sealed class PipeThreadTests
{
    public const string Alone = "PipeThreadTests alone";

    static string Repo()
    {
        var dir = AppContext.BaseDirectory;
        while (dir is not null && !File.Exists(Path.Combine(dir, "Darg.sln"))) dir = Path.GetDirectoryName(dir);
        return dir ?? throw new DirectoryNotFoundException("no Darg.sln above the test's folder");
    }

    static AgentLaunch FakeClaude(string cwd)
    {
        var python = Environment.GetEnvironmentVariable("DARG_TEST_PYTHON") ?? (OperatingSystem.IsWindows() ? "python" : "python3");
        return new AgentLaunch(python, cwd,
            [Path.Combine(Repo(), "tools", "perf", "fake_claude.py"), "-p", "--input-format", "stream-json", "--output-format", "stream-json", "--verbose"],
            new Dictionary<string, string?> { ["CLAUDE_CONFIG_DIR"] = Path.Combine(cwd, "_claude"), ["FAKE_LOG"] = null });
    }

    [Fact]
    public async Task Thirty_sessions_leave_the_thread_pool_free()
    {
        var dir = Directory.CreateTempSubdirectory("darg-pipes-").FullName;
        var sessions = new List<AgentSession>();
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
            for (var i = 0; i < 30; i++)
            {
                var s = AgentSession.Run(FakeClaude(dir));
                sessions.Add(s);
                Assert.True(await s.Starting.WaitAsync(TimeSpan.FromSeconds(60)), "a fake claude didn't start");
            }
            Assert.All(sessions, s => Assert.True(s.Running, "a fake claude exited"));
            await Task.Delay(1000);
            Volatile.Write(ref probing, false);
            probe.Join(TimeSpan.FromSeconds(35));

            var seen = $"at most {mostBusy} pool threads busy of a minimum of {minWorkers}, a trivial pool work item waited up to {worst} ms ({ThreadPool.ThreadCount} pool threads, {ThreadPool.PendingWorkItemCount} queued at the end)";
            Assert.False(cutOff, $"a trivial pool work item waited over 30 s while 30 sessions started: {seen}");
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

        var after = new List<string>();
        var failed = 0;
        void Count(string name, Exception e) { if (name == "throwing") Interlocked.Increment(ref failed); }
        Pipes.Failed += Count;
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
        Assert.Equal([4, 5], await Pipes.ReadBytes(new MemoryStream([4, 5])).WaitAsync(TimeSpan.FromMinutes(5)));
    }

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
        Assert.True(found.Count == 0, "Rule: a child process's pipe is read through `Pipes` (Pipes.ReadLines, CopyTo, ReadBytes), never ReadLineAsync, ReadToEndAsync, ReadAsync, CopyToAsync, ReadBlockAsync or BeginOutputReadLine: those run on the thread pool and starve the UI (docs/features/diagnostics-and-performance.md, docs/rules.md). Found:\n" + string.Join("\n", found));
    }
}

[CollectionDefinition(PipeThreadTests.Alone, DisableParallelization = true)]
public sealed class PipeThreadsAlone;
