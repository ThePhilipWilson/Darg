using Darg.Core;

namespace Darg.Core.Tests;

/// <summary>WOR-0407: in a full unit run with commit at 85 to 94%, Save_now_doesnt_wait_for_the_save_being_written ("the
/// writer took it") and A_record_saved_in_the_background_is_tokenised_too (agent.json not there) failed, and passed alone.
/// Both wait on the background writer, which was a pool task: with the pool full, it waited past their 10 s before it
/// even started (WOR-0328 gave it a thread of its own). This holds what that is for: a save written while the pool is
/// full, whatever runs the writer. Runs alone, since it fills the pool on purpose.</summary>
[Collection(Alone)]
public sealed class AgentStoreStarvedPoolTests : IDisposable
{
    public const string Alone = "AgentStoreStarvedPoolTests alone";

    readonly string _dir = Directory.CreateTempSubdirectory("wb-agents-starved-").FullName;

    [Fact]
    public void A_background_save_is_written_while_the_pool_is_full()
    {
        // WOR-0445: not disposed: blockers still queued when the test ends start later and Wait on it (the test host crashed with ObjectDisposedException)
        var release = new ManualResetEventSlim();
        // more blockers than the pool has threads, queued first: a pool task queued after them waits for them all, and the
        // pool adds a thread or two a second, so none is free for seconds, as on a loaded machine
        var blockers = ThreadPool.ThreadCount + 200;
        for (var i = 0; i < blockers; i++)
            ThreadPool.UnsafeQueueUserWorkItem<object?>(_ => release.Wait(TimeSpan.FromSeconds(60)), null, preferLocal: false);
        bool written;
        try
        {
            // from a thread of its own, so nothing it queues lands in a pool thread's local queue
            var saver = new Thread(() =>
            {
                AgentStore.SaveLater(_dir, new AgentRecord { Id = "s", Name = "saved" });
                AgentStore.Flush(TimeSpan.FromSeconds(3));
            });
            saver.Start();
            Assert.True(saver.Join(TimeSpan.FromSeconds(20)), "SaveLater and Flush returned");
            written = File.Exists(AgentStore.PathOf(_dir, "s"));
        }
        finally { release.Set(); }
        Assert.True(written, "the save was written within Flush's wait while the pool was full");
        AgentStore.Flush();
        Assert.Equal("saved", Assert.Single(AgentStore.List(_dir)).Name);
    }

    public void Dispose()
    {
        AgentStore.Flush();
        try { Directory.Delete(_dir, true); } catch (IOException) { }
    }
}

[CollectionDefinition(AgentStoreStarvedPoolTests.Alone, DisableParallelization = true)]
public sealed class AgentStoreStarvedPoolAlone;
