using System.Text;
using Darg.Core.Platform.Adapters;
using Microsoft.Extensions.Time.Testing;

namespace Darg.Core.Tests;

// WOR-0571: the clock reads in SyncConflicts, McpServers, ColumnSort, StoreCache and AgentSession are set through a TimeProvider.
public sealed class ClockCoreReadsTests : IDisposable
{
    readonly string _dir = Directory.CreateTempSubdirectory("darg-clock571-").FullName;
    public void Dispose() { try { Directory.Delete(_dir, true); } catch (IOException) { } catch (UnauthorizedAccessException) { } }

    static FakeTimeProvider At(int hour)
    {
        var t = new FakeTimeProvider(new DateTimeOffset(2026, 3, 4, hour, 5, 6, TimeSpan.Zero));
        t.SetLocalTimeZone(TimeZoneInfo.Utc);
        return t;
    }

    [Fact]
    public void A_kept_conflicts_row_is_dated_by_the_given_clock()
    {
        var root = Path.Combine(_dir, ".darg");
        Directory.CreateDirectory(root);
        File.WriteAllText(Path.Combine(root, "n.md"), "markers");
        var row = SyncConflicts.Keep(root, new SyncSides("n.md", SyncSide.Text("mine", null), SyncSide.Text("theirs", null)), clock: At(14))!;
        Assert.Equal(At(14).GetLocalNow(), row.When);
    }

    [Fact]
    public void Mcp_sources_read_the_time_from_the_given_clock()
    {
        var sources = new McpServers.Sources(_dir, Path.Combine(_dir, ".claude.json"), DiskFileStore.Instance, At(8));
        Assert.Equal(At(8).GetUtcNow().UtcDateTime, sources.Now);
    }

    [Theory]
    [InlineData(0, 2)]
    [InlineData(60, 1)]
    public void A_stores_cache_trusts_a_record_only_once_the_given_clock_says_it_has_settled(int minutesAfterWrite, int reads)
    {
        var store = Path.Combine(_dir, "agents");
        AgentStore.Save(store, new AgentRecord { Id = "a", Name = "first" });
        AgentStore.Flush(TimeSpan.FromSeconds(30));
        var file = AgentStore.PathOf(store, "a");
        File.WriteAllText(file, File.ReadAllText(file));
        var seen = 0;
        var probe = new FakeAgentStoreProbe { OnRead = _ => Interlocked.Increment(ref seen) };
        var clock = new FakeTimeProvider(File.GetLastWriteTimeUtc(file) + TimeSpan.FromMinutes(minutesAfterWrite));
        var cache = new StoreCache(probe, clock: clock);
        AgentStore.List(store, probe: probe, cache: cache);
        AgentStore.List(store, probe: probe, cache: cache);
        Assert.Equal(reads, seen);
    }
    [Fact]
    public void A_session_notes_its_start_by_the_given_clock()
    {
        var clock = At(10);
        var launcher = new FakeAgentLauncher();
        var s = AgentSession.Run(new AgentLaunch("fake-claude", null, ["-p"]), launcher: launcher, clock: clock);
        SpinWait.SpinUntil(() => s.StartedAt == clock.GetUtcNow().UtcDateTime, TimeSpan.FromSeconds(30));
        Assert.Equal(clock.GetUtcNow().UtcDateTime, s.StartedAt);
    }
}
