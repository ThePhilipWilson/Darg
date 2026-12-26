using Darg.Core;

namespace Darg.Core.Tests;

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
    public void A_lock_git_could_not_unlink_is_named_as_held_by_another_program()
    {
        Pc.Write(Card, "a card");
        var git = new FaultyGit().Fail("commit", 1, 128,
            "warning: unable to unlink 'x/index.lock': Permission denied\nfatal: Unable to create 'x/index.lock': File exists.");

        var r = Pc.Round(with: q => q with { Git = git });

        Assert.Equal(SyncKind.CantPush, r.State.Kind);
        Assert.Contains(GitLockCause.Held, r.State.Text);
    }

    [Fact]
    public void Git_for_Windows_unlink_prompt_is_named_when_it_left_the_lock()
    {
        Pc.Write(Card, "a card");
        var git = new FaultyGit().Fail("commit", 1, 128,
            "Unlink of file 'x/index.lock' failed. Should I try again? (y/n)");

        var r = Pc.Round(with: q => q with { Git = git });

        Assert.Equal(SyncKind.CantPush, r.State.Kind);
        Assert.Contains(GitLockCause.Prompt, r.State.Text);
    }

    [Fact]
    public void A_lock_that_could_not_be_deleted_after_the_kill_is_named()
    {
        if (!OperatingSystem.IsWindows()) return;
        Pc.Write(Card, "a card");
        FileStream? holder = null;
        var git = new FaultyGit().Hang("commit", 1, before: () => holder = new FileStream(IndexLock, FileMode.Create, FileAccess.ReadWrite, FileShare.None));
        try
        {
            var r = Pc.Round(with: q => q with { Git = git });

            Assert.Equal(SyncKind.CantPush, r.State.Kind);
            Assert.Contains("took too long", r.State.Text);
            Assert.Contains("couldn't delete index.lock", r.State.Text);
        }
        finally { holder?.Dispose(); }
    }

    [Fact]
    public void A_git_commit_ended_for_taking_too_long_takes_its_index_lock_with_it()
    {
        Pc.Write(Card, "a card");
        var hung = false;
        var git = new FaultyGit().Hang("commit", 1, before: () => { File.WriteAllText(IndexLock, ""); hung = true; });
        Lock("index.lock", TimeSpan.FromMinutes(10));

        SyncResult r;
        r = Pc.Round(with: q => q with { Git = git });

        Assert.Equal(SyncKind.CantPush, r.State.Kind);
        Assert.Contains("git took too long", r.State.Text);
        Assert.True(hung, "the fake git never hung, so this tested nothing");
        Assert.False(File.Exists(IndexLock), "the ended git's index.lock is still there, refusing every round after");

        var next = Pc.Round();
        Assert.Equal(SyncKind.Synced, next.State.Kind);
        Assert.NotNull(_m.OnRemote(Card));
    }
}
