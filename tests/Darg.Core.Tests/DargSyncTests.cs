using Darg.Core;

namespace Darg.Core.Tests;

/// <summary>DAR-0004: <see cref="DargSync.Round"/> on two clones of a bare remote (<see cref="TwoMachines"/>). Its origin is
/// a local path, which GitHub knows nothing of, so the repo is marked private as the person's override does.</summary>
public sealed class DargSyncTests : SyncTestBase
{
    static DargSyncResult Round(TwoMachines.Side s) => DargSync.Round(s.Repo, markedPrivate: true, machine: s.Mark);

    string Main(TwoMachines.Side s) => s.Git("-C", s.Repo, "rev-parse", "HEAD").Trim() + "|"
        + TwoMachines.Git(s.Repo, "status", "--porcelain").Trim();

    [Fact]
    public void A_card_made_in_one_clone_arrives_in_the_other_after_a_round_in_each()
    {
        var head = Main(Pc);
        Pc.Write(Card1, "made on the PC");
        var pc = Round(Pc);
        Assert.True(pc.Pushed);
        Assert.Equal(SyncKind.Synced, pc.State.Kind);

        var mac = Round(Mac);
        Assert.Equal("made on the PC", Mac.Read(Card1));
        Assert.Contains(Card1, mac.Pulled);
        Assert.Equal(head, Main(Pc));
    }

    [Fact]
    public void Two_orphan_branches_made_offline_merge()
    {
        Mac.Write(TwoMachines.Side.Card("SYN-0002", "Mac card"), "mac");
        Pc.Write(Card1, "pc");
        Round(Pc);
        var mac = Round(Mac);
        Assert.Equal(SyncKind.Synced, mac.State.Kind);
        Round(Pc);
        Assert.Equal("mac", Pc.Read(TwoMachines.Side.Card("SYN-0002", "Mac card")));
        Assert.Equal("pc", Mac.Read(Card1));
    }

    [Fact]
    public void A_conflicting_card_is_reported_and_both_sides_are_kept()
    {
        Pc.Write(Card1, "start");
        Round(Pc); Round(Mac);
        Pc.Write(Card1, "pc");
        Mac.Write(Card1, "mac");
        Round(Pc);
        var mac = Round(Mac);
        Assert.Equal(SyncKind.Conflict, mac.State.Kind);
        Assert.Equal(Card1, Assert.Single(mac.Conflicts).Path);
        Assert.Equal("mac", Mac.Read(SyncConflicts.MineName(Card1)));
    }

    [Fact]
    public void No_remote_commits_only_and_the_main_checkout_is_untouched()
    {
        TwoMachines.Git(Mac.Repo, "remote", "remove", "origin");
        var before = Main(Mac);
        Mac.Write(Card1, "local only");
        var r = Round(Mac);
        Assert.Equal(SyncKind.NoRemote, r.State.Kind);
        Assert.False(r.Pushed);
        Assert.NotEmpty(r.Round.Committed ?? "");
        Assert.Equal("", Mac.Git("status", "--porcelain").Trim());
        Assert.Equal(before, Main(Mac));
        Assert.Contains("no remote", r.Note);
    }

    [Fact]
    public void A_repo_whose_visibility_cant_be_read_commits_only()
    {
        Pc.Write(Card1, "x");
        var r = DargSync.Round(Pc.Repo, machine: Pc.Mark);
        Assert.Equal(SyncKind.NoRemote, r.State.Kind);
        Assert.False(r.Pushed);
        Assert.Contains("committed here only", r.Note);
    }
}
