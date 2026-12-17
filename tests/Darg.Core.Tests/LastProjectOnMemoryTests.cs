using Darg.Core.Projects;

namespace Darg.Core.Tests;

/// <summary>LastProject and its saver on a store with no disk and a clock the test moves (WOR-0545).</summary>
public class LastProjectOnMemoryTests
{
    const string Home = @"C:\inst";

    [Fact]
    public void A_place_written_here_reads_back_with_its_section()
    {
        var files = new MemoryFileStore();
        LastProject.WritePlace(files, "alpha", "Board", Home);
        var read = LastProject.ReadHere(files, Home)!;
        Assert.Equal("alpha", read.Project);
        Assert.Equal("Board", read.Section);
        Assert.Null(LastProject.ReadHere(new MemoryFileStore(), Home));
    }

    [Fact]
    public void The_synced_place_round_trips_and_leaves_no_temp_file()
    {
        var files = new MemoryFileStore();
        var at = new DateTime(2026, 12, 1, 9, 0, 0, DateTimeKind.Utc);
        Assert.True(LastProject.WriteSynced(files, new LastOpen("b", "Docs", "Mac", at), Home));
        var read = LastProject.ReadSynced(files, Home)!;
        Assert.Equal(("b", "Docs", "Mac", at), (read.Project, read.Section, read.Machine, read.At));
        Assert.DoesNotContain(files.Paths, p => p.EndsWith(".tmp"));
    }

    [Fact]
    public void The_saver_writes_the_first_change_at_once_and_holds_later_ones_until_the_time_comes_round()
    {
        var files = new MemoryFileStore();
        var clock = new Microsoft.Extensions.Time.Testing.FakeTimeProvider(new DateTimeOffset(2026, 12, 1, 9, 0, 0, TimeSpan.Zero));
        using var saver = new LastOpenSaver(files, clock, null, Home, "PC", TimeSpan.FromSeconds(30));
        saver.Note("a", "Home");
        Assert.Equal(1, saver.Writes);
        saver.Note("b", "Board");
        Assert.Equal(1, saver.Writes);
        Assert.Equal("b", LastProject.ReadHere(files, Home)!.Project); // this machine's own file follows every change
        Assert.Equal("a", LastProject.ReadSynced(files, Home)!.Project);
        clock.Advance(TimeSpan.FromSeconds(31)); // the timer, on the test's clock, writes what waited
        Assert.Equal(2, saver.Writes);
        Assert.Equal("b", LastProject.ReadSynced(files, Home)!.Project);
    }
}
