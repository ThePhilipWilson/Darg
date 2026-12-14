namespace Darg.Core.Tests;

/// <summary>WOR-0533 (after WOR-0511): the disk's file store is chosen once, where the app is composed, and handed to what
/// needs it as a required parameter. A store that reaches for <c>DiskFileStore.Instance</c> itself is the optional
/// parameter with a disk default again (a test then can't tell it touches the disk), so no file under src names it
/// but the adapter and the two composition roots. <see cref="StillToMove"/> is the files not yet moved over (the other
/// stores' follow-up cards): it may only shrink, and a file that has been moved must come off it.</summary>
public class FileStoreCompositionTests
{
    static readonly string[] Allowed = ["DiskFileStore.cs", "Program.cs", "App.axaml.cs"];

    /// <summary>Files that still default to the disk; take each out as its store is made to require the file store.</summary>
    static readonly string[] StillToMove =
    [
        "Board.cs", "CardDecision.cs", "CardIndex.cs", "CardQueue.cs", "CardStates.cs", "Notes.cs", "PlanNeeds.cs",
        "Planner.cs", "PlanRefs.cs", "Plans.cs", "Reports.cs", "StoryBoards.cs",
    ];

    static Dictionary<string, int> Naming()
    {
        var d = new DirectoryInfo(AppContext.BaseDirectory);
        while (d is not null && !File.Exists(Path.Combine(d.FullName, "Darg.sln"))) d = d.Parent;
        Assert.NotNull(d);
        var sep = Path.DirectorySeparatorChar;
        var named = new Dictionary<string, int>();
        foreach (var f in Directory.EnumerateFiles(Path.Combine(d!.FullName, "src"), "*.cs", SearchOption.AllDirectories)
                     .Where(f => !f.Contains($"{sep}obj{sep}") && !f.Contains($"{sep}bin{sep}")))
        {
            // a comment saying what the old default was isn't a use
            var uses = File.ReadLines(f).Count(l => l.Contains("DiskFileStore.Instance") && !l.TrimStart().StartsWith("//", StringComparison.Ordinal));
            if (uses > 0) named[Path.GetFileName(f)] = uses;
        }
        return named;
    }

    [Fact]
    public void Only_the_adapter_and_the_composition_roots_name_the_disk_store()
    {
        var stray = Naming().Keys.Where(k => !Allowed.Contains(k) && !StillToMove.Contains(k)).Order().ToList();
        Assert.True(stray.Count == 0, "These reach for DiskFileStore.Instance themselves: take the file store as a required parameter instead: " + string.Join(", ", stray));
    }

    [Fact]
    public void A_file_that_has_moved_comes_off_the_still_to_move_list()
    {
        var named = Naming();
        var moved = StillToMove.Where(k => !named.ContainsKey(k)).ToList();
        Assert.True(moved.Count == 0, "These no longer name DiskFileStore.Instance: take them out of StillToMove: " + string.Join(", ", moved));
    }

    [Fact]
    public void The_seventeen_small_stores_take_the_file_store_from_their_caller()
    {
        var named = Naming();
        string[] small =
        [
            "ArchivedBoards.cs", "ColumnWidths.cs", "ContextFiles.cs", "DefaultContext.cs", "DocLinks.cs", "CloneLocation.cs",
            "MissingRepos.cs", "Mistakes.cs", "Pictures.cs", "ProjectHome.cs", "ReadViews.cs", "CardLinks.cs", "CardImprover.cs",
            "CutOffTurn.cs", "ImagePaths.cs", "MessageImages.cs", "NewInAttention.cs",
        ];
        Assert.Empty(small.Where(named.ContainsKey));
    }
}
