using Darg.Core;
using Xunit;

namespace Darg.Core.Tests;

public sealed class SyncRoundGitCountTests : SyncTestBase
{
    static (SyncResult Result, List<string[]> Started) Counting(Func<RecordingGit, SyncResult> round)
    {
        var git = new RecordingGit(Darg.Core.Git.Adapters.ProcessGit.Shared);
        return (round(git), [.. git.Started]);
    }

    static Func<SyncRequest, SyncRequest> Url(TwoMachines.Side side, IGit? git = null)
    {
        var url = side.Git("remote", "get-url", "origin").Trim();
        return q => q with { RemoteUrl = url, Git = git ?? q.Git };
    }

    static string Names(List<string[]> started) =>
        string.Join(", ", started.Select(a => string.Join(' ', a.SkipWhile(x => x.StartsWith('-') || x.Contains('=')).Take(1))));

    [Fact]
    public void A_round_pushing_a_change_with_nothing_new_on_the_remote_starts_no_git_it_needn_t()
    {
        Pc.Write(Card1, "start");
        Pc.Round();
        Mac.Round();
        Pc.Round();
        Pc.Write(Card1, "changed");

        var (r, started) = Counting(g => Pc.Round(Url(Pc, g)));

        Assert.True(r.Pushed);
        Assert.Equal(SyncKind.Synced, r.State.Kind);
        Assert.Equal(0, r.State.Ahead);
        Assert.Equal("Darg: 1 card changed", r.Committed);
        Assert.Equal("changed", _m.OnRemote(Card1));
        Assert.True(started.Count <= 7, $"{started.Count} git processes: {Names(started)}");
        Assert.DoesNotContain(started, a => a.Contains("merge") && !a.Contains("merge-base"));
        Assert.DoesNotContain(started, a => a.Contains("rev-list"));
        Assert.DoesNotContain(started, a => a.Contains("get-url"));
    }

    [Fact]
    public void A_round_with_nothing_to_do_starts_three_git_processes()
    {
        Pc.Write(Card1, "start");
        Pc.Round();

        var (r, started) = Counting(g => Pc.Round(Url(Pc, g)));

        Assert.Equal(SyncKind.Synced, r.State.Kind);
        Assert.Null(r.Committed);
        Assert.False(r.Pushed);
        Assert.True(started.Count <= 3, $"{started.Count} git processes: {Names(started)}");
    }

    [Fact]
    public void A_round_still_pulls_what_the_other_machine_pushed()
    {
        Pc.Write(Card1, "start");
        Pc.Round();
        Mac.Round();
        Pc.Write(Card1, "from the PC");
        Pc.Round();

        var r = Mac.Round();

        Assert.Equal(SyncKind.Synced, r.State.Kind);
        Assert.Equal("from the PC", Mac.Read(Card1));
        Assert.Contains(r.Pulled, p => p.EndsWith(".md", StringComparison.Ordinal));
        Assert.False(r.Pushed);
    }
}

public sealed class RefFilesTests : IDisposable
{
    readonly string _dir = Path.Combine(Path.GetTempPath(), "darg-reffiles-" + Guid.NewGuid().ToString("N"));

    public RefFilesTests()
    {
        Directory.CreateDirectory(_dir);
        Git("init", "-q", "-b", "main");
        Git("config", "user.email", "t@example.com");
        Git("config", "user.name", "t");
    }

    public void Dispose()
    {
        try
        {
            foreach (var f in Directory.EnumerateFiles(_dir, "*", SearchOption.AllDirectories)) File.SetAttributes(f, FileAttributes.Normal);
            Directory.Delete(_dir, true);
        }
        catch (IOException) { }
    }

    string Git(params string[] args) => GitRunner.Default.Run(_dir, args).Output.Trim();

    [Fact]
    public void A_branch_with_no_commit_is_sure_and_missing()
    {
        Assert.Equal(new RefFiles.Answer(true, null), RefFiles.Resolve(_dir, "HEAD"));
    }

    [Fact]
    public void Loose_and_packed_refs_read_as_git_reads_them()
    {
        File.WriteAllText(Path.Combine(_dir, "a.txt"), "a");
        Git("add", "-A");
        Git("commit", "-q", "-m", "one");
        var head = Git("rev-parse", "HEAD");
        Git("update-ref", "refs/remotes/origin/main", "HEAD");

        Assert.Equal(head, RefFiles.Resolve(_dir, "HEAD").Sha);
        Assert.True(RefFiles.Same(_dir, "HEAD", "refs/remotes/origin/main"));

        Git("pack-refs", "--all");
        Assert.False(File.Exists(Path.Combine(_dir, ".git", "refs", "heads", "main")));
        Assert.Equal(head, RefFiles.Resolve(_dir, "HEAD").Sha);
        Assert.True(RefFiles.Same(_dir, "HEAD", "refs/remotes/origin/main"));

        File.WriteAllText(Path.Combine(_dir, "b.txt"), "b");
        Git("add", "-A");
        Git("commit", "-q", "-m", "two");
        Assert.Equal(Git("rev-parse", "HEAD"), RefFiles.Resolve(_dir, "HEAD").Sha);
        Assert.False(RefFiles.Same(_dir, "HEAD", "refs/remotes/origin/main"));
        Assert.Null(RefFiles.Same(_dir, "HEAD", "refs/remotes/origin/gone"));
    }

    [Fact]
    public void A_worktree_reads_its_own_HEAD_and_the_main_checkout_s()
    {
        File.WriteAllText(Path.Combine(_dir, "a.txt"), "a");
        Git("add", "-A");
        Git("commit", "-q", "-m", "one");
        var main = Git("rev-parse", "HEAD");
        var wt = Path.Combine(_dir, "wt");
        Git("worktree", "add", "-q", "--orphan", "-b", "side", wt);

        Assert.Equal(new RefFiles.Answer(true, null), RefFiles.Resolve(wt, "HEAD"));
        Assert.Equal(main, RefFiles.Resolve(wt, "main-worktree/HEAD").Sha);
    }

    [Fact]
    public void Files_it_can_t_read_are_not_sure()
    {
        Assert.False(RefFiles.Resolve(Path.Combine(_dir, "not-a-repo"), "HEAD").Sure);
        Directory.CreateDirectory(Path.Combine(_dir, ".git", "reftable"));
        Assert.False(RefFiles.Resolve(_dir, "HEAD").Sure);
    }
}
