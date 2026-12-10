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

    /// <summary>Waits for the timer's write: generous, since a loaded machine can starve the pool thread it runs on for
    /// seconds (WOR-0403), and it ends as soon as the write lands.</summary>
    static bool Until(Func<bool> done)
    {
        var deadline = DateTime.UtcNow.AddSeconds(60);
        while (!done() && DateTime.UtcNow < deadline) Thread.Sleep(20);
        return done();
    }

    [Fact]
    public void Changes_write_at_once_then_at_most_once_a_period_and_on_flush()
    {
        var period = TimeSpan.FromSeconds(1);
        using var saver = new LastOpenSaver(new LastOpen("a", "Home", null, DateTime.UtcNow), dir, period);
        saver.Note("a", "Home"); // where it started: not a change
        Assert.Equal(0, saver.Writes);
        Assert.False(File.Exists(LastProject.SyncedPath(dir)));
        var burst = System.Diagnostics.Stopwatch.StartNew();
        for (var i = 0; i < 10; i++) saver.Note(i % 2 == 0 ? "b" : "c", "Board");
        var writes = saver.Writes;
        var took = burst.Elapsed; // read after the writes: a stall between the two can only widen the bound (WOR-0429)
        // The first at once, then at most one a period: bound by how long the burst took, not by the clock being kind
        // (WOR-0403: a loaded machine can take a period over ten small writes). A saver writing every change makes 10.
        Assert.InRange(writes, 1, 1 + (int)(took / period));
        // Only when no write came meanwhile (the timer firing after a stall would make it "c"), seen by the count unchanged around the read.
        var seen = LastProject.ReadSynced(dir)?.Project;
        if (writes == 1 && saver.Writes == 1) Assert.Equal("b", seen);
        Assert.Equal(Environment.MachineName, LastProject.ReadSynced(dir)?.Machine);
        Assert.Equal("c", LastProject.ReadHere(dir)?.Project); // this machine's file follows every change
        Assert.True(Until(() => LastProject.ReadSynced(dir)?.Project == "c"), "the last change was never written"); // once the period came round
        Assert.InRange(saver.Writes, writes, writes + 1);
        writes = saver.Writes;
        saver.Note("d", "Reports");
        saver.Flush(); // closing: what waits is written now (or the note itself was, a period having passed)
        Assert.Equal(new[] { "d", "Reports" }, new[] { LastProject.ReadSynced(dir)?.Project, LastProject.ReadSynced(dir)?.Section });
        Assert.Equal(writes + 1, saver.Writes);
        saver.Flush(); // nothing waits
        Assert.Equal(writes + 1, saver.Writes);
    }

    [Fact]
    public void A_write_the_file_refused_is_tried_again_a_period_on()
    {
        LastProject.WriteSynced(new LastOpen("a", "Home", null, DateTime.UtcNow), dir);
        using var saver = new LastOpenSaver(new LastOpen("a", "Home", null, DateTime.UtcNow), dir, TimeSpan.FromMilliseconds(200));
        using (new FileStream(LastProject.SyncedPath(dir), FileMode.Open, FileAccess.Read, FileShare.None)) // held, as a sync round or a scan holds it
        {
            saver.Note("b", "Board");
            Assert.Equal(0, saver.Writes);
        }
        Assert.True(Until(() => LastProject.ReadSynced(dir)?.Project == "b"), "the refused write was never tried again");
        Assert.Equal(1, saver.Writes);
    }
}
