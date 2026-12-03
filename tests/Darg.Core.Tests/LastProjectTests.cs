using Darg.Core;

namespace Darg.Core.Tests;

public class LastProjectTests : IDisposable
{
    readonly string dir = Path.Combine(Path.GetTempPath(), "wb-last-" + Guid.NewGuid().ToString("N"));
    public void Dispose() { try { Directory.Delete(dir, true); } catch (IOException) { } }

    [Fact]
    public void OpensToTheProjectSavedLastElseTheFirst()
    {
        string[] projects = ["site", "alpha", "darg"];
        Assert.Equal("site", LastProject.Pick(projects, p => p, dir)); // nothing saved yet
        LastProject.Write("Darg", dir);
        Assert.Equal("darg", LastProject.Pick(projects, p => p, dir)); // ids ignore case
        LastProject.Write(null, dir); // nothing selected (the tabs being rebuilt) keeps the last one
        Assert.Equal("Darg", LastProject.Read(dir));
        LastProject.Write("gone", dir); // a project since removed falls back to the first
        Assert.Equal("site", LastProject.Pick(projects, p => p, dir));
        Assert.Null(LastProject.Pick(Array.Empty<string>(), p => p, dir));
    }
}

public class LastOpenTests : IDisposable
{
    readonly string dir = Path.Combine(Path.GetTempPath(), "wb-lastopen-" + Guid.NewGuid().ToString("N"));
    public void Dispose() { try { Directory.Delete(dir, true); } catch (IOException) { } }

    [Fact]
    public void A_last_project_file_from_before_has_no_section()
    {
        Directory.CreateDirectory(dir);
        File.WriteAllText(LastProject.FilePath(dir), "darg");
        Assert.Equal(new LastOpen("darg", null, null, File.GetLastWriteTimeUtc(LastProject.FilePath(dir))), LastProject.ReadHere(dir));
        LastProject.WritePlace("darg", "Board", dir);
        Assert.Equal("Board", LastProject.ReadHere(dir)?.Section);
    }

    [Fact]
    public void Coming_back_to_the_place_the_file_holds_stamps_it_now()
    {
        LastProject.WritePlace("here", "Board", dir);
        File.SetLastWriteTimeUtc(LastProject.FilePath(dir), DateTime.UtcNow.AddHours(-2)); // written long ago
        LastProject.WriteSynced(new LastOpen("mac", "Reports", "Mac", DateTime.UtcNow.AddHours(-1)), dir); // the Mac since
        Assert.Equal("mac", LastProject.Newest(dir)?.Project);
        LastProject.WritePlace("here", "Board", dir); // back on this machine's old place: newer than the Mac's now
        Assert.Equal("here", LastProject.Newest(dir)?.Project);
    }

    [Fact]
    public void Start_takes_the_newer_of_this_machine_and_the_synced_file()
    {
        LastProject.WritePlace("here", "Board", dir);
        var written = File.GetLastWriteTimeUtc(LastProject.FilePath(dir));
        LastProject.WriteSynced(new LastOpen("mac", "Reports", "Mac", written.AddMinutes(-5)), dir);
        Assert.Equal("here", LastProject.Newest(dir)?.Project); // the Mac's is older
        LastProject.WriteSynced(new LastOpen("mac", "Reports", "Mac", written.AddMinutes(5)), dir);
        Assert.Equal(new LastOpen("mac", "Reports", "Mac", written.AddMinutes(5)), LastProject.Newest(dir));
        Assert.Equal("mac", LastProject.Read(dir));
        File.WriteAllText(LastProject.SyncedPath(dir), "{ not json");
        Assert.Equal("here", LastProject.Newest(dir)?.Project); // a broken synced file is passed over
    }

    [Fact]
    public void Changes_write_at_once_then_at_most_once_a_period_and_on_flush()
    {
        using var saver = new LastOpenSaver(new LastOpen("a", "Home", null, DateTime.UtcNow), dir, TimeSpan.FromMilliseconds(600));
        saver.Note("a", "Home"); // where it started: not a change
        Assert.Equal(0, saver.Writes);
        Assert.False(File.Exists(LastProject.SyncedPath(dir)));
        for (var i = 0; i < 10; i++) saver.Note(i % 2 == 0 ? "b" : "c", "Board");
        Assert.Equal(1, saver.Writes); // the first at once, the rest wait
        Assert.Equal("b", LastProject.ReadSynced(dir)?.Project);
        Assert.Equal(Environment.MachineName, LastProject.ReadSynced(dir)?.Machine);
        Assert.Equal("c", LastProject.ReadHere(dir)?.Project); // this machine's file follows every change
        var deadline = DateTime.UtcNow.AddSeconds(10);
        while (saver.Writes < 2 && DateTime.UtcNow < deadline) Thread.Sleep(20);
        Assert.Equal(2, saver.Writes); // the last of them, once the period came round
        Assert.Equal("c", LastProject.ReadSynced(dir)?.Project);
        saver.Note("d", "Reports");
        saver.Flush(); // closing: what waits is written now
        Assert.Equal(new[] { "d", "Reports" }, new[] { LastProject.ReadSynced(dir)?.Project, LastProject.ReadSynced(dir)?.Section });
        Assert.Equal(3, saver.Writes);
        saver.Flush(); // nothing waits
        Assert.Equal(3, saver.Writes);
    }
}
