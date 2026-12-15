using Darg.Core;

namespace Darg.Core.Tests;

public sealed class PreviewTests : IDisposable
{
    readonly string _dir = Directory.CreateTempSubdirectory("wb-preview-").FullName;

    [Theory]
    [InlineData("  ┃ Local    http://localhost:4321/", "http://localhost:4321/")]
    [InlineData("\u001b[32m  ➜  Local:\u001b[39m   \u001b[36mhttp://localhost:\u001b[1m5173\u001b[22m/\u001b[39m", "http://localhost:5173/")]
    [InlineData("Now listening on: http://127.0.0.1:5000.", "http://127.0.0.1:5000")]
    [InlineData("Server running at http://0.0.0.0:8080", "http://localhost:8080")]
    [InlineData("  - Local:        http://[::1]:3000", "http://[::1]:3000")]
    [InlineData("  ┃ Network  use --host to expose", null)]
    [InlineData("see https://docs.astro.build for help", null)]
    public void Reads_the_local_address_a_server_prints(string line, string? url) =>
        Assert.Equal(url, Preview.FirstLocalUrl(line));

    [Fact]
    public void Finds_a_dev_script_and_its_port()
    {
        File.WriteAllText(Path.Combine(_dir, "package.json"), """{ "scripts": { "dev": "astro dev" }, "dependencies": { "astro": "^5.0.0" } }""");
        var p = Preview.Detect(_dir)!;
        Assert.Equal(("npm run dev", "http://localhost:4321/", _dir), (p.Command, p.Url, p.Cwd));
    }

    [Fact]
    public void A_project_without_a_dev_script_has_no_preview()
    {
        File.WriteAllText(Path.Combine(_dir, "package.json"), """{ "scripts": { "build": "tsc" } }""");
        Assert.Null(Preview.For(new ProjectConfig { Repos = [_dir] }, _dir));
    }

    [Fact]
    public void A_set_preview_wins_and_its_folder_is_under_the_repo()
    {
        File.WriteAllText(Path.Combine(_dir, "package.json"), """{ "scripts": { "dev": "vite" } }""");
        var p = Preview.For(new ProjectConfig { Repos = [_dir], Preview = new PreviewConfig { Command = "dotnet watch", Cwd = "web", Url = "http://localhost:5000" } }, _dir)!;
        Assert.Equal(("dotnet watch", Path.Combine(_dir, "web")), (p.Command, p.Cwd));
    }

    public void Dispose() { try { Directory.Delete(_dir, true); } catch (Exception) { } }
}

public sealed class DevServerTests
{
    [Fact]
    public async Task Reads_the_address_and_stopping_ends_everything_it_started()
    {
        if (!OperatingSystem.IsWindows()) return;
        // like npm: a shell that starts another shell that starts the long-running thing
        using var s = new DevServer(new Darg.Core.Platform.Adapters.SystemProcessStarter(), "echo   Local  http://localhost:65000/ && cmd /c ping -n 60 127.0.0.1 >nul", Path.GetTempPath());
        var found = new TaskCompletionSource<string>();
        s.UrlFound += u => found.TrySetResult(u);
        Assert.Same(found.Task, await Task.WhenAny(found.Task, Task.Delay(10000)));
        Assert.Equal("http://localhost:65000/", await found.Task);
        // WOR-0354: only what this server started. Counting every PING started since the test began took in the three
        // that SharedConsoleTests' child process runs alongside (and other suites' copies of this test), which stop
        // rightly left running, so a loaded suite failed with three ids.
        var started = new List<(int Id, string Name)>();
        for (var i = 0; i < 100 && !started.Any(p => p.Name.Equals("PING.EXE", StringComparison.OrdinalIgnoreCase)); i++)
        {
            await Task.Delay(100);
            started = Descendants(s.ProcessId);
        }
        Assert.Contains(started, p => p.Name.Equals("PING.EXE", StringComparison.OrdinalIgnoreCase));
        s.Stop();
        // ended by the job at once, but a loaded machine may take a moment to take them off its list
        var left = started;
        for (var i = 0; i < 50 && left.Count > 0; i++)
        {
            await Task.Delay(100);
            var running = ChildProcesses.Snapshot().Select(p => (p.Id, p.Name)).ToHashSet();
            left = started.Where(running.Contains).ToList();
        }
        Assert.Empty(left);
    }

    /// <summary>The processes under <paramref name="root"/>, by parent id, the root included.</summary>
    static List<(int Id, string Name)> Descendants(int root)
    {
        var snap = ChildProcesses.Snapshot();
        var ids = new HashSet<int> { root };
        for (var grew = true; grew;)
        {
            grew = false;
            foreach (var p in snap)
                if (!ids.Contains(p.Id) && ids.Contains(p.Parent)) grew = ids.Add(p.Id) | true;
        }
        return snap.Where(p => ids.Contains(p.Id)).Select(p => (p.Id, p.Name)).ToList();
    }
}
