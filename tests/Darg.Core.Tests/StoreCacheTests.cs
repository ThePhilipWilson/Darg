using Darg.Core;

namespace Darg.Core.Tests;

/// <summary>WOR-0320: following a store folder reads again only a record file that changed and that Darg didn't write
/// itself, so an agent's own saves through a turn read no other agent's file back.</summary>
[Collection(AgentStoreHooks.Name)] // WOR-0431: SaveLater + Flush share the one static writer a hook test holds
public sealed class StoreCacheTests : IDisposable
{
    readonly string _dir = Path.Combine(Directory.CreateTempSubdirectory("wb-storecache-").FullName, "agents");
    readonly List<string> _reads = [];
    readonly Action<string> _onRead;

    public StoreCacheTests()
    {
        Directory.CreateDirectory(_dir);
        var mine = Path.GetFullPath(_dir);
        _onRead = f => { if (f.StartsWith(mine, StringComparison.OrdinalIgnoreCase)) lock (_reads) _reads.Add(Path.GetFileName(Path.GetDirectoryName(f))!); };
        AgentStore.OnRead += _onRead;
    }

    public void Dispose()
    {
        AgentStore.OnRead -= _onRead;
        try { Directory.Delete(Path.GetDirectoryName(_dir)!, true); } catch (IOException) { }
    }

    List<string> Reads() { lock (_reads) { var r = _reads.ToList(); _reads.Clear(); return r; } }

    static AgentRecord Rec(string id, string name, int minute) =>
        new() { Id = id, Name = name, Updated = new DateTime(2026, 12, 6, 10, minute, 0), Items = [new() { Kind = "text", Text = name }] };

    [Fact]
    public void A_first_read_parses_each_file_and_a_second_with_nothing_changed_parses_none()
    {
        // written by hand, as a pull would: not Darg's own saves
        foreach (var id in new[] { "a", "b", "c" }) WriteOutside(id, "agent " + id, 1);
        var cache = new StoreCache();
        Assert.Equal(3, AgentStore.List(_dir, cache: cache).Count);
        Assert.Equal(["a", "b", "c"], Reads().Order());
        var again = AgentStore.List(_dir, cache: cache);
        Assert.Equal(3, again.Count);
        Assert.Empty(Reads());
        again[0].Name = "changed by a caller"; // a copy: the cache keeps what the file says
        Assert.DoesNotContain(AgentStore.List(_dir, cache: cache), r => r.Name == "changed by a caller");
    }

    [Fact]
    public void Darg_saving_one_agent_many_times_reads_no_file_back()
    {
        foreach (var id in new[] { "a", "b", "c" }) AgentStore.Save(_dir, Rec(id, "agent " + id, 1));
        var cache = new StoreCache();
        AgentStore.List(_dir, cache: cache);
        Reads();
        for (var i = 2; i < 7; i++) // a turn's saves, through both ways of saving
        {
            if (i % 2 == 0) AgentStore.Save(_dir, Rec("a", "turn " + i, i));
            else { AgentStore.SaveLater(_dir, Rec("a", "turn " + i, i)); AgentStore.Flush(); }
            var list = AgentStore.List(_dir, cache: cache);
            Assert.Equal("turn " + i, list.Single(r => r.Id == "a").Name);
        }
        Assert.Empty(Reads());
    }

    [Fact]
    public void A_change_from_outside_reads_that_file_alone_and_a_deleted_one_leaves()
    {
        foreach (var id in new[] { "a", "b", "c" }) AgentStore.Save(_dir, Rec(id, "agent " + id, 1));
        var cache = new StoreCache();
        AgentStore.List(_dir, cache: cache);
        Reads();

        AgentStore.Save(_dir, Rec("b", "saved here", 2));
        WriteOutside("b", "another machine's, much longer than before", 3); // after Darg's own save: the file isn't that save now
        var list = AgentStore.List(_dir, cache: cache);
        Assert.Equal("another machine's, much longer than before", list.Single(r => r.Id == "b").Name);
        Assert.Equal(["b"], Reads());

        Directory.Delete(AgentStore.AgentFolder(_dir, "c"), true);
        Assert.Equal(["a", "b"], AgentStore.List(_dir, cache: cache).Select(r => r.Id).Order());
        Assert.Empty(Reads());
        WriteOutside("c", "back again", 4); // the same id arriving again is read, not taken from what was cached
        Assert.Equal("back again", AgentStore.List(_dir, cache: cache).Single(r => r.Id == "c").Name);
        Assert.Equal(["c"], Reads());
    }

    void WriteOutside(string id, string name, int minute)
    {
        var dir = AgentStore.AgentFolder(_dir, id);
        Directory.CreateDirectory(dir);
        var file = Path.Combine(dir, AgentStore.AgentFile);
        File.WriteAllText(file, $$"""{ "id": "{{id}}", "name": "{{name}}", "updated": "2026-12-06T10:{{minute:00}}:00" }""");
        // a time of its own, whatever the clock's resolution, and settled (CardFileCache.Racy past), as a pull's file is by the next read
        File.SetLastWriteTimeUtc(file, DateTime.UtcNow.AddSeconds(-60 + minute));
    }

    [Fact]
    public void A_rewrite_in_the_same_timestamp_tick_keeping_the_size_is_still_read()
    {
        // another machine's write and then its next, the same size, both stamped with one time (a coarse clock's tick)
        var file = Path.Combine(AgentStore.AgentFolder(_dir, "a"), AgentStore.AgentFile);
        var tick = DateTime.UtcNow;
        WriteOutside("a", "turn 5", 1);
        File.SetLastWriteTimeUtc(file, tick);
        var cache = new StoreCache();
        Assert.Equal("turn 5", AgentStore.List(_dir, cache: cache).Single().Name);
        WriteOutside("a", "turn 6", 1);
        File.SetLastWriteTimeUtc(file, tick);
        Assert.Equal("turn 6", AgentStore.List(_dir, cache: cache).Single().Name); // read just after its write: not trusted yet
        Assert.Equal(["a", "a"], Reads());
        File.SetLastWriteTimeUtc(file, tick.AddMinutes(-1)); // settled now: read once more, then trusted
        AgentStore.List(_dir, cache: cache);
        AgentStore.List(_dir, cache: cache);
        Assert.Equal(["a"], Reads());
    }
}
