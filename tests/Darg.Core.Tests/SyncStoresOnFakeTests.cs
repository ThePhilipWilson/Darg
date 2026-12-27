namespace Darg.Core.Tests;

public class SyncStoresOnFakeTests
{
    static readonly MachineMark Pc = new("pc", "PC", "windows");
    static readonly MachineMark Mac = new("mac", "Mac", "macos");

    [Fact]
    public void SyncConflicts_keeps_both_sides_in_a_fake_file_store_with_the_clock_given()
    {
        var files = new MemoryFileStore();
        var when = new DateTimeOffset(2026, 12, 27, 9, 0, 0, TimeSpan.Zero);
        var clock = new FixedClock(when);
        var root = Path.Combine(Path.GetTempPath(), "darg-fake-root");

        var row = SyncConflicts.Keep(root, new SyncSides("notes/a.md", SyncSide.Text("mine", Pc), SyncSide.Text("theirs", Mac)), store: files, clock: clock);

        Assert.NotNull(row);
        Assert.Equal(when, row!.When);
        Assert.Equal("theirs", files.Text(Path.Combine(root, "notes", "a.md")));
        Assert.Equal("mine", files.Text(Path.Combine(root, "notes", "a.mine.md")));
        Assert.Single(SyncConflicts.List(root, files));

        Assert.True(SyncConflicts.Settle(root, "notes/a.md", SyncKeep.Mine, files));
        Assert.Equal("mine", files.Text(Path.Combine(root, "notes", "a.md")));
        Assert.Empty(SyncConflicts.List(root, files));
    }

    [Fact]
    public void AgentStore_saves_lists_and_deletes_through_a_fake_file_store()
    {
        var files = new MemoryFileStore();
        var folder = Path.Combine(Path.GetTempPath(), "darg-fake-agents");
        var record = new AgentRecord { Id = "a1", Name = "one", Cwd = folder, Updated = DateTime.UtcNow };

        AgentStore.Save(folder, record, files: files);

        Assert.Equal("a1", Assert.Single(AgentStore.List(folder, files: files)).Id);
        Assert.Contains(files.Paths, p => p.EndsWith("agent.json", StringComparison.OrdinalIgnoreCase));

        AgentStore.DeleteNow(folder, "a1", files: files);
        AgentStore.Flush();
        Assert.Empty(AgentStore.List(folder, files: files));
    }

    sealed class FixedClock(DateTimeOffset now) : TimeProvider
    {
        public override DateTimeOffset GetUtcNow() => now;
        public override TimeZoneInfo LocalTimeZone => TimeZoneInfo.Utc;
    }
}
