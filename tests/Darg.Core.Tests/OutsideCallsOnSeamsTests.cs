using Darg.Core.Remote;
using Microsoft.Extensions.Time.Testing;

namespace Darg.Core.Tests;

public sealed class OutsideCallsOnSeamsTests
{
    [Fact]
    public async Task A_preview_answers_when_the_network_does_and_not_when_it_refuses()
    {
        var net = new FakeToolNetwork().Answer("http://localhost:5173/", 200, "<html/>");
        Assert.True(await Preview.Answers("http://localhost:5173/", net));
        Assert.False(await Preview.Answers("http://localhost:1/", net));
    }

    [Fact]
    public void A_preview_is_found_from_the_files_the_store_holds()
    {
        var files = new MemoryFileStore().With(@"R:\repo\package.json", """{ "scripts": { "dev": "vite" }, "devDependencies": { "vite": "1" } }""");
        files.CreateDirectory(@"R:\repo");
        var p = Preview.For(new ProjectConfig { Repos = [@"R:\repo"] }, @"R:\home", files)!;
        Assert.Equal(("npm run dev", "http://localhost:5173/", @"R:\repo"), (p.Command, p.Url, p.Cwd));
        Assert.Null(Preview.For(new ProjectConfig { Repos = [@"R:\gone"] }, @"R:\home", files));
    }

    [Fact]
    public void Draws_port_comes_from_the_environment()
    {
        var env = new FakeEnvironment();
        Assert.Equal("http://127.0.0.1:7331/", ClaudeDraw.Url(env));
        env.Variables["CLAUDE_DRAW_PORT"] = "9000";
        Assert.Equal("http://127.0.0.1:9000/", ClaudeDraw.Url(env));
    }

    [Fact]
    public async Task Draws_state_is_read_through_the_network()
    {
        var env = new FakeEnvironment();
        var net = new FakeToolNetwork().Answer("http://127.0.0.1:7331/state", 200, """{"ok":true,"canvases":2,"sessions":[1]}""");
        var state = await ClaudeDraw.Read(env, net);
        Assert.Equal(2, state!.Canvases);
        Assert.Equal(1, state.Sessions);
        Assert.Null(await ClaudeDraw.Read(env, new FakeToolNetwork()));
    }

    [Fact]
    public async Task A_blank_canvas_says_why_the_daemon_refused()
    {
        var env = new FakeEnvironment();
        var net = new FakeToolNetwork().Answer("http://127.0.0.1:7331/blank", 200, "{}");
        Assert.Null(await ClaudeDraw.Blank(env, net));
        net.Answer("http://127.0.0.1:7331/blank", 409, """{"error":"busy"}""");
        Assert.Equal("busy", await ClaudeDraw.Blank(env, net));
        net.Answer("http://127.0.0.1:7331/blank", 500, "not json");
        Assert.NotNull(await ClaudeDraw.Blank(env, net));
        Assert.NotNull(await ClaudeDraw.Blank(env, new FakeToolNetwork()));
    }

    [Fact]
    public void Draws_daemon_is_found_in_the_skill_folder_else_the_newest_plugin_copy()
    {
        var env = new FakeEnvironment { UserProfileFolder = @"U:\me" };
        var claude = UserHome.Claude(env);
        var files = new MemoryFileStore();
        Assert.Null(ClaudeDraw.DaemonScript(env, files));
        var plugin = Path.Combine(claude, "plugins", "cache", "claude-draw", "1", "server", "daemon.js");
        files.With(plugin, "");
        Assert.Equal(plugin, ClaudeDraw.DaemonScript(env, files));
        var skill = Path.Combine(claude, "skills", "claude-draw", "server", "daemon.js");
        files.With(skill, "");
        Assert.Equal(skill, ClaudeDraw.DaemonScript(env, files));
    }

    [Fact]
    public void The_profiles_file_is_made_from_the_starter_in_the_files_the_store_holds()
    {
        var files = new MemoryFileStore();
        Assert.Equal(3, ModelProfiles.Load(@"I:\inst", files).Profiles.Count);
        Assert.Equal(ModelProfiles.Starter, files.Text(ModelProfiles.FilePath(@"I:\inst")));
        files.WriteAllText(ModelProfiles.FilePath(@"I:\inst"), "## Only\nModel: sonnet\n");
        Assert.Equal("Only", Assert.Single(ModelProfiles.Load(@"I:\inst", files).Profiles).Name);
    }

    [Fact]
    public void The_no_hooks_file_is_checked_again_only_after_the_recheck_time()
    {
        var clock = new FakeTimeProvider(new DateTimeOffset(2026, 12, 27, 9, 0, 0, TimeSpan.Zero));
        var files = new MemoryFileStore();
        var path = ModelProfiles.NoHooksArgs(files, clock)[1];
        Assert.Equal("""{"disableAllHooks": true}""", files.Text(path));
        files.WriteAllText(path, "changed");
        ModelProfiles.NoHooksArgs(files, clock);
        Assert.Equal("changed", files.Text(path));
        clock.Advance(TimeSpan.FromMinutes(11));
        ModelProfiles.NoHooksArgs(files, clock);
        Assert.Equal("""{"disableAllHooks": true}""", files.Text(path));
    }

    [Fact]
    public async Task A_plugin_job_is_forgotten_a_while_after_it_ends_by_the_clock_it_was_given()
    {
        var clock = new FakeTimeProvider(new DateTimeOffset(2026, 12, 27, 9, 0, 0, TimeSpan.Zero));
        var files = new MemoryFileStore()
            .With(@"P:\plug\plugin.json", """{"name": "Echo", "command": "tool"}""").With(@"P:\plug\index.html", "");
        var runner = new PluginRunner(new FakeProcessStarter { Script = p => p.Exit(0) }, files, clock);
        var plugin = PluginStore.Load(@"P:\plug", files);
        var first = runner.Start(plugin, []);
        var until = DateTime.UtcNow.AddSeconds(10);
        while (!first.Done && DateTime.UtcNow < until) await Task.Delay(20);
        Assert.True(first.Done);
        Assert.Equal(clock.GetUtcNow().UtcDateTime, first.Ended);
        runner.Start(plugin, []);
        Assert.NotNull(runner.Find(first.Id));
        clock.Advance(PluginRunner.Keep + TimeSpan.FromSeconds(1));
        runner.Start(plugin, []);
        Assert.Null(runner.Find(first.Id));
    }
}