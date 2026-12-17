using Darg.Core;

namespace Darg.Core.Tests;

public sealed class AgentStoreTests : IDisposable
{
    readonly string _dir = Directory.CreateTempSubdirectory("wb-agents-").FullName;

    // WOR-0404: the default Flush wait is 10 s, which a suite loaded by other agents outlasts (the writer's thread is slow to be scheduled)
    static readonly TimeSpan Patient = TimeSpan.FromMinutes(2);

    [Fact]
    public void An_agents_purpose_is_saved_and_an_older_save_has_none()
    {
        AgentStore.Save(_dir, new AgentRecord { Id = "q", Purpose = AgentPurposes.Qa });
        AgentStore.Save(_dir, new AgentRecord { Id = "old" });
        var list = AgentStore.List(_dir);
        Assert.Equal(AgentPurposes.Qa, list.Single(r => r.Id == "q").Purpose);
        Assert.Null(list.Single(r => r.Id == "old").Purpose);
    }

    [Fact]
    public void A_pick_made_by_hand_is_saved_so_Optimise_tokens_leaves_it_alone_after_a_restart()
    {
        AgentStore.Save(_dir, new AgentRecord { Id = "h", Model = "opus", ModelByHand = true });
        AgentStore.Save(_dir, new AgentRecord { Id = "g", Model = "opus", Effort = "high", EffortByHand = true });
        var list = AgentStore.List(_dir);
        Assert.Equal((true, false), (list.Single(r => r.Id == "h").ModelByHand, list.Single(r => r.Id == "h").EffortByHand));
        Assert.Equal((false, true), (list.Single(r => r.Id == "g").ModelByHand, list.Single(r => r.Id == "g").EffortByHand));
    }

    [Fact]
    public void Saves_lists_newest_first_and_deletes()
    {
        AgentStore.Save(_dir, new AgentRecord { Id = "a", Name = "old", SessionId = "s1", Updated = new DateTime(2026, 11, 1), Items = [new() { Kind = "user", Text = "hi" }] });
        AgentStore.Save(_dir, new AgentRecord { Id = "b", Name = "new", Updated = new DateTime(2026, 11, 16), Args = ["--add-dir", "x"] });
        var list = AgentStore.List(_dir);
        Assert.Equal(["b", "a"], list.Select(r => r.Id));
        Assert.Equal(("s1", "hi"), (list[1].SessionId, list[1].Items[0].Text));
        Assert.Equal(["--add-dir", "x"], list[0].Args);
        AgentStore.Delete(_dir, "a");
        // Delete returns before its folder delete lands (WOR-0373), and on a machine loaded with other suites that can take
        // a while (WOR-0356), so what's asserted is that it goes
        Eventually(() => AgentStore.List(_dir).Count == 1, "the deleted agent to leave the list");
        Assert.Single(AgentStore.List(_dir));
        Assert.Empty(Directory.GetFiles(_dir, "*.tmp", SearchOption.AllDirectories));
    }

    [Fact] // AGE-0003: a folder per agent, so forgetting one deletes one folder, whatever else it came to hold
    public void Each_agent_has_a_folder_and_deleting_it_removes_the_folder()
    {
        AgentStore.Save(_dir, new AgentRecord { Id = "a" });
        AgentStore.Save(_dir, new AgentRecord { Id = "b" });
        Assert.Equal(Path.Combine(_dir, "a", "agent.json"), AgentStore.PathOf(_dir, "a"));
        Assert.True(File.Exists(Path.Combine(_dir, "a", "agent.json")));
        File.WriteAllText(Path.Combine(AgentStore.AgentFolder(_dir, "a"), "preview.png"), "x");

        AgentStore.Delete(_dir, "a");
        AgentStore.Flush(Patient); // the delete may outlast UiIo.Wait on a loaded machine (WOR-0328)

        Assert.False(Directory.Exists(Path.Combine(_dir, "a")));
        Assert.Equal("b", Assert.Single(AgentStore.List(_dir)).Id);
    }

    [Fact]
    public void A_project_chats_folder_names_its_files_chat_json()
    {
        var instance = Path.Combine(_dir, "inst");
        Directory.CreateDirectory(instance);
        var loose = AgentStore.ChatsFolder(null, instance, TestHome.Folder);
        Assert.Equal(Path.Combine(instance, "synced", "chats"), loose);
        AgentStore.Save(loose, new AgentRecord { Id = "c" });
        Assert.True(File.Exists(Path.Combine(loose, "c", "chat.json")));
        Assert.Equal(Path.Combine(instance, "projects", "nope", "chats"), AgentStore.ChatsFolder("nope", instance, TestHome.Folder));
    }

    [Fact]
    public void A_broken_file_is_skipped()
    {
        Directory.CreateDirectory(AgentStore.AgentFolder(_dir, "bad"));
        File.WriteAllText(AgentStore.PathOf(_dir, "bad"), "{ not json");
        AgentStore.Save(_dir, new AgentRecord { Id = "ok" });
        Assert.Equal("ok", Assert.Single(AgentStore.List(_dir)).Id);
    }

    [Fact]
    public void A_save_in_the_background_is_listed_newest_last_written()
    {
        // a long transcript, as a card agent's is by its last turn
        var items = Enumerable.Range(0, 300).Select(i => new ItemRecord { Kind = "tool", Name = "Read", Result = new string('x', 4000) }).ToList();
        AgentStore.SaveLater(_dir, new AgentRecord { Id = "a", Name = "first", Items = items });
        AgentStore.SaveLater(_dir, new AgentRecord { Id = "a", Name = "second", Items = items });
        AgentStore.SaveLater(_dir, new AgentRecord { Id = "b", Name = "other" });
        var list = AgentStore.List(_dir); // waits for what's waiting
        Assert.Equal("second", list.Single(r => r.Id == "a").Name);
        Assert.Contains(list, r => r.Id == "b");
    }

    [Fact]
    public void A_deleted_agent_isnt_written_back_by_a_save_still_waiting()
    {
        var items = Enumerable.Range(0, 300).Select(i => new ItemRecord { Kind = "tool", Result = new string('x', 4000) }).ToList();
        for (var i = 0; i < 5; i++) AgentStore.SaveLater(_dir, new AgentRecord { Id = $"busy{i}", Items = items });
        AgentStore.SaveLater(_dir, new AgentRecord { Id = "gone", Items = items });
        AgentStore.Delete(_dir, "gone");
        AgentStore.Flush(Patient);
        Assert.False(File.Exists(AgentStore.PathOf(_dir, "gone")));
    }

    [Fact]
    public void List_doesnt_wait_on_a_writer_kept_busy_and_has_the_newest_records()
    {
        var probe = new FakeAgentStoreProbe();
        // WOR-0232: List waited for the background writer, which never finishes while agents keep saving, so it
        // held the UI thread for its full 10 s timeout.
        var items = Enumerable.Range(0, 50).Select(i => new ItemRecord { Kind = "tool", Result = new string('x', 2000) }).ToList();
        // each write slow, as a long transcript's is: the writer never catches up with the saves
        probe.BeforeWrite = path => { if (path.StartsWith(_dir)) Thread.Sleep(30); };
        var stop = false;
        var saved = -1;
        var saver = Task.Run(() =>
        {
            for (var i = 0; !Volatile.Read(ref stop); i++)
            {
                AgentStore.SaveLater(_dir, new AgentRecord { Id = "busy", Name = i.ToString(), Items = items }, probe: probe);
                AgentStore.SaveLater(_dir, new AgentRecord { Id = $"other{i % 3}", Items = items }, probe: probe);
                Volatile.Write(ref saved, i);
                Thread.Sleep(5);
            }
        });
        try
        {
            while (Volatile.Read(ref saved) < 20) Thread.Yield(); // the writer is at it
            AgentStore.List(_dir); // compiled, so the clock times the wait, not the JIT
            AgentStore.SaveLater(_dir, new AgentRecord { Id = "fresh", Name = "newest" }, probe: probe);
            var before = Volatile.Read(ref saved);
            var clock = System.Diagnostics.Stopwatch.StartNew();
            var list = AgentStore.List(_dir);
            clock.Stop();
            Assert.True(clock.ElapsedMilliseconds < 5000, $"List took {clock.ElapsedMilliseconds} ms"); // waiting, it took its 10 s timeout (WOR-0414: not 100 ms, which a loaded machine outran)
            Assert.Equal("newest", list.Single(r => r.Id == "fresh").Name);
            Assert.True(int.Parse(list.Single(r => r.Id == "busy").Name) >= before, "busy's newest save is listed");
            // the folder written another way lists each agent once all the same
            Assert.Single(AgentStore.List(_dir + Path.DirectorySeparatorChar), r => r.Id == "busy");
        }
        finally
        {
            Volatile.Write(ref stop, true);
            saver.Wait();
            probe.Off();
            AgentStore.Flush(Patient);
        }
    }

    [Fact]
    public void Delete_doesnt_wait_for_the_save_being_written_and_that_save_cant_bring_it_back()
    {
        var probe = new FakeAgentStoreProbe();
        using var writing = new ManualResetEventSlim();
        using var release = new ManualResetEventSlim();
        var gone = AgentStore.PathOf(_dir, "gone");
        probe.BeforeWrite = path => { if (path == gone) { writing.Set(); release.Wait(TimeSpan.FromSeconds(30)); } };
        try
        {
            AgentStore.Save(_dir, new AgentRecord { Id = "gone", Name = "on disk" });
            AgentStore.SaveLater(_dir, new AgentRecord { Id = "gone", Name = "being written" }, probe: probe);
            Assert.True(writing.Wait(TimeSpan.FromSeconds(60)), "the writer took it");
            var clock = System.Diagnostics.Stopwatch.StartNew();
            AgentStore.Delete(_dir, "gone", probe: probe);
            clock.Stop();
            // waiting for the save would take the 30 s it's held; anything well short of that is not waiting for it
            // (under 100 ms failed on loaded machines, where the pool alone took 150 ms to start the delete, WOR-0356)
            Assert.True(clock.ElapsedMilliseconds < 5000, $"Delete took {clock.ElapsedMilliseconds} ms");
            Eventually(() => !AgentStore.List(_dir).Any(r => r.Id == "gone"), "the deleted agent to leave the list");
        }
        finally { release.Set(); probe.Off(); } // WOR-0414: off before the events are disposed, or a late writer throws in it
        AgentStore.Flush(TimeSpan.FromSeconds(120)); // the default 10 s is shorter than a delete and a held write can take on a loaded machine (WOR-0328)
        Assert.False(File.Exists(gone), "the save in hand wrote it back");
        Assert.DoesNotContain(AgentStore.List(_dir), r => r.Id == "gone");
    }

    [Fact] // WOR-0373: Delete waited up to UiIo.Wait for the folder, about 300 ms of the UI thread a card start on a busy drive
    public void Delete_never_waits_on_the_folder_and_List_leaves_the_agent_out_until_it_goes()
    {
        var probe = new FakeAgentStoreProbe();
        AgentStore.Save(_dir, new AgentRecord { Id = "warm" });
        AgentStore.Delete(_dir, "warm", probe: probe); // compiled, so the clock times the wait, not the JIT
        AgentStore.Flush(Patient);
        using var release = new ManualResetEventSlim();
        var gone = AgentStore.PathOf(_dir, "slow");
        AgentStore.Save(_dir, new AgentRecord { Id = "slow" });
        AgentStore.Save(_dir, new AgentRecord { Id = "stays" });
        // a folder delete on a busy drive, held until the test lets it go
        using var entered = new ManualResetEventSlim();
        probe.BeforeDelete = p => { if (p == gone) { entered.Set(); release.Wait(TimeSpan.FromSeconds(60)); } };
        // No stopwatch (WOR-0438: a call that waits on nothing can still take over 100 ms under paging). A Delete that waited
        // for the folder would wait UiIo.Wait, so make that long: it then can't return until the hold is let go, which this
        // test does only after Delete has returned.
        var oldWait = UiIo.Wait;
        UiIo.Wait = TimeSpan.FromMinutes(5);
        try
        {
            var delete = Task.Run(() => AgentStore.Delete(_dir, "slow", probe: probe));
            Assert.True(entered.Wait(TimeSpan.FromSeconds(60)), "the folder delete started");
            Assert.True(delete.Wait(TimeSpan.FromSeconds(30)), "Delete returned while the folder delete was still held");
            Assert.False(release.IsSet);
            Assert.True(File.Exists(gone), "the delete is still held");
            Assert.True(AgentStore.IsGoing(_dir, "slow"));
            Assert.Equal("stays", Assert.Single(AgentStore.List(_dir)).Id);
            Assert.Equal("stays", Assert.Single(AgentStore.List(_dir, cache: new StoreCache())).Id);
        }
        finally { release.Set(); probe.Off(); UiIo.Wait = oldWait; }
        AgentStore.Flush(Patient);
        Assert.False(Directory.Exists(Path.GetDirectoryName(gone)), "the folder went");
        Assert.False(AgentStore.IsGoing(_dir, "slow"));
        Assert.Equal("stays", Assert.Single(AgentStore.List(_dir)).Id);
    }

    [Fact] // WOR-0373: saved again while its delete is still going, the save waits for it rather than being deleted by it
    public void A_save_after_a_delete_still_going_stands()
    {
        var probe = new FakeAgentStoreProbe();
        using var release = new ManualResetEventSlim();
        var path = AgentStore.PathOf(_dir, "back");
        AgentStore.Save(_dir, new AgentRecord { Id = "back", Name = "first" });
        probe.BeforeDelete = p => { if (p == path) release.Wait(TimeSpan.FromSeconds(30)); };
        try
        {
            AgentStore.Delete(_dir, "back", probe: probe);
            AgentStore.SaveLater(_dir, new AgentRecord { Id = "back", Name = "again" }, probe: probe);
            Assert.Equal("again", Assert.Single(AgentStore.List(_dir)).Name); // the save waiting is listed
            // time for a writer that didn't wait for the delete to land its save first, which the delete then took
            Thread.Sleep(500);
        }
        finally { release.Set(); probe.Off(); }
        AgentStore.Flush(TimeSpan.FromSeconds(60)); // not 10 s: on a starved machine the writer and the delete's threads can be slow to run
        Assert.True(File.Exists(path), "the delete took the later save");
        Assert.Equal("again", Assert.Single(AgentStore.List(_dir)).Name);
    }

    [Fact] // WOR-0430: the disk refusing a save right after a folder delete (delete-pending, a scanner holding a file) doesn't lose it
    public void A_save_the_disk_refuses_at_first_is_tried_again()
    {
        var probe = new FakeAgentStoreProbe();
        var path = AgentStore.PathOf(_dir, "retry");
        var tries = 0;
        probe.BeforeAttempt = p => { if (p == path && Interlocked.Increment(ref tries) <= 2) throw new UnauthorizedAccessException("delete pending"); };
        try
        {
            AgentStore.SaveLater(_dir, new AgentRecord { Id = "retry", Name = "kept" }, probe: probe);
            AgentStore.Flush(TimeSpan.FromSeconds(60));
        }
        finally { probe.Off(); }
        Assert.True(File.Exists(path), "the save was lost to a refusal the disk gave twice");
        Assert.Equal("kept", Assert.Single(AgentStore.List(_dir)).Name);
    }

    [Fact] // WOR-0328: Delete goes on without a slow folder delete, and Flush (the app closing, a test) came back before it landed
    public void Flush_waits_for_a_delete_that_outlasted_its_wait()
    {
        var probe = new FakeAgentStoreProbe();
        using var deleting = new ManualResetEventSlim();
        var gone = AgentStore.PathOf(_dir, "slow");
        AgentStore.Save(_dir, new AgentRecord { Id = "slow" });
        // a folder delete on a busy drive: longer than Delete waits for it, well within Flush's limit
        probe.BeforeDelete = p => { if (p == gone) { deleting.Set(); Thread.Sleep(1000); } };
        try
        {
            AgentStore.Delete(_dir, "slow", probe: probe);
            Assert.True(deleting.Wait(TimeSpan.FromSeconds(60)), "the delete started");
            Assert.True(Directory.Exists(Path.GetDirectoryName(gone)), "Delete came back before the delete landed, as it should");
            AgentStore.Flush(Patient);
            Assert.False(Directory.Exists(Path.GetDirectoryName(gone)), "Flush came back before the delete landed");
        }
        finally { probe.Off(); }
    }

    [Fact] // WOR-0328: a file in the folder held for a moment (a virus scan of what was just written) doesn't leave the folder behind
    public void Delete_tries_again_when_a_file_in_the_folder_is_held_a_moment()
    {
        var gone = AgentStore.PathOf(_dir, "held");
        AgentStore.Save(_dir, new AgentRecord { Id = "held" });
        var other = Path.Combine(Path.GetDirectoryName(gone)!, "preview.png");
        File.WriteAllText(other, "x");
        var holder = new FileStream(other, FileMode.Open, FileAccess.Read, FileShare.Read); // no delete sharing: the delete fails while open
        try
        {
            AgentStore.Delete(_dir, "held"); // comes back after its short wait, the delete having failed on the held file
            holder.Dispose(); // let go, as a scan finishes: a later try takes the folder
            AgentStore.Flush(Patient);
            Assert.False(Directory.Exists(Path.GetDirectoryName(gone)), "the folder stayed after the file was let go");
        }
        finally { holder.Dispose(); }
    }

    [Fact] // WOR-0328: on a starved pool a Task.Run writer or delete got no thread within Flush's 10 s (PathTokensTests saw no file)
    public void The_writer_and_a_delete_run_on_threads_of_their_own_not_the_pool()
    {
        var probe = new FakeAgentStoreProbe();
        var gone = AgentStore.PathOf(_dir, "gone");
        var saved = AgentStore.PathOf(_dir, "saved");
        AgentStore.Save(_dir, new AgentRecord { Id = "gone" });
        var onPool = new System.Collections.Concurrent.ConcurrentBag<string>();
        var ran = new System.Collections.Concurrent.ConcurrentBag<string>();
        probe.BeforeWrite = p => { if (p == saved) { ran.Add("write"); if (Thread.CurrentThread.IsThreadPoolThread) onPool.Add("write"); } };
        probe.BeforeDelete = p => { if (p == gone) { ran.Add("delete"); if (Thread.CurrentThread.IsThreadPoolThread) onPool.Add("delete"); } };
        try
        {
            AgentStore.SaveLater(_dir, new AgentRecord { Id = "saved" }, probe: probe);
            AgentStore.Delete(_dir, "gone", probe: probe);
            AgentStore.Flush(Patient);
        }
        finally { probe.Off(); }
        Assert.Equal(["delete", "write"], ran.Order());
        Assert.Empty(onPool);
        Assert.True(File.Exists(saved));
        Assert.False(Directory.Exists(Path.GetDirectoryName(gone)));
    }

    [Fact]
    public void Save_now_doesnt_wait_for_the_save_being_written_and_wins_over_it()
    {
        var probe = new FakeAgentStoreProbe();
        using var writing = new ManualResetEventSlim();
        using var release = new ManualResetEventSlim();
        var path = AgentStore.PathOf(_dir, "a");
        probe.BeforeWrite = p => { if (p == path) { writing.Set(); release.Wait(TimeSpan.FromSeconds(30)); } };
        try
        {
            AgentStore.SaveLater(_dir, new AgentRecord { Id = "a", Name = "older" }, probe: probe);
            // WOR-0407: waits on the writer reaching the save, not a time a loaded machine can outlast (it passes at once when not)
            Assert.True(writing.Wait(TimeSpan.FromSeconds(120)), "the writer took it");
            var clock = System.Diagnostics.Stopwatch.StartNew();
            AgentStore.Save(_dir, new AgentRecord { Id = "a", Name = "newer" });
            clock.Stop();
            Assert.True(clock.ElapsedMilliseconds < 5000, $"Save took {clock.ElapsedMilliseconds} ms"); // waiting, it would take the 30 s the write is held (WOR-0414)
            Assert.Equal("newer", AgentStore.List(_dir).Single(r => r.Id == "a").Name);
        }
        finally { release.Set(); probe.Off(); } // WOR-0414: off before the events are disposed, or a late writer throws in it
        AgentStore.Flush(TimeSpan.FromSeconds(120)); // the default 10 s is shorter than a delete and a held write can take on a loaded machine (WOR-0328)
        Assert.Equal("newer", AgentStore.List(_dir).Single(r => r.Id == "a").Name);
    }

    [Fact] // WOR-0349: Agent.Save held the UI thread 327 to 2,280 ms on a busy drive, waiting on the writer's gate
    public void SaveLater_doesnt_wait_while_the_writer_deletes_a_folder()
    {
        var probe = new FakeAgentStoreProbe();
        using var writing = new ManualResetEventSlim();
        using var writeRelease = new ManualResetEventSlim();
        using var deleteRelease = new ManualResetEventSlim();
        using var writerDeleting = new ManualResetEventSlim();
        var gone = AgentStore.PathOf(_dir, "gone");
        var writerThread = -1;
        var onPool = false;
        probe.BeforeWrite = p =>
        {
            if (p != gone) return;
            onPool = Thread.CurrentThread.IsThreadPoolThread;
            Volatile.Write(ref writerThread, Environment.CurrentManagedThreadId);
            writing.Set();
            writeRelease.Wait(TimeSpan.FromSeconds(30));
        };
        // every delete of it is held, as a folder delete on a drive 100% busy is
        probe.BeforeDelete = p =>
        {
            if (p != gone) return;
            if (Environment.CurrentManagedThreadId == Volatile.Read(ref writerThread)) writerDeleting.Set();
            deleteRelease.Wait(TimeSpan.FromSeconds(30));
        };
        try
        {
            AgentStore.SaveLater(_dir, new AgentRecord { Id = "gone" }, probe: probe);
            // WOR-0409: a writer on the pool waited over 10 s for a thread on a loaded machine before it began
            Assert.True(writing.Wait(TimeSpan.FromSeconds(60)), "the writer took it");
            Assert.False(onPool, "the writer runs on a pool thread, which a loaded machine's starved pool keeps waiting");
            AgentStore.Delete(_dir, "gone", probe: probe); // asked for while it is written: the writer deletes it once written
            writeRelease.Set(); // the write lands; the writer then deletes the folder, held
            Assert.True(writerDeleting.Wait(TimeSpan.FromSeconds(60)), "the writer is deleting the folder");

            var clock = System.Diagnostics.Stopwatch.StartNew();
            AgentStore.SaveLater(_dir, new AgentRecord { Id = "other", Name = "saved meanwhile" }, probe: probe);
            clock.Stop();
            // under the gate, it would wait the 30 s the delete is held; 5 s leaves room for a paging machine (WOR-0409)
            Assert.True(clock.ElapsedMilliseconds < 5000, $"SaveLater took {clock.ElapsedMilliseconds} ms");
        }
        finally
        {
            writeRelease.Set();
            deleteRelease.Set();
            probe.Off();
            probe.Off();
            AgentStore.Flush(Patient);
        }
        Assert.Equal("saved meanwhile", AgentStore.List(_dir).Single(r => r.Id == "other").Name);
        Assert.False(File.Exists(gone));
    }

    [Fact] // WOR-0349: the path tokens read instance.json's stamp and whether each repo exists, so the writer works them out
    public void SaveLater_works_out_no_path_tokens_on_the_callers_thread()
    {
        var probe = new FakeAgentStoreProbe();
        var caller = Environment.CurrentManagedThreadId;
        var onCaller = 0;
        using var worked = new ManualResetEventSlim();
        probe.OnTokens = f =>
        {
            if (!f.StartsWith(_dir)) return;
            if (Environment.CurrentManagedThreadId == caller) Interlocked.Increment(ref onCaller);
            worked.Set();
        };
        try
        {
            AgentStore.SaveLater(_dir, new AgentRecord { Id = "a" }, probe: probe);
            Assert.True(worked.Wait(TimeSpan.FromSeconds(60)), "the writer worked the tokens out");
            AgentStore.Flush(Patient);
        }
        finally { probe.Off(); }
        Assert.Equal(0, onCaller);
        Assert.True(File.Exists(AgentStore.PathOf(_dir, "a")));
    }

    [Fact] // WOR-0414: a writer that ended on an exception left its flag set, so no writer ran again and every later save was lost
    public void A_writer_that_throws_hands_over_and_later_saves_are_still_written()
    {
        var probe = new FakeAgentStoreProbe();
        var boom = AgentStore.PathOf(_dir, "boom");
        var thrown = 0;
        probe.BeforeWrite = p => { if (p == boom && Interlocked.Exchange(ref thrown, 1) == 0) throw new ObjectDisposedException("a test's event"); };
        try
        {
            AgentStore.SaveLater(_dir, new AgentRecord { Id = "boom" }, probe: probe);
            AgentStore.Flush(TimeSpan.FromSeconds(60));
            Assert.Equal(1, thrown);
            AgentStore.SaveLater(_dir, new AgentRecord { Id = "after", Name = "written" }, probe: probe);
            AgentStore.Flush(TimeSpan.FromSeconds(60));
        }
        finally { probe.Off(); }
        Assert.True(File.Exists(AgentStore.PathOf(_dir, "after")), "a save after the writer threw was never written");
    }

    public void Dispose()
    {
        // List hands back saves still waiting without writing them, so the writer can be mid-write here: the folder's
        // delete then met its agent.json.tmp (WOR-0364)
        AgentStore.Flush(Patient);
        Directory.Delete(_dir, true);
    }

    static void Eventually(Func<bool> condition, string what)
    {
        var end = DateTime.UtcNow.AddSeconds(10);
        while (!condition())
        {
            Assert.True(DateTime.UtcNow < end, $"Waited 10 s for {what}");
            Thread.Sleep(20);
        }
    }
}
