using Darg.Core;
using Microsoft.Extensions.Time.Testing;

namespace Darg.Core.Tests;

// WOR-0580: the store runs on a HeldWriteStore (memory, no real folder), a write is held by the store until the test lets it
// go, and the wait between a refused delete's tries is a FakeTimeProvider the test advances: no sleep, no disk.
public sealed class AgentStoreTests : IDisposable
{
    readonly string _dir = Path.Combine(Path.GetTempPath(), "wb-agents-mem-" + Guid.NewGuid().ToString("N"));
    readonly HeldWriteStore _files = new();

    static readonly TimeSpan Patient = TimeSpan.FromMinutes(2);

    void Save(AgentRecord r) => AgentStore.Save(_dir, r, files: _files);
    void SaveLater(AgentRecord r, FakeAgentStoreProbe? probe = null) => AgentStore.SaveLater(_dir, r, probe: probe, files: _files);
    void Delete(string id, FakeAgentStoreProbe? probe = null) => AgentStore.Delete(_dir, id, probe, _files);
    List<AgentRecord> List(string? folder = null, StoreCache? cache = null) => AgentStore.List(folder ?? _dir, cache: cache, files: _files);
    string Path_(string id) => AgentStore.PathOf(_dir, id);
    bool Has(string id) => _files.HasFile(Path_(id));
    bool Folder(string id) => _files.DirectoryExists(AgentStore.AgentFolder(_dir, id));

    // Advances the fake clock for as long as the task waits on it (a retry's pause), with no real wait.
    static void Pump(Task task, FakeTimeProvider clock)
    {
        while (!task.IsCompleted) { clock.Advance(TimeSpan.FromSeconds(3)); Thread.Yield(); }
        task.GetAwaiter().GetResult();
    }

    [Fact]
    public void An_agents_purpose_is_saved_and_an_older_save_has_none()
    {
        Save(new AgentRecord { Id = "q", Purpose = AgentPurposes.Qa });
        Save(new AgentRecord { Id = "old" });
        var list = List();
        Assert.Equal(AgentPurposes.Qa, list.Single(r => r.Id == "q").Purpose);
        Assert.Null(list.Single(r => r.Id == "old").Purpose);
    }

    [Fact]
    public void A_pick_made_by_hand_is_saved_so_Optimise_tokens_leaves_it_alone_after_a_restart()
    {
        Save(new AgentRecord { Id = "h", Model = "opus", ModelByHand = true });
        Save(new AgentRecord { Id = "g", Model = "opus", Effort = "high", EffortByHand = true });
        var list = List();
        Assert.Equal((true, false), (list.Single(r => r.Id == "h").ModelByHand, list.Single(r => r.Id == "h").EffortByHand));
        Assert.Equal((false, true), (list.Single(r => r.Id == "g").ModelByHand, list.Single(r => r.Id == "g").EffortByHand));
    }

    [Fact]
    public void Saves_lists_newest_first_and_deletes()
    {
        Save(new AgentRecord { Id = "a", Name = "old", SessionId = "s1", Updated = new DateTime(2026, 11, 1), Items = [new() { Kind = "user", Text = "hi" }] });
        Save(new AgentRecord { Id = "b", Name = "new", Updated = new DateTime(2026, 11, 16), Args = ["--add-dir", "x"] });
        var list = List();
        Assert.Equal(["b", "a"], list.Select(r => r.Id));
        Assert.Equal(("s1", "hi"), (list[1].SessionId, list[1].Items[0].Text));
        Assert.Equal(["--add-dir", "x"], list[0].Args);
        Delete("a");
        Assert.True(AgentStore.FlushDeletes(Patient));
        Assert.Single(List());
        Assert.DoesNotContain(_files.Memory.Paths, p => p.EndsWith(".tmp", StringComparison.OrdinalIgnoreCase));
    }

    [Fact]
    public void Each_agent_has_a_folder_and_deleting_it_removes_the_folder()
    {
        Save(new AgentRecord { Id = "a" });
        Save(new AgentRecord { Id = "b" });
        Assert.Equal(Path.Combine(_dir, "a", "agent.json"), Path_("a"));
        Assert.True(Has("a"));
        _files.WriteAllText(Path.Combine(AgentStore.AgentFolder(_dir, "a"), "preview.png"), "x");

        Delete("a");
        AgentStore.Flush(Patient);

        Assert.False(Folder("a"));
        Assert.Equal("b", Assert.Single(List()).Id);
    }

    [Fact]
    public void A_project_chats_folder_names_its_files_chat_json()
    {
        var instance = Path.Combine(_dir, "inst");
        var loose = AgentStore.ChatsFolder(null, instance, TestHome.Folder);
        Assert.Equal(Path.Combine(instance, "synced", "chats"), loose);
        AgentStore.Save(loose, new AgentRecord { Id = "c" }, files: _files);
        Assert.True(_files.HasFile(Path.Combine(loose, "c", "chat.json")));
        Assert.Equal(Path.Combine(instance, "projects", "nope", "chats"), AgentStore.ChatsFolder("nope", instance, TestHome.Folder));
    }

    [Fact]
    public void A_broken_file_is_skipped()
    {
        _files.WriteAllText(Path_("bad"), "{ not json");
        Save(new AgentRecord { Id = "ok" });
        Assert.Equal("ok", Assert.Single(List()).Id);
    }

    [Fact]
    public void A_save_in_the_background_is_listed_newest_last_written()
    {
        var items = Enumerable.Range(0, 300).Select(i => new ItemRecord { Kind = "tool", Name = "Read", Result = new string('x', 4000) }).ToList();
        SaveLater(new AgentRecord { Id = "a", Name = "first", Items = items });
        SaveLater(new AgentRecord { Id = "a", Name = "second", Items = items });
        SaveLater(new AgentRecord { Id = "b", Name = "other" });
        var list = List();
        Assert.Equal("second", list.Single(r => r.Id == "a").Name);
        Assert.Contains(list, r => r.Id == "b");
    }

    [Fact]
    public void A_deleted_agent_isnt_written_back_by_a_save_still_waiting()
    {
        var items = Enumerable.Range(0, 300).Select(i => new ItemRecord { Kind = "tool", Result = new string('x', 4000) }).ToList();
        var hold = _files.HoldWrites(Path_("busy0"));
        for (var i = 0; i < 5; i++) SaveLater(new AgentRecord { Id = $"busy{i}", Items = items });
        Assert.True(hold.WaitEntered(), "the writer took busy0");
        SaveLater(new AgentRecord { Id = "gone", Items = items });
        Delete("gone");
        hold.Release();
        AgentStore.Flush(Patient);
        Assert.False(Has("gone"));
        Assert.Equal(5, List().Count);
    }

    [Fact]
    public void List_doesnt_wait_on_a_writer_kept_busy_and_has_the_newest_records()
    {
        var items = Enumerable.Range(0, 50).Select(i => new ItemRecord { Kind = "tool", Result = new string('x', 2000) }).ToList();
        var hold = _files.HoldWrites(Path_("busy"));
        SaveLater(new AgentRecord { Id = "busy", Name = "0", Items = items });
        Assert.True(hold.WaitEntered(), "the writer took busy and is held in its write");
        for (var i = 1; i <= 20; i++)
        {
            SaveLater(new AgentRecord { Id = "busy", Name = i.ToString(), Items = items });
            SaveLater(new AgentRecord { Id = $"other{i % 3}", Items = items });
        }
        SaveLater(new AgentRecord { Id = "fresh", Name = "newest" });
        try
        {
            var listing = Task.Run(() => (List(), List(_dir + Path.DirectorySeparatorChar)));
            Assert.True(listing.Wait(Patient), "List waited on the held writer");
            var (list, slashed) = listing.Result;
            Assert.Equal("newest", list.Single(r => r.Id == "fresh").Name);
            Assert.Equal("20", list.Single(r => r.Id == "busy").Name);
            Assert.Single(slashed, r => r.Id == "busy");
        }
        finally { hold.Release(); AgentStore.Flush(Patient); }
        Assert.Equal("20", List().Single(r => r.Id == "busy").Name);
    }

    [Fact]
    public void Delete_doesnt_wait_for_the_save_being_written_and_that_save_cant_bring_it_back()
    {
        Save(new AgentRecord { Id = "gone", Name = "on disk" });
        var hold = _files.HoldWrites(Path_("gone"));
        SaveLater(new AgentRecord { Id = "gone", Name = "being written" });
        Assert.True(hold.WaitEntered(), "the writer took it");
        try
        {
            var deleting = Task.Run(() => Delete("gone"));
            Assert.True(deleting.Wait(Patient), "Delete waited for the save in hand");
            Assert.DoesNotContain(List(), r => r.Id == "gone");
        }
        finally { hold.Release(); }
        AgentStore.Flush(Patient);
        Assert.False(Has("gone"), "the save in hand wrote it back");
        Assert.DoesNotContain(List(), r => r.Id == "gone");
    }

    [Fact]
    public void Delete_never_waits_on_the_folder_and_List_leaves_the_agent_out_until_it_goes()
    {
        var probe = new FakeAgentStoreProbe();
        Save(new AgentRecord { Id = "warm" });
        Delete("warm", probe);
        AgentStore.Flush(Patient);
        using var release = new ManualResetEventSlim();
        var gone = Path_("slow");
        Save(new AgentRecord { Id = "slow" });
        Save(new AgentRecord { Id = "stays" });
        using var entered = new ManualResetEventSlim();
        probe.BeforeDelete = p => { if (p == gone) { entered.Set(); release.Wait(Patient); } };
        var oldWait = UiIo.Wait;
        UiIo.Wait = TimeSpan.FromMinutes(5);
        try
        {
            var delete = Task.Run(() => Delete("slow", probe));
            Assert.True(entered.Wait(Patient), "the folder delete started");
            Assert.True(delete.Wait(Patient), "Delete returned while the folder delete was still held");
            Assert.False(release.IsSet);
            Assert.True(Has("slow"), "the delete is still held");
            Assert.True(AgentStore.IsGoing(_dir, "slow"));
            Assert.Equal("stays", Assert.Single(List()).Id);
            Assert.Equal("stays", Assert.Single(AgentStore.List(_dir, cache: new StoreCache(files: _files), files: _files)).Id);
        }
        finally { release.Set(); probe.Off(); UiIo.Wait = oldWait; }
        AgentStore.Flush(Patient);
        Assert.False(Folder("slow"), "the folder went");
        Assert.False(AgentStore.IsGoing(_dir, "slow"));
        Assert.Equal("stays", Assert.Single(List()).Id);
    }

    [Fact]
    public void A_save_after_a_delete_still_going_stands()
    {
        var probe = new FakeAgentStoreProbe();
        using var release = new ManualResetEventSlim();
        using var writerReached = new ManualResetEventSlim();
        var path = Path_("back");
        Save(new AgentRecord { Id = "back", Name = "first" });
        probe.BeforeDelete = p => { if (p == path) release.Wait(Patient); };
        probe.BeforeWrite = p => { if (p == path) writerReached.Set(); };
        try
        {
            Delete("back", probe);
            SaveLater(new AgentRecord { Id = "back", Name = "again" }, probe);
            Assert.Equal("again", Assert.Single(List()).Name);
            Assert.True(writerReached.Wait(Patient), "the writer took the later save while the delete was still going");
        }
        finally { release.Set(); probe.Off(); }
        AgentStore.Flush(Patient);
        Assert.True(Has("back"), "the delete took the later save");
        Assert.Equal("again", Assert.Single(List()).Name);
    }

    [Fact]
    public void A_save_the_disk_refuses_at_first_is_tried_again()
    {
        var clock = new FakeTimeProvider();
        var probe = new FakeAgentStoreProbe { Clock = clock };
        var path = Path_("retry");
        var tries = 0;
        probe.BeforeAttempt = p => { if (p == path && Interlocked.Increment(ref tries) <= 2) throw new UnauthorizedAccessException("delete pending"); };
        try
        {
            SaveLater(new AgentRecord { Id = "retry", Name = "kept" }, probe);
            Pump(Task.Run(() => AgentStore.Flush(Patient)), clock);
        }
        finally { probe.Off(); }
        Assert.Equal(3, tries);
        Assert.True(Has("retry"), "the save was lost to a refusal the disk gave twice");
        Assert.Equal("kept", Assert.Single(List()).Name);
    }

    [Fact]
    public void Flush_waits_for_a_delete_that_outlasted_its_wait()
    {
        var probe = new FakeAgentStoreProbe();
        using var deleting = new ManualResetEventSlim();
        using var release = new ManualResetEventSlim();
        var gone = Path_("slow");
        Save(new AgentRecord { Id = "slow" });
        probe.BeforeDelete = p => { if (p == gone) { deleting.Set(); release.Wait(Patient); } };
        try
        {
            Delete("slow", probe);
            Assert.True(deleting.Wait(Patient), "the delete started");
            Assert.True(Folder("slow"), "Delete came back before the delete landed, as it should");
            var flush = Task.Run(() => AgentStore.Flush(Patient));
            Assert.False(flush.IsCompleted, "Flush came back while the delete was still held");
            release.Set();
            Assert.True(flush.Wait(Patient));
            Assert.False(Folder("slow"), "Flush came back before the delete landed");
        }
        finally { release.Set(); probe.Off(); }
    }

    [Fact]
    public void Delete_tries_again_when_a_file_in_the_folder_is_held_a_moment()
    {
        var clock = new FakeTimeProvider();
        var probe = new FakeAgentStoreProbe { Clock = clock };
        var gone = Path_("held");
        Save(new AgentRecord { Id = "held" });
        _files.WriteAllText(Path.Combine(Path.GetDirectoryName(gone)!, "preview.png"), "x");
        _files.Refuse(Path.GetDirectoryName(gone)!, 2);
        Delete("held", probe);
        Pump(Task.Run(() => AgentStore.Flush(Patient)), clock);
        Assert.False(Folder("held"), "the folder stayed after the file was let go");
    }

    [Fact]
    public void The_writer_and_a_delete_run_on_threads_of_their_own_not_the_pool()
    {
        var probe = new FakeAgentStoreProbe();
        var gone = Path_("gone");
        var saved = Path_("saved");
        Save(new AgentRecord { Id = "gone" });
        var onPool = new System.Collections.Concurrent.ConcurrentBag<string>();
        var ran = new System.Collections.Concurrent.ConcurrentBag<string>();
        probe.BeforeWrite = p => { if (p == saved) { ran.Add("write"); if (Thread.CurrentThread.IsThreadPoolThread) onPool.Add("write"); } };
        probe.BeforeDelete = p => { if (p == gone) { ran.Add("delete"); if (Thread.CurrentThread.IsThreadPoolThread) onPool.Add("delete"); } };
        try
        {
            SaveLater(new AgentRecord { Id = "saved" }, probe);
            Delete("gone", probe);
            AgentStore.Flush(Patient);
        }
        finally { probe.Off(); }
        Assert.Equal(["delete", "write"], ran.Order());
        Assert.Empty(onPool);
        Assert.True(Has("saved"));
        Assert.False(Folder("gone"));
    }

    [Fact]
    public void Save_now_doesnt_wait_for_the_save_being_written_and_wins_over_it()
    {
        var hold = _files.HoldWrites(Path_("a"));
        SaveLater(new AgentRecord { Id = "a", Name = "older" });
        Assert.True(hold.WaitEntered(), "the writer took it");
        try
        {
            var saving = Task.Run(() => Save(new AgentRecord { Id = "a", Name = "newer" }));
            Assert.True(saving.Wait(Patient), "Save waited for the save in hand");
            Assert.Equal("newer", List().Single(r => r.Id == "a").Name);
        }
        finally { hold.Release(); }
        AgentStore.Flush(Patient);
        Assert.Equal("newer", List().Single(r => r.Id == "a").Name);
    }

    [Fact]
    public void SaveLater_doesnt_wait_while_the_writer_deletes_a_folder()
    {
        var probe = new FakeAgentStoreProbe();
        using var writing = new ManualResetEventSlim();
        using var writeRelease = new ManualResetEventSlim();
        using var deleteRelease = new ManualResetEventSlim();
        using var writerDeleting = new ManualResetEventSlim();
        var gone = Path_("gone");
        var writerThread = -1;
        var onPool = false;
        probe.BeforeWrite = p =>
        {
            if (p != gone) return;
            onPool = Thread.CurrentThread.IsThreadPoolThread;
            Volatile.Write(ref writerThread, Environment.CurrentManagedThreadId);
            writing.Set();
            writeRelease.Wait(Patient);
        };
        probe.BeforeDelete = p =>
        {
            if (p != gone) return;
            if (Environment.CurrentManagedThreadId == Volatile.Read(ref writerThread)) writerDeleting.Set();
            deleteRelease.Wait(Patient);
        };
        try
        {
            SaveLater(new AgentRecord { Id = "gone" }, probe);
            Assert.True(writing.Wait(Patient), "the writer took it");
            Assert.False(onPool, "the writer runs on a pool thread, which a loaded machine's starved pool keeps waiting");
            Delete("gone", probe);
            writeRelease.Set();
            Assert.True(writerDeleting.Wait(Patient), "the writer is deleting the folder");

            var later = Task.Run(() => SaveLater(new AgentRecord { Id = "other", Name = "saved meanwhile" }, probe));
            Assert.True(later.Wait(Patient), "SaveLater waited on the writer's delete");
        }
        finally
        {
            writeRelease.Set();
            deleteRelease.Set();
            probe.Off();
            AgentStore.Flush(Patient);
        }
        Assert.Equal("saved meanwhile", List().Single(r => r.Id == "other").Name);
        Assert.False(Has("gone"));
    }

    [Fact]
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
            SaveLater(new AgentRecord { Id = "a" }, probe);
            Assert.True(worked.Wait(Patient), "the writer worked the tokens out");
            AgentStore.Flush(Patient);
        }
        finally { probe.Off(); }
        Assert.Equal(0, onCaller);
        Assert.True(Has("a"));
    }

    [Fact]
    public void A_writer_that_throws_hands_over_and_later_saves_are_still_written()
    {
        var probe = new FakeAgentStoreProbe();
        var boom = Path_("boom");
        var thrown = 0;
        probe.BeforeWrite = p => { if (p == boom && Interlocked.Exchange(ref thrown, 1) == 0) throw new ObjectDisposedException("a test's event"); };
        try
        {
            SaveLater(new AgentRecord { Id = "boom" }, probe);
            AgentStore.Flush(Patient);
            Assert.Equal(1, thrown);
            SaveLater(new AgentRecord { Id = "after", Name = "written" }, probe);
            AgentStore.Flush(Patient);
        }
        finally { probe.Off(); }
        Assert.True(Has("after"), "a save after the writer threw was never written");
    }

    public void Dispose() => AgentStore.Flush(Patient);
}
