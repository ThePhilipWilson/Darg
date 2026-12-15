using Darg.Core;

namespace Darg.Core.Tests;

/// <summary>One real-disk end-to-end check per feature (WOR-0512): the stores' behaviour is pinned on a <see cref="MemoryFileStore"/>
/// in the feature's own tests; each test here saves, reads back and changes through <see cref="DiskFileStore"/> on a real folder,
/// so the file format and the adapter are still seen working together once.</summary>
public sealed class FileStoreDiskEndToEndTests : IDisposable
{
    readonly string _root = Directory.CreateTempSubdirectory("darg-e2e-").FullName;
    static DiskFileStore Disk => DiskFileStore.Instance;

    [Fact]
    public void Notes_are_saved_listed_archived_and_deleted_on_disk()
    {
        var wall = Path.Combine(_root, "notes");
        var n = NoteStore.Save(wall, new Note("n1", "hello", "Ideas", "yellow", [], "2026-12-01 10:00", ""), Disk);
        Assert.StartsWith("---\ncolumn: Ideas\n", File.ReadAllText(Path.Combine(wall, "n1.md")));
        Assert.Equal("hello", Assert.Single(NoteStore.List(wall, Disk)).Text);
        NoteStore.AddColumn(wall, Disk, "Later");
        Assert.Contains("\"Later\"", File.ReadAllText(Path.Combine(wall, "wall.json")));
        NoteStore.Delete(wall, n.Id, Disk);
        Assert.Empty(NoteStore.List(wall, Disk));
        Assert.True(File.Exists(Path.Combine(wall, ".deleted", "n1.md")));
    }

    [Fact]
    public void A_plan_is_edited_in_place_on_disk()
    {
        var file = Path.Combine(_root, "design", "p.md");
        Directory.CreateDirectory(Path.GetDirectoryName(file)!);
        File.WriteAllText(file, "---\nstatus: agreed\n---\n# P\n\n## Goals\n- a\n");
        Assert.True(PlanStore.SetProperty(file, "status", "dropped", Disk));
        Assert.Equal("---\nstatus: dropped\n---\n# P\n\n## Goals\n- a\n", File.ReadAllText(file));
        Assert.Single(PlanStore.List(Path.GetDirectoryName(file)!, Disk));
    }

    [Fact]
    public void A_report_is_listed_and_marked_read_on_disk()
    {
        var folder = Path.Combine(_root, "reports");
        Directory.CreateDirectory(folder);
        var file = Path.Combine(folder, "20261201-1000-WOR-1.md");
        File.WriteAllText(file, "---\ncard: WOR-1\nstatus: done\ndate: 2026-12-01 10:00\nread: false\n---\n\n## Done\nx\n");
        Assert.False(Assert.Single(ReportStore.List(folder, Disk)).Read);
        ReportStore.SetRead(file, true, Disk);
        Assert.True(Assert.Single(ReportStore.List(folder, Disk)).Read);
        Assert.Contains("read: true", File.ReadAllText(file));
    }

    [Fact]
    public void Flows_are_listed_with_their_starters_on_disk()
    {
        var dir = Path.Combine(_root, "flows");
        Assert.Contains(FlowStore.FullSweepName, FlowStore.List(Disk, dir).Select(f => f.Name));
        Assert.True(File.Exists(Path.Combine(dir, "full-sweep.md")));
    }

    [Fact]
    public void Widths_archived_boards_and_the_mistake_log_are_kept_on_disk()
    {
        ColumnWidths.Save("p", new Dictionary<string, double> { ["Main/c1"] = 400 }, Disk, _root);
        Assert.Equal(400, ColumnWidths.Load("p", Disk, _root)["Main/c1"]);
        Assert.True(File.Exists(ColumnWidths.FileFor("p", _root)));
        Assert.True(ArchivedBoards.Save("p", ["Art"], Disk, _root));
        Assert.Equal(["Art"], ArchivedBoards.Load("p", Disk, _root));
        Assert.True(File.Exists(ArchivedBoards.FileFor("p", _root)));
        var log = MistakeLog.PathFor("p", _root);
        MistakeLog.Ensure(log, "P", Disk);
        Assert.True(File.Exists(log));
        Assert.Empty(MistakeLog.Read(log, Disk));
    }

    public void Dispose() => Directory.Delete(_root, true);
}
