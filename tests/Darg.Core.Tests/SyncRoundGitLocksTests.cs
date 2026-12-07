using Darg.Core;

namespace Darg.Core.Tests;

/// <summary>WOR-0334: a round's <c>git commit</c> on a loaded machine ran past its 60 s, was ended, and left
/// <c>index.lock</c> in the <c>.darg</c> worktree's git folder; every round after failed "Unable to create … index.lock: File
/// exists", so the folder never synced again. A git ended mid-write (by the round, Darg being killed, the PC stopping) leaves
/// its locks: the round that ended it takes them away, and a round holding the sync lock takes away any old enough to be a
/// dead git's. A lock a live git may still hold stays.</summary>
public sealed class SyncRoundGitLocksTests : IDisposable
{
    readonly TwoMachines _m = new();
    readonly string _dir = Directory.CreateTempSubdirectory("darg-gitlocks-").FullName;

    TwoMachines.Side Pc => _m.Pc;
    string GitDir => Path.GetDirectoryName(SyncLock.FileFor(Pc.Darg))!;
    string IndexLock => Path.Combine(GitDir, "index.lock");
    static readonly string Card = TwoMachines.Side.Card("SYN-0001", "Made here");

    public void Dispose()
    {
        _m.Dispose();
        try { Directory.Delete(_dir, recursive: true); } catch (Exception e) when (e is IOException or UnauthorizedAccessException) { }
    }

    void Lock(string name, TimeSpan age)
    {
        var file = Path.Combine(GitDir, name);
        File.WriteAllText(file, "");
        File.SetCreationTimeUtc(file, DateTime.UtcNow - age);
        File.SetLastWriteTimeUtc(file, DateTime.UtcNow - age);
    }

    [Fact]
    public void An_index_lock_a_dead_git_left_is_cleared_and_the_round_goes()
    {
        Pc.Write(Card, "a card");
        Lock("index.lock", TimeSpan.FromMinutes(10));
        Lock("HEAD.lock", TimeSpan.FromMinutes(10));

        var r = Pc.Round();

        Assert.Equal(SyncKind.Synced, r.State.Kind);
        Assert.True(r.Pushed, r.State.Text);
        Assert.False(File.Exists(IndexLock));
        Assert.False(File.Exists(Path.Combine(GitDir, "HEAD.lock")));
        Assert.NotNull(_m.OnRemote(Card));
    }

    [Fact]
    public void A_fresh_index_lock_is_left_for_the_git_that_may_hold_it()
    {
        Pc.Write(Card, "a card");
        Lock("index.lock", TimeSpan.FromSeconds(5));

        var r = Pc.Round();

        Assert.Equal(SyncKind.CantPush, r.State.Kind);
        Assert.Contains("index.lock", r.State.Text);
        Assert.True(File.Exists(IndexLock));
        Assert.Null(_m.OnRemote(Card));
    }

    [Fact]
    public void The_sync_lock_is_never_taken_for_a_git_lock()
    {
        Lock(SyncLock.FileName, TimeSpan.FromHours(1));

        var cleared = SyncRound.ClearGitLocks(Pc.Darg, olderThan: DateTime.MaxValue);

        Assert.Empty(cleared);
        Assert.True(File.Exists(Path.Combine(GitDir, SyncLock.FileName)));
    }

    [Fact]
    public void A_git_commit_ended_for_taking_too_long_takes_its_index_lock_with_it()
    {
        Pc.Write(Card, "a card");
        var git = HangingGit(_dir);
        // an old lock the round clears first: Windows then gives every index.lock made in the next 15 s its creation time
        // (file name tunnelling), as git add's lock already does git commit's, so a lock is told the ended git's by its
        // write time; read by creation time, the hung commit's lock was kept
        Lock("index.lock", TimeSpan.FromMinutes(10));

        SyncResult r;
        // 20 s, not less: under a full suite the fake's Python took over 5 s to start and take the lock
        using (SyncRound.UseGit(git, wait: TimeSpan.FromSeconds(20))) r = Pc.Round();

        Assert.Equal(SyncKind.CantPush, r.State.Kind);
        Assert.Contains("git took too long", r.State.Text);
        Assert.True(File.Exists(Path.Combine(_dir, "hung")), "the fake git never hung, so this tested nothing");
        Assert.False(File.Exists(IndexLock), "the ended git's index.lock is still there, refusing every round after");

        // the next round, git now answering, commits and pushes what the first couldn't
        var next = Pc.Round();
        Assert.Equal(SyncKind.Synced, next.State.Kind);
        Assert.NotNull(_m.OnRemote(Card));
    }

    /// <summary>A git that, on its first <c>commit</c>, takes the index lock as git does and then never answers; anything
    /// else (and later commits) runs the real git.</summary>
    static string HangingGit(string dir)
    {
        var python = Environment.GetEnvironmentVariable("DARG_TEST_PYTHON") ?? (OperatingSystem.IsWindows() ? "python" : "python3");
        var script = Path.Combine(dir, "hanging_git.py");
        File.WriteAllText(script, """
            import os, subprocess, sys, time
            here = os.path.dirname(os.path.abspath(__file__))
            args = sys.argv[1:]
            rest = list(args)
            while rest[:1] == ["-c"]:
                rest = rest[2:]
            hung = os.path.join(here, "hung")
            if rest[:1] == ["commit"] and not os.path.exists(hung):
                # the worktree's git folder from its .git file, with no git started first: the lock is taken at once
                with open(os.path.join(os.getcwd(), ".git")) as f:
                    git_dir = f.read().split("gitdir:", 1)[1].strip()
                if not os.path.isabs(git_dir):
                    git_dir = os.path.join(os.getcwd(), git_dir)
                open(os.path.join(git_dir, "index.lock"), "w").close()
                open(hung, "w").close()
                time.sleep(300)
            sys.exit(subprocess.run(["git"] + args).returncode)
            """);
        if (OperatingSystem.IsWindows())
        {
            var cmd = Path.Combine(dir, "git.cmd");
            File.WriteAllText(cmd, $"@\"{python}\" \"{script}\" %*\r\n");
            return cmd;
        }
        var sh = Path.Combine(dir, "git");
        File.WriteAllText(sh, $"#!/bin/sh\nexec \"{python}\" \"{script}\" \"$@\"\n");
        File.SetUnixFileMode(sh, UnixFileMode.UserRead | UnixFileMode.UserWrite | UnixFileMode.UserExecute);
        return sh;
    }
}
