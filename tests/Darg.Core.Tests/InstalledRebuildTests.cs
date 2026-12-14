using Darg.Core;

namespace Darg.Core.Tests;

/// <summary>WOR-0260: the live copy rebuilds the installed copy on a schedule, never while it is open or another build of
/// it runs, and never leaves it half-replaced by a failed build.</summary>
public sealed class InstalledRebuildTests : IDisposable
{
    readonly string _dir = Directory.CreateTempSubdirectory("darg-rebuild-").FullName;
    readonly string _repo, _src, _install, _log;
    int _builds;

    public InstalledRebuildTests()
    {
        _repo = Path.Combine(_dir, "repo");
        _src = Directory.CreateDirectory(Path.Combine(_repo, "src", "Darg.Desktop")).FullName;
        File.WriteAllText(Path.Combine(_src, "Darg.Desktop.csproj"), "<Project/>");
        _install = Directory.CreateDirectory(Path.Combine(_dir, "install")).FullName;
        File.WriteAllText(Path.Combine(_install, Updater.SourceFile), _repo);
        File.WriteAllText(Path.Combine(_install, Updater.ExeName), "old exe");
        File.WriteAllText(Path.Combine(_install, "Darg.Desktop.dll"), "old");
        // the web view's data lives in the install folder and must survive a rebuild
        Directory.CreateDirectory(Path.Combine(_install, "Darg.Desktop.exe.WebView2"));
        File.WriteAllText(Path.Combine(_install, "Darg.Desktop.exe.WebView2", "cookies"), "keep");
        Updater.WriteStamp(_install, Updater.SourceStamp(_repo));
        _log = Path.Combine(_dir, "instance", "installed-rebuild.log");
    }

    public void Dispose() { try { Directory.Delete(_dir, true); } catch (IOException) { } }

    /// <summary>Work lands in the repo after the installed copy was built.</summary>
    void RepoMovesOn()
    {
        var file = Path.Combine(_src, "New.cs");
        File.WriteAllText(file, "class New {}");
        File.SetLastWriteTimeUtc(file, DateTime.UtcNow.AddMinutes(1));
    }

    /// <summary>A publish played: the new build's files and its stamp, as Updater.BuildInto leaves them.</summary>
    Task<string?> FakeBuild(string repo, string staging, Action<string>? progress, CancellationToken ct)
    {
        _builds++;
        Directory.CreateDirectory(Path.Combine(staging, "runtimes"));
        File.WriteAllText(Path.Combine(staging, Updater.ExeName), "new exe");
        File.WriteAllText(Path.Combine(staging, "Darg.Desktop.dll"), "new");
        File.WriteAllText(Path.Combine(staging, "runtimes", "native.dll"), "new native");
        Updater.WriteStamp(staging, Updater.SourceStamp(repo));
        return Task.FromResult<string?>(null);
    }

    string Dll => File.ReadAllText(Path.Combine(_install, "Darg.Desktop.dll"));

    [Fact]
    public async Task Rebuilds_an_installed_copy_that_is_behind_and_closed_keeping_its_other_files()
    {
        RepoMovesOn();
        Assert.True(Updater.HasChanges(_repo, _install));

        var r = await InstalledRebuild.Run(_install, _log, _ => false, FakeBuild);

        Assert.Equal(InstalledRebuild.Outcome.Rebuilt, r.Outcome);
        Assert.Equal("new", Dll);
        Assert.Equal("new native", File.ReadAllText(Path.Combine(_install, "runtimes", "native.dll")));
        Assert.Equal("keep", File.ReadAllText(Path.Combine(_install, "Darg.Desktop.exe.WebView2", "cookies")));
        Assert.False(Updater.HasChanges(_repo, _install)); // its stamp came in too
        Assert.False(Directory.Exists(InstalledRebuild.StagingFolder(_install)));
        Assert.Equal(InstalledRebuild.Outcome.Rebuilt, Assert.Single(InstalledRebuild.Read(_log)).Outcome);
    }

    [Fact]
    public async Task Builds_nothing_when_the_installed_copy_has_everything()
    {
        var r = await InstalledRebuild.Run(_install, _log, _ => false, FakeBuild);
        Assert.Equal(InstalledRebuild.Outcome.UpToDate, r.Outcome);
        Assert.Equal(0, _builds);
        Assert.Equal("old", Dll);
    }

    [Fact]
    public async Task Skips_while_the_installed_copy_is_open()
    {
        RepoMovesOn();
        var r = await InstalledRebuild.Run(_install, _log, _ => true, FakeBuild);
        Assert.Equal(InstalledRebuild.Outcome.InUse, r.Outcome);
        Assert.Equal(0, _builds);
        Assert.Equal("old", Dll);
        Assert.Equal(InstalledRebuild.Outcome.InUse, Assert.Single(InstalledRebuild.Read(_log)).Outcome);
    }

    [Fact]
    public async Task Throws_the_build_away_when_the_installed_copy_was_opened_while_it_built()
    {
        RepoMovesOn();
        var looks = 0;
        var r = await InstalledRebuild.Run(_install, _log, _ => looks++ > 0, FakeBuild);
        Assert.Equal(InstalledRebuild.Outcome.InUse, r.Outcome);
        Assert.Equal(1, _builds);
        Assert.Equal("old", Dll);
        Assert.False(Directory.Exists(InstalledRebuild.StagingFolder(_install)));
    }

    [Fact]
    public async Task Skips_while_another_build_of_it_holds_the_lock_and_Update_waits_for_it_too()
    {
        RepoMovesOn();
        using (var held = InstalledRebuild.TryLock(_install))
        {
            Assert.NotNull(held);
            var r = await InstalledRebuild.Run(_install, _log, _ => false, FakeBuild);
            Assert.Equal(InstalledRebuild.Outcome.Busy, r.Outcome);
            Assert.Equal(0, _builds);
            // the installed copy's own ⟳ Update builds under the same lock
            Assert.Contains("Another build of this copy is running", await Updater.Build(new FakeProcessStarter(), _repo, _install));
        }
        var after = await InstalledRebuild.Run(_install, _log, _ => false, FakeBuild);
        Assert.Equal(InstalledRebuild.Outcome.Rebuilt, after.Outcome);
    }

    [Fact]
    public async Task A_failed_build_leaves_the_installed_copy_as_it_was_and_says_why()
    {
        RepoMovesOn();
        var r = await InstalledRebuild.Run(_install, _log, _ => false, (_, _, _, _) => Task.FromResult<string?>("The build failed (exit 1).\nCS1002: ; expected"));
        Assert.Equal(InstalledRebuild.Outcome.Failed, r.Outcome);
        Assert.Contains("CS1002", r.Text);
        Assert.Equal("old", Dll);
        Assert.True(Updater.HasChanges(_repo, _install)); // still behind, so the next look tries again
    }

    [Fact]
    public async Task No_installed_copy_is_said_and_logged()
    {
        var r = await InstalledRebuild.Run(null, _log, _ => false, FakeBuild);
        Assert.Equal(InstalledRebuild.Outcome.NoInstall, r.Outcome);
        Assert.Equal(0, _builds);
    }

    [Fact]
    public void An_installed_copy_whose_exe_is_locked_counts_as_open()
    {
        Assert.False(InstalledRebuild.InUse(_install));
        // a running exe is held this way: others may read it, nobody may write it
        using var running = new FileStream(Path.Combine(_install, Updater.ExeName), FileMode.Open, FileAccess.Read, FileShare.Read);
        Assert.True(InstalledRebuild.InUse(_install));
    }

    [Fact]
    public void The_next_look_comes_an_interval_after_the_last_one_logged_but_not_straight_after_a_start()
    {
        var started = new DateTime(2026, 12, 1, 9, 0, 0);
        Assert.Null(InstalledRebuild.Due(null, started, 0)); // off
        Assert.Equal(started + InstalledRebuild.StartGrace, InstalledRebuild.Due(null, started, 60));

        // a live copy restarted by dotnet watch keeps the schedule from the log, rather than starting it again
        var last = new InstalledRebuild.Result(started.AddMinutes(-30), InstalledRebuild.Outcome.Rebuilt, "");
        Assert.Equal(started.AddMinutes(30), InstalledRebuild.Due(last, started, 60));
        var old = new InstalledRebuild.Result(started.AddHours(-5), InstalledRebuild.Outcome.UpToDate, "");
        Assert.Equal(started + InstalledRebuild.StartGrace, InstalledRebuild.Due(old, started, 60));
    }

    [Fact]
    public void The_log_reads_back_what_was_written_and_keeps_only_the_last_lines()
    {
        var at = new DateTime(2026, 12, 1, 8, 12, 3);
        InstalledRebuild.Append(_log, new(at, InstalledRebuild.Outcome.Failed, "line one\nline two"));
        var back = Assert.Single(InstalledRebuild.Read(_log));
        Assert.Equal(at, back.At);
        Assert.Equal(InstalledRebuild.Outcome.Failed, back.Outcome);
        Assert.Equal("line one line two", back.Text);

        for (var i = 0; i < 250; i++) InstalledRebuild.Append(_log, new(at.AddMinutes(i), InstalledRebuild.Outcome.UpToDate, "x"));
        Assert.Equal(200, InstalledRebuild.Read(_log).Count);
    }
}
