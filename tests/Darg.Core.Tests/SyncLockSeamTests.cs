using Darg.Core.Sync;
using Xunit;

namespace Darg.Core.Tests;

public class SyncLockSeamTests
{
    const string Folder = @"C:\repo\.darg";

    static MemoryFileStore Repo() => new MemoryFileStore().With(Folder + @"\.git", "gitdir: C:/repo/.git/worktrees/darg\n");

    [Fact] public void The_lock_file_is_in_the_worktrees_own_git_folder()
    {
        var f = SyncLock.FileFor(Folder, Repo());
        Assert.Equal(Path.GetFullPath(@"C:\repo\.git\worktrees\darg\" + SyncLock.FileName), Path.GetFullPath(f!));
    }

    [Fact] public void A_second_taker_waits_for_a_live_holder_and_gets_it_once_released()
    {
        var files = Repo();
        var procs = new FakeProcessProbe();
        using var first = SyncLock.Take(Folder, TimeSpan.Zero, files: files, processes: procs);
        Assert.NotNull(first);
        Assert.Null(SyncLock.Take(Folder, TimeSpan.Zero, files: files, processes: procs));
        first!.Dispose();
        using var again = SyncLock.Take(Folder, TimeSpan.Zero, files: files, processes: procs);
        Assert.NotNull(again);
    }

    [Fact] public void A_holder_whose_process_is_gone_is_taken_over_once_old_enough()
    {
        var files = Repo();
        var lockFile = SyncLock.FileFor(Folder, files)!;
        files.With(lockFile, new SyncLock.Holder(7, 1, "old", DateTimeOffset.UtcNow.AddMinutes(-5)).Render());
        var procs = new FakeProcessProbe();
        using var got = SyncLock.Take(Folder, TimeSpan.Zero, TimeSpan.FromMinutes(2), files: files, processes: procs);
        Assert.NotNull(got);
    }

    [Fact] public void A_gone_holder_is_left_alone_until_it_is_old_enough()
    {
        var files = Repo();
        files.With(SyncLock.FileFor(Folder, files)!, new SyncLock.Holder(7, 1, "new", DateTimeOffset.UtcNow).Render());
        Assert.Null(SyncLock.Take(Folder, TimeSpan.Zero, TimeSpan.FromMinutes(2), files: files, processes: new FakeProcessProbe()));
    }

    [Fact] public void A_live_holder_is_never_taken_over_and_a_reused_pid_is_not_live()
    {
        var files = Repo();
        files.With(SyncLock.FileFor(Folder, files)!, new SyncLock.Holder(7, 111_000_000, "x", DateTimeOffset.UtcNow.AddHours(-1)).Render());
        Assert.Null(SyncLock.Take(Folder, TimeSpan.Zero, TimeSpan.FromMinutes(2), files: files, processes: new FakeProcessProbe().Running(7, 111_000_000)));
        Assert.NotNull(SyncLock.Take(Folder, TimeSpan.Zero, TimeSpan.FromMinutes(2), files: files, processes: new FakeProcessProbe().Running(7, 999_000_000_000)));
    }

    [Fact] public async Task The_wait_and_the_takeover_age_run_on_the_given_clock()
    {
        var files = Repo();
        var procs = new FakeProcessProbe();
        var time = new Microsoft.Extensions.Time.Testing.FakeTimeProvider(new DateTimeOffset(2026, 12, 1, 10, 0, 0, TimeSpan.Zero));
        using var first = SyncLock.Take(Folder, TimeSpan.Zero, files: files, processes: procs, time: time);
        Assert.NotNull(first);
        var waiting = Task.Run(() => SyncLock.Take(Folder, TimeSpan.FromSeconds(1), poll: TimeSpan.FromMilliseconds(200), files: files, processes: procs, time: time));
        while (!waiting.IsCompleted) { time.Advance(TimeSpan.FromMilliseconds(200)); await Task.Delay(5); }
        Assert.Null(await waiting);

        var lockFile = SyncLock.FileFor(Folder, files)!;
        first!.Dispose();
        files.With(lockFile, new SyncLock.Holder(7, 1, "old", time.GetLocalNow().AddSeconds(-30)).Render());
        Assert.Null(SyncLock.Take(Folder, TimeSpan.Zero, TimeSpan.FromMinutes(2), files: files, processes: procs, time: time));
        time.Advance(TimeSpan.FromMinutes(3));
        using var taken = SyncLock.Take(Folder, TimeSpan.Zero, TimeSpan.FromMinutes(2), files: files, processes: procs, time: time);
        Assert.NotNull(taken);
        Assert.Contains("taken 2026-12-01T10:03", files.ReadAllText(lockFile).Replace("\r", ""));
    }}
