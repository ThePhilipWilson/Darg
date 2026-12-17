using Darg.Core;

namespace Darg.Core.Tests;

public sealed class DargCheckoutTests : SyncTestBase
{
    static readonly string[] Tracked = [.. Enumerable.Range(1, 3).Select(i => TwoMachines.Side.Card($"SYN-000{i}", $"Card {i}"))];
    static readonly string Untracked = TwoMachines.Side.Card("SYN-0004", "Made after that commit");
    static readonly string Another = TwoMachines.Side.Card("SYN-0005", "Deleted by hand");

    string Code(params string[] args) => TwoMachines.Git(Pc.Repo, args);

    void Tonight()
    {
        foreach (var c in Tracked) Pc.Write(c, $"new text of {c}");
        Pc.Write(Untracked, "made since");
        Pc.Write(Another, "another");
        Assert.True(Pc.Round().Pushed);

        var old = Path.Combine(Path.GetDirectoryName(Pc.Repo)!, "old");
        Code("worktree", "add", "-q", "--detach", old, "HEAD");
        File.WriteAllText(Path.Combine(old, "README.md"), "# Proj, theirs\n");
        foreach (var c in Tracked)
        {
            var path = Path.Combine(old, ".darg", c.Replace('/', Path.DirectorySeparatorChar));
            Directory.CreateDirectory(Path.GetDirectoryName(path)!);
            File.WriteAllText(path, $"old text of {c}");
        }
        TwoMachines.Git(old, "add", "-f", "README.md", ".darg/tasks");
        TwoMachines.Git(old, "commit", "-q", "-m", "tracks .darg/tasks");
        TwoMachines.Git(old, "push", "-q", "origin", "HEAD:refs/heads/main");
        Code("worktree", "remove", "--force", old);

        Code("fetch", "-q", "origin");
        Code("branch", "-q", "--set-upstream-to=origin/main");
        File.WriteAllText(Path.Combine(Pc.Repo, "README.md"), "# Proj, mine\n");
        Code("commit", "-q", "-am", "mine");
        File.WriteAllText(Path.Combine(Pc.Repo, "wip.txt"), "half done");
        Code("add", "wip.txt");
    }

    void PullStops()
    {
        var (code, said) = TwoMachines.TryGit(Pc.Repo, "pull", "--rebase", "--autostash");
        Assert.True(code != 0, "the pull was meant to stop on a conflict: " + said);
    }

    void Abort() => Code("rebase", "--abort");

    [Fact]
    public void Git_writes_a_tracking_commits_cards_over_the_darg_worktree_and_deletes_them_when_the_rebase_is_aborted()
    {
        Tonight();
        PullStops();
        foreach (var c in Tracked) Assert.Equal($"old text of {c}", Pc.Read(c));
        Assert.Equal("made since", Pc.Read(Untracked));

        Abort();
        foreach (var c in Tracked) Assert.Null(Pc.Read(c));
        Assert.Equal("made since", Pc.Read(Untracked));
        Assert.Equal("another", Pc.Read(Another));
        Assert.Equal(Tracked.Select(c => " D " + c).Order(),
            Pc.Git("status", "--porcelain", "--no-renames", "-z").Split('\0', StringSplitOptions.RemoveEmptyEntries).Order());
        Assert.Equal("# Proj, mine\n", File.ReadAllText(Path.Combine(Pc.Repo, "README.md")));
        Assert.Equal("A  wip.txt", Code("status", "--porcelain").Trim());
    }

    [Fact]
    public void Git_writes_a_tracking_commits_cards_over_the_darg_worktree_and_deletes_them_on_a_checkout_and_back()
    {
        Tonight();
        Code("checkout", "-q", "origin/main");
        foreach (var c in Tracked) Assert.Equal($"old text of {c}", Pc.Read(c));
        Code("checkout", "-q", "main");
        foreach (var c in Tracked) Assert.Null(Pc.Read(c));
        Assert.Equal("made since", Pc.Read(Untracked));
    }

    [Fact]
    public void A_round_while_the_checkout_is_on_that_commit_syncs_nothing_and_says_why()
    {
        Tonight();
        var before = Pc.Git("rev-parse", "HEAD").Trim();
        PullStops();

        var r = Pc.Round();

        Assert.Equal(SyncKind.CantPush, r.State.Kind);
        Assert.Contains("tracks 3 files in .darg", r.State.Reason);
        Assert.Null(r.Committed);
        Assert.Equal(before, Pc.Git("rev-parse", "HEAD").Trim());
        foreach (var c in Tracked) Assert.Equal($"new text of {c}", _m.OnRemote(c));
    }

    [Fact]
    public void After_the_abort_the_next_round_puts_the_cards_back()
    {
        Tonight();
        PullStops();
        Pc.Round();
        Abort();

        var r = Pc.Round();

        Assert.Equal(Tracked.Order(), r.Restored.Order());
        Assert.Contains("put back 3 deleted files", r.State.Text);
        foreach (var c in Tracked) Assert.Equal($"new text of {c}", Pc.Read(c));
        foreach (var c in Tracked) Assert.Equal($"new text of {c}", _m.OnRemote(c));
        Assert.Equal("", Pc.Git("status", "--porcelain").Trim());

        Mac.Round();
        foreach (var c in Tracked) Assert.Equal($"new text of {c}", Mac.Read(c));
    }

    [Fact]
    public void A_card_deleted_by_hand_that_no_checked_out_commit_tracked_still_goes()
    {
        Tonight();
        PullStops();
        Abort();
        Pc.Delete(Another);

        var r = Pc.Round();

        Assert.Equal(Tracked.Order(), r.Restored.Order());
        Assert.Null(Pc.Read(Another));
        Assert.Null(_m.OnRemote(Another));
        foreach (var c in Tracked) Assert.Equal($"new text of {c}", _m.OnRemote(c));
    }
}
