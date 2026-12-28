#pragma warning disable RS0030, SEAM001 // contract test of ChildProcesses following a real process tree, which is the thing under test
using Darg.Core.Platform.Adapters;
using Xunit;

namespace Darg.Core.Tests;

public abstract class RunningProcessContract
{
    protected abstract IProcessStarter Make();
    protected abstract ProcessSpec Hello();

    [Fact]
    public async Task A_followed_program_gives_its_output_its_exit_code_and_raises_Exited_once()
    {
        using var p = Make().Start(Hello());
        var lines = new List<string>();
        await Pipes.ReadLines(p.Output, lines.Add, "test");
        Assert.True(p.WaitForExit(20000));
        Assert.Equal(["hello"], lines.Select(l => l.Trim()).Where(l => l.Length > 0));
        Assert.Equal(3, p.ExitCode);
        Assert.True(p.HasExited);
        var codes = new List<int>();
        p.Exited += codes.Add;
        Assert.Equal([3], codes);
    }

    [Fact]
    public void Killing_an_ended_program_does_not_throw()
    {
        using var p = Make().Start(Hello());
        Assert.True(p.WaitForExit(20000));
        p.Kill(entireTree: true);
        p.Kill(entireTree: false);
    }

    [Fact] public void A_program_with_no_name_cannot_be_started() => Assert.ThrowsAny<Exception>(() => Make().Start(new ProcessSpec("")));
}

public class SystemRunningProcessContract : RunningProcessContract
{
    protected override IProcessStarter Make() => new SystemProcessStarter();
    protected override ProcessSpec Hello() => OperatingSystem.IsWindows()
        ? new ProcessSpec("cmd.exe", ["/d", "/c", "echo hello& exit /b 3"])
        : new ProcessSpec("/bin/sh", ["-c", "echo hello; exit 3"]);

    [Fact]
    public void A_program_that_is_not_there_cannot_be_started() =>
        Assert.ThrowsAny<Exception>(() => Make().Start(new ProcessSpec("darg-no-such-program-0496")));

    [Fact]
    public void The_variables_asked_for_reach_the_program_and_a_null_removes_one()
    {
        var env = new Dictionary<string, string?> { ["ZZ_TEST_SET_0496"] = "yes", ["ZZ_TEST_GONE_0496"] = null };
        Environment.SetEnvironmentVariable("ZZ_TEST_GONE_0496", "inherited");
        try
        {
            var spec = OperatingSystem.IsWindows()
                ? new ProcessSpec("cmd.exe", ["/d", "/c", "echo %ZZ_TEST_SET_0496%/%ZZ_TEST_GONE_0496%"], Env: env)
                : new ProcessSpec("/bin/sh", ["-c", "echo $ZZ_TEST_SET_0496/$ZZ_TEST_GONE_0496"], Env: env);
            using var p = Make().Start(spec);
            var output = p.Output.ReadToEnd().Trim();
            Assert.True(p.WaitForExit(20000));
            Assert.Equal(OperatingSystem.IsWindows() ? "yes/%ZZ_TEST_GONE_0496%" : "yes/", output);
        }
        finally { Environment.SetEnvironmentVariable("ZZ_TEST_GONE_0496", null); }
    }

    [Fact] public void A_running_process_has_a_name() => Assert.NotNull(Make().NameOf(Environment.ProcessId));
    [Fact] public void A_process_that_is_not_there_has_no_name() => Assert.Null(Make().NameOf(int.MaxValue));

    [Fact]
    public void Processes_by_name_leave_out_the_one_asked_to_be_left_out()
    {
        var me = Environment.ProcessId;
        var name = Make().NameOf(me)!;
        Assert.Equal(Make().PathsOf(name, -1).Count - 1, Make().PathsOf(name, me).Count);
    }
}

public class FakeRunningProcessContract : RunningProcessContract
{
    protected override IProcessStarter Make() => new FakeProcessStarter { Script = p => { p.Say("hello"); p.Exit(3); } };
    protected override ProcessSpec Hello() => new("hello");
}

public class ProcessFollowingTests
{
    [Fact]
    public async Task A_dev_server_reads_its_address_ends_its_tree_on_stop_and_says_when_it_ended()
    {
        var starter = new FakeProcessStarter();
        using var s = new DevServer(starter, "npm run dev", Path.GetTempPath());
        var p = Assert.Single(starter.Started);
        Assert.Equal(Path.GetTempPath(), p.Spec.WorkingFolder);
        Assert.True(p.Spec.Stdin, "a server that reads keys gets an input, not a console");
        Assert.Equal("none", p.Spec.Env!["BROWSER"]);
        Assert.Equal("1", p.Spec.Env["NO_COLOR"]);
        Assert.Contains("npm run dev", p.Spec.Args!);
        var found = new TaskCompletionSource<string>();
        s.UrlFound += u => found.TrySetResult(u);
        var exited = new TaskCompletionSource<int>();
        s.Exited += c => exited.TrySetResult(c);
        p.Say("  Local   http://localhost:5173/");
        Assert.Same(found.Task, await Task.WhenAny(found.Task, Task.Delay(10000)));
        Assert.Equal("http://localhost:5173/", await found.Task);
        Assert.Contains("5173", s.Log);
        s.Stop();
        Assert.True(p.TreeEnded);
        Assert.Same(exited.Task, await Task.WhenAny(exited.Task, Task.Delay(10000)));
        Assert.False(s.Running);
    }

    [Fact]
    public async Task A_plugin_run_passes_its_arguments_and_folder_reads_lines_and_the_exit_code_and_stop_kills_the_tree()
    {
        var folder = Path.Combine(Path.GetTempPath(), "darg-plugin-0496-" + Guid.NewGuid().ToString("N")[..8]);
        Directory.CreateDirectory(folder);
        try
        {
            File.WriteAllText(Path.Combine(folder, "plugin.json"), """{"name": "Echo", "command": "tool --flag"}""");
            File.WriteAllText(Path.Combine(folder, "index.html"), "<html></html>");
            var starter = new FakeProcessStarter();
            var runner = new PluginRunner(starter, Darg.Core.Platform.Adapters.DiskFileStore.Instance, TimeProvider.System);
            var job = runner.Start(PluginStore.Load(folder, Darg.Core.Platform.Adapters.DiskFileStore.Instance), ["a", "b c"]);
            var p = Assert.Single(starter.Started);
            Assert.Equal(["--flag", "a", "b c"], p.Spec.Args);
            Assert.Equal(folder, p.Spec.WorkingFolder);
            Assert.True(p.Spec.Stdin);
            Assert.True(p.Spec.Env!.ContainsKey("NoDefaultCurrentDirectoryInExePath") && p.Spec.Env["NoDefaultCurrentDirectoryInExePath"] is null);
            p.Say("first");
            p.SayError("oops");
            p.Exit(3);
            for (var i = 0; i < 200 && !job.Done; i++) await Task.Delay(50);
            var (lines, done, exit, errors) = job.Read(0);
            Assert.True(done);
            Assert.Equal(["first"], lines);
            Assert.Equal(3, exit);
            Assert.Contains("oops", errors);

            var slow = runner.Start(PluginStore.Load(folder, Darg.Core.Platform.Adapters.DiskFileStore.Instance), []);
            var q = starter.Started[1];
            Assert.True(runner.Stop(slow.Id));
            Assert.True(q.KilledTree);
            for (var i = 0; i < 200 && !slow.Done; i++) await Task.Delay(50);
            Assert.True(slow.Done);
        }
        finally { try { Directory.Delete(folder, true); } catch (IOException) { } }
    }

    [Fact]
    public async Task The_update_build_runs_dotnet_publish_through_the_starter_and_reports_a_failed_one()
    {
        var repo = Path.Combine(Path.GetTempPath(), "darg-build-0496-" + Guid.NewGuid().ToString("N")[..8]);
        Directory.CreateDirectory(repo);
        try
        {
            var starter = new FakeProcessStarter
            {
                Script = p => { p.Say("src/X.cs(1,1): error CS1002: ; expected"); p.Say("Build FAILED"); p.Exit(1); },
            };
            var shown = new List<string>();
            var error = await Updater.BuildInto(starter, new FakeEnvironment(), DiskFileStore.Instance, repo, Path.Combine(repo, "staging"), shown.Add);
            var spec = Assert.Single(starter.Started).Spec;
            Assert.Equal("dotnet", spec.Program);
            Assert.Equal("publish", spec.Args![0]);
            Assert.Equal(repo, spec.WorkingFolder);
            Assert.Contains("The build failed (exit 1)", error);
            Assert.Contains("CS1002", error);
            Assert.Contains(shown, l => l.Contains("CS1002"));

            var missing = new FakeProcessStarter { StartFails = new System.ComponentModel.Win32Exception("dotnet is not here") };
            Assert.Contains("Couldn't run dotnet", await Updater.BuildInto(missing, new FakeEnvironment(), DiskFileStore.Instance, repo, Path.Combine(repo, "staging")));
        }
        finally { try { Directory.Delete(repo, true); } catch (IOException) { } }
    }
}
