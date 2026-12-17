using Darg.Core;

namespace Darg.Core.Tests;

[Collection(Alone)]
public sealed class AgentStoreStarvedPoolTests : IDisposable
{
    public const string Alone = "AgentStoreStarvedPoolTests alone";

    readonly string _dir = Directory.CreateTempSubdirectory("wb-agents-starved-").FullName;

    [Fact]
    public void A_background_save_is_written_while_the_pool_is_full()
    {
        var release = new ManualResetEventSlim();
        var blockers = ThreadPool.ThreadCount + 200;
        for (var i = 0; i < blockers; i++)
            ThreadPool.UnsafeQueueUserWorkItem<object?>(_ => release.Wait(TimeSpan.FromSeconds(60)), null, preferLocal: false);
        bool written;
        try
        {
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
