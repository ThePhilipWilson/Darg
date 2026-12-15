using Darg.Core;
using Xunit;

namespace Darg.Core.Tests;

/// <summary>The card cache, a renumber and the .darg check on a <see cref="MemoryFileStore"/> (WOR-0513): no folder, no disk.</summary>
public class FileStoreHelpersTests
{
    static readonly string Root = Path.Combine(Path.GetTempPath(), "darg-fake-" + Guid.NewGuid().ToString("N"));
    static string P(params string[] parts) => Path.Combine([Root, .. parts]);

    [Fact] public void The_card_cache_opens_a_file_only_when_its_stamp_changes_on_any_store()
    {
        var f = new MemoryFileStore();
        var items = P("board", "items");
        f.WriteAllText(Path.Combine(items, "TST-0001 - One.md"), "# TST-0001: One\n\n- **Status:** Backlog\n");
        var opened = 0;
        Card? Parse(string file) { opened++; return BoardStore.Parse(f.ReadAllText(file), Path.GetFileName(file)); }
        Assert.Single(CardFileCache.Read(f, items, Parse));
        Assert.Single(CardFileCache.Read(f, items, Parse));
        Assert.Equal(1, opened); // the second read opened nothing
        f.WriteAllText(Path.Combine(items, "TST-0001 - One.md"), "# TST-0001: Changed\n\n- **Status:** Backlog\n");
        Assert.Equal("Changed", Assert.Single(CardFileCache.Read(f, items, Parse)).Title);
        Assert.Equal(2, opened);
        Assert.False(Directory.Exists(Root));
    }
    [Fact] public void Two_stores_with_the_same_paths_keep_their_own_cards()
    {
        var a = new MemoryFileStore();
        var b = new MemoryFileStore();
        var folder = P("same");
        BoardStore.CreateBoard(a, P("same-boards"), "X", ["To Do"], "TST");
        a.WriteAllText(Path.Combine(folder, "items", "TST-0001 - A.md"), "# TST-0001: A\n\n- **Status:** Backlog\n");
        b.WriteAllText(Path.Combine(folder, "items", "TST-0001 - B.md"), "# TST-0001: B\n\n- **Status:** Backlog\n");
        Assert.Equal("A", Assert.Single(BoardStore.ReadCards(a, folder)).Title);
        Assert.Equal("B", Assert.Single(BoardStore.ReadCards(b, folder)).Title);
    }

    [Fact] public void A_renumber_runs_wholly_on_the_fake()
    {
        var f = new MemoryFileStore();
        var darg = P("repo", ".darg");
        var board = BoardStore.CreateBoard(f, Path.Combine(darg, "tasks"), "Main", ["To Do"], "TST");
        var card = BoardStore.Create(f, board, "Mover");
        BoardStore.Create(f, board, "Waits");
        BoardStore.SetBlockedBy(f, board, "TST-0002", [card.Id]);
        f.WriteAllText(Path.Combine(darg, "mistakes", "mistake_log.md"), $"saw {card.Id} again\n");

        var done = CardRenumber.Apply(f, new RenumberScope(darg, [], []), card.Id, "TST-0009");

        Assert.Equal("TST-0009", done.To);
        Assert.DoesNotContain(BoardStore.ReadCards(f, board), c => c.Id == "TST-0001");
        Assert.Contains(BoardStore.ReadCards(f, board), c => c.Id == "TST-0009");
        Assert.Equal(["TST-0009"], BoardStore.ReadCards(f, board).First(c => c.Id == "TST-0002").BlockedBy);
        Assert.Equal("saw TST-0009 again\n", f.Text(Path.Combine(darg, "mistakes", "mistake_log.md")));
        Assert.False(Directory.Exists(Root));
    }

    [Fact] public void ApplyOne_renames_one_card_file_on_the_fake()
    {
        var f = new MemoryFileStore();
        var board = BoardStore.CreateBoard(f, P("tasks"), "Main", ["To Do"], "TST");
        var file = Path.Combine(board, "items", "TST-0001 - One.md");
        f.WriteAllText(file, "# TST-0001: One\n\n- **Status:** Backlog\n\n## Description\n\nText.\n");
        var done = CardRenumber.ApplyOne(f, file, "TST-0007");
        Assert.False(f.Exists(file));
        Assert.True(f.Exists(done.File));
        Assert.Contains("TST-0007", f.Text(done.File));
    }

    [Fact] public void A_darg_folder_is_synced_when_it_has_a_git_entry_on_any_store()
    {
        var f = new MemoryFileStore().With(Path.Combine(P("a", ".darg"), ".git"), "gitdir: x");
        Assert.True(ProjectData.IsSynced(f, P("a", ".darg")));
        Assert.False(ProjectData.IsSynced(f, P("b", ".darg")));
    }
}
