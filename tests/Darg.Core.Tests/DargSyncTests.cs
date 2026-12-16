using Darg.Core.Platform.Adapters;
using Darg.Core;

namespace Darg.Core.Tests;

/// <summary>DAR-0004: <see cref="DargSync.Round"/> on two clones of a bare remote (<see cref="TwoMachines"/>). Its origin is
/// a local path, which GitHub knows nothing of, so the repo is marked private as the person's override does.</summary>
public sealed class DargSyncTests : SyncTestBase
{
    static DargSyncResult Round(TwoMachines.Side s) => DargSync.Round(DiskFileStore.Instance, Darg.Core.Git.Adapters.HubClis.Real, s.Repo, markedPrivate: true, machine: s.Mark);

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

    // ----- DAR-0005: a mass delete never goes out -----

    string Board => Pc.PathOf("tasks/Main");

    /// <summary>n cards made on the PC's Main board as Darg makes them, committed and pushed.</summary>
    List<string> Cards(int n)
    {
        var files = Enumerable.Range(1, n).Select(i => BoardStore.Create(DiskFileStore.Instance, Board, $"Card {i}").File).ToList();
        Assert.True(Round(Pc).Pushed);
        return files.Select(f => $"tasks/Main/items/{f}").ToList();
    }

    /// <summary>What the remote's branch has under a folder.</summary>
    List<string> RemoteFiles(string folder) =>
        TwoMachines.Git(_m.Remote, "ls-tree", "-r", "--name-only", TwoMachines.Branch, "--", folder)
            .Split('\n', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries).ToList();

    [Fact]
    public void Fifty_cards_deleted_behind_Dargs_back_are_put_back_and_no_deletion_is_committed()
    {
        var cards = Cards(50);
        var head = Pc.Git("rev-parse", "HEAD").Trim();
        foreach (var c in cards) Pc.Delete(c);
        Pc.Write(TwoMachines.Side.Card("SYN-0099", "Made meanwhile"), "a card made as they went");

        var r = Round(Pc);

        Assert.All(cards, c => Assert.True(File.Exists(Pc.PathOf(c)), $"{c} wasn't put back"));
        Assert.Equal(50, r.Round.Restored.Count);
        Assert.Equal(50, r.State.Restored);
        Assert.Contains("put back 50 deleted files", r.State.Text);
        Assert.Equal("Darg: 1 new card", r.Round.Committed); // the rest of the round still went
        Assert.Equal("", Pc.Git("log", "--diff-filter=D", "--name-only", "--format=", $"{head}..HEAD").Trim());
        Assert.Equal(51, RemoteFiles("tasks/Main/items").Count);
        Assert.Equal("", Pc.Git("status", "--porcelain").Trim());
    }

    [Fact]
    public void A_whole_board_folder_deleted_behind_Dargs_back_comes_back_though_it_held_few_files()
    {
        var other = Pc.PathOf("tasks/Other");
        Directory.CreateDirectory(other);
        File.WriteAllText(Path.Combine(other, "board.json"), "{ \"prefix\": \"OTH\" }\n");
        BoardStore.Create(DiskFileStore.Instance, other, "One");
        BoardStore.Create(DiskFileStore.Instance, other, "Two");
        Round(Pc);

        Directory.Delete(other, recursive: true);
        var r = Round(Pc);

        Assert.Equal(3, r.Round.Restored.Count);
        Assert.Equal(2, BoardStore.ReadCards(DiskFileStore.Instance, other).Count);
        Assert.Equal(3, RemoteFiles("tasks/Other").Count);
    }

    [Fact]
    public void A_few_files_deleted_by_hand_still_commit()
    {
        var cards = Cards(5);
        foreach (var c in cards.Take(3)) Pc.Delete(c);
        var r = Round(Pc);
        Assert.Empty(r.Round.Restored);
        Assert.Equal("Darg: 3 cards deleted", r.Round.Committed);
        Assert.Equal(2, RemoteFiles("tasks/Main/items").Count);
    }

    [Fact]
    public void Cards_deleted_through_the_board_commit_their_deletion()
    {
        var cards = Cards(15);
        foreach (var id in BoardStore.ReadCards(DiskFileStore.Instance, Board).Take(12).Select(c => c.Id).ToList()) BoardStore.Delete(DiskFileStore.Instance, Board, id);

        var r = Round(Pc);

        Assert.Empty(r.Round.Restored);
        Assert.Equal(3, RemoteFiles("tasks/Main/items").Count);
        Assert.Equal(12, RemoteFiles("tasks/Main/.deleted").Count);
        Assert.Equal(12, cards.Count(c => !File.Exists(Pc.PathOf(c))));
    }

    [Fact]
    public void Archived_reports_commit_their_move()
    {
        var reports = Pc.PathOf("reports");
        for (var i = 1; i <= 15; i++)
            Pc.Write($"reports/20261201-12{i:00}-SYN-{i:0000}.md", $"---\nstatus: done\ncard: SYN-{i:0000}\ntitle: report {i}\ndate: 2026-12-01 12:{i:00}\nread: true\n---\n\n## Done\nx\n");
        Round(Pc);

        Assert.Equal(15, ReportArchive.Archive(reports, "Main", ReportStore.List(reports, DiskFileStore.Instance), DiskFileStore.Instance));
        var r = Round(Pc);

        Assert.Empty(r.Round.Restored);
        Assert.Empty(ReportStore.List(reports, DiskFileStore.Instance));
        Assert.Equal(15, RemoteFiles("reports/archive").Count);
        Assert.Equal(15, RemoteFiles("reports").Count); // only the archived copies
    }

    [Fact]
    public void Forgotten_agents_folders_commit_their_deletion()
    {
        var store = Pc.PathOf("agents");
        for (var i = 0; i < 12; i++) AgentStore.Save(store, new AgentRecord { Id = $"a{i:00}", Cwd = Pc.Repo });
        AgentStore.Flush();
        Round(Pc);
        Assert.True(RemoteFiles("agents").Count >= 12);

        for (var i = 0; i < 12; i++) AgentStore.Delete(store, $"a{i:00}");
        AgentStore.Flush(); // each delete may outlast Delete's wait on a loaded machine, and the round must see it gone (WOR-0364)
        var r = Round(Pc);

        Assert.Empty(r.Round.Restored);
        Assert.Empty(RemoteFiles("agents"));
        Assert.False(Directory.Exists(AgentStore.AgentFolder(store, "a00")));
    }

    [Fact]
    public void Files_Darg_marks_as_going_commit_and_the_same_deleted_unmarked_come_back()
    {
        var cards = Cards(24);
        var marked = cards.Take(12).ToList();
        DargSync.Deleting(marked.Select(Pc.PathOf));
        foreach (var c in cards) Pc.Delete(c);

        var r = Round(Pc);

        Assert.Equal(cards.Skip(12).Order(), r.Round.Restored.Order());
        Assert.All(marked, c => Assert.False(File.Exists(Pc.PathOf(c))));
        Assert.Equal(12, RemoteFiles("tasks/Main/items").Count);
    }

    [Fact]
    public void A_repo_whose_visibility_cant_be_read_commits_only()
    {
        Pc.Write(Card1, "x");
        var r = DargSync.Round(DiskFileStore.Instance, Darg.Core.Git.Adapters.HubClis.Real, Pc.Repo, machine: Pc.Mark);
        Assert.Equal(SyncKind.NoRemote, r.State.Kind);
        Assert.False(r.Pushed);
        Assert.Contains("committed here only", r.Note);
    }
}
