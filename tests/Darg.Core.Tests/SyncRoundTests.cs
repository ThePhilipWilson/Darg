using System.Collections.Concurrent;
using System.Diagnostics;
using Darg.Core;

namespace Darg.Core.Tests;

/// <summary>AUT-0003: a sync round safe to run with nobody watching, on two clones of a bare remote (<see cref="TwoMachines"/>).
/// Split into several classes so they run side by side: each test makes its own two clones.</summary>
public abstract class SyncTestBase : IDisposable
{
    protected readonly TwoMachines _m = new();
    protected TwoMachines.Side Pc => _m.Pc;
    protected TwoMachines.Side Mac => _m.Mac;

    protected static readonly string Card1 = TwoMachines.Side.Card("SYN-0001", "The secret launch plan");

    public void Dispose() => _m.Dispose();
}

/// <summary>What a round commits and pulls.</summary>
public sealed class SyncRoundTests : SyncTestBase
{
    [Fact]
    public void A_commit_message_has_counts_and_the_machine_but_no_title()
    {
        Pc.Write(Card1, "# SYN-0001: The secret launch plan\n");
        Pc.Write(TwoMachines.Side.Card("SYN-0002", "Hidden codename"), "# SYN-0002\n");
        Pc.Write("reports/20261201-1200-SYN-0001.md", "a report about the secret launch plan");
        Pc.Write("notes/Secret grocery list.md", "eggs");

        var r = Pc.Round();

        Assert.Equal(SyncKind.Synced, r.State.Kind);
        Assert.True(r.Pushed);
        var message = Pc.LastMessage();
        Assert.Equal("Darg: 2 new cards, 1 new note, 1 new report", r.Committed);
        Assert.StartsWith("Darg: 2 new cards, 1 new note, 1 new report", message);
        Assert.Contains("Machine: PC (pc-machine, windows)", message);
        foreach (var word in new[] { "secret", "launch", "Hidden", "codename", "grocery", "SYN-0001" })
            Assert.DoesNotContain(word, message, StringComparison.OrdinalIgnoreCase);
        // git reads the trailer as one
        Assert.Equal("PC (pc-machine, windows)", Pc.Git("log", "-1", "--format=%(trailers:key=Machine,valueonly)").Trim());
        Assert.Equal("# SYN-0001: The secret launch plan\n", _m.OnRemote(Card1));
    }

    [Fact]
    public void A_card_made_on_the_Mac_arrives_on_the_PC_and_Pulled_names_the_files()
    {
        var pulled = new ConcurrentBag<SyncPulled>();
        void Seen(SyncPulled p) { if (p.Folder == Pc.Darg) pulled.Add(p); }
        SyncRound.Pulled += Seen;
        try
        {
            var card = TwoMachines.Side.Card("SYN-0005", "Made on the Mac");
            Mac.Write(card, "from the Mac");
            Mac.Write("reports/20261201-1300-SYN-0005.md", "done");
            Assert.Equal(SyncKind.Synced, Mac.Round().State.Kind);

            var r = Pc.Round();

            Assert.Equal(SyncKind.Synced, r.State.Kind);
            Assert.Null(r.Committed);
            Assert.Equal("from the Mac", Pc.Read(card));
            Assert.Equal(["reports/20261201-1300-SYN-0005.md", card], r.Pulled.Order(StringComparer.Ordinal));
            var raised = Assert.Single(pulled);
            Assert.Equal(r.Pulled, raised.Files);

            // nothing new: no event, nothing pushed
            pulled.Clear();
            var again = Pc.Round();
            Assert.Equal(SyncKind.Synced, again.State.Kind);
            Assert.Empty(again.Pulled);
            Assert.Empty(pulled);
        }
        finally { SyncRound.Pulled -= Seen; }
    }

}

/// <summary>Conflicts, offline, and a file written during the round.</summary>
public sealed class SyncRoundMergeTests : SyncTestBase
{
    [Fact]
    public void A_conflicting_card_keeps_both_sides_and_ends_in_the_conflict_state_on_both_machines()
    {
        Pc.Write(Card1, "start");
        Pc.Round();
        Mac.Round();
        Pc.Write(Card1, "moved to Done on the PC");
        Mac.Write(Card1, "moved to QA on the Mac");
        Assert.Equal(SyncKind.Synced, Pc.Round().State.Kind);

        var r = Mac.Round();

        Assert.Equal(SyncKind.Conflict, r.State.Kind);
        Assert.Equal(1, r.State.Conflicts);
        Assert.Equal("1 conflict", r.State.Text);
        Assert.True(r.Pushed);
        var row = Assert.Single(r.Conflicts);
        Assert.Equal(Card1, row.Path);
        Assert.Equal(ConflictKind.Edited, row.Kind);
        Assert.Equal("pc-machine", row.Theirs?.Id); // read from the PC's commit trailer
        Assert.Equal("mac-machine", row.Mine?.Id);
        var mine = SyncConflicts.MineName(Card1);
        Assert.Equal("moved to Done on the PC", Mac.Read(Card1));
        Assert.Equal("moved to QA on the Mac", Mac.Read(mine));
        Assert.Contains(Card1, r.Pulled);
        Assert.Contains(mine, r.Pulled);
        Assert.Equal("", Mac.Git("status", "--porcelain").Trim());
        Assert.Contains("Machine: the Mac (mac-machine, mac)", Mac.LastMessage());
        Assert.DoesNotContain("secret", Mac.LastMessage(), StringComparison.OrdinalIgnoreCase);

        // the PC pulls both sides and the record, so it shows the conflict too
        var pc = Pc.Round();
        Assert.Equal(SyncKind.Conflict, pc.State.Kind);
        Assert.Equal("moved to QA on the Mac", Pc.Read(mine));
        Assert.Single(SyncConflicts.List(Pc.Darg));
    }

    [Fact]
    public void A_fetch_from_a_folder_on_this_disk_that_runs_out_of_time_is_not_offline()
    {
        // WOR-0444: under a paging machine the fetch from the local bare remote timed out and the round said Offline
        var card = TwoMachines.Side.Card("SYN-0008", "Made while the machine crawled");
        Mac.Write(card, "work");

        var r = Mac.Round(q => q with { NetworkWait = TimeSpan.FromMilliseconds(1) });

        Assert.Equal(SyncKind.CantPush, r.State.Kind);
        Assert.Contains("took too long", r.State.Text);
        Assert.DoesNotContain("offline", r.State.Text, StringComparison.OrdinalIgnoreCase);
        Assert.True(SyncRound.IsLocalUrl(@"C:\repos\remote.git"));
        Assert.True(SyncRound.IsLocalUrl("/srv/remote.git"));
        Assert.False(SyncRound.IsLocalUrl("https://github.com/o/r.git"));
        Assert.False(SyncRound.IsLocalUrl("git@github.com:o/r.git"));
    }

    [Fact]
    public void An_offline_remote_gives_the_offline_state_with_the_changes_kept_and_they_go_once_it_answers()
    {
        Mac.Offline();
        var card = TwoMachines.Side.Card("SYN-0007", "Written on a train");
        Mac.Write(card, "offline work");

        var r = Mac.Round();

        Assert.Equal(SyncKind.Offline, r.State.Kind);
        Assert.Equal(1, r.State.Ahead);
        Assert.Equal("offline · 1 change to push", r.State.Text);
        Assert.False(r.Pushed);
        Assert.Equal("Darg: 1 new card", r.Committed);
        Assert.Equal("offline work", Mac.Read(card));
        Assert.Equal("", Mac.Git("status", "--porcelain").Trim());
        Assert.Null(_m.OnRemote(card));

        Mac.Online(_m.Remote);
        var back = Mac.Round();
        Assert.Equal(SyncKind.Synced, back.State.Kind);
        Assert.Equal(0, back.State.Ahead);
        Assert.Equal("offline work", _m.OnRemote(card));
    }

    [Fact]
    public void Darg_writing_a_file_between_the_commit_and_the_merge_commits_it_and_tries_once_more()
    {
        Pc.Write(Card1, "start");
        Pc.Round();
        Mac.Round();
        Pc.Write(Card1, "the PC's version");
        Pc.Round();
        var tries = new List<int>();

        var r = Mac.Round(q => q with
        {
            BeforeMerge = attempt =>
            {
                tries.Add(attempt);
                if (attempt == 0) Mac.Write(Card1, "the Mac's version, written during the round");
            },
        });

        Assert.Equal([0, 1], tries);
        Assert.Equal(SyncKind.Conflict, r.State.Kind);
        Assert.Equal("Darg: 1 card changed", r.Committed);
        Assert.Equal("the PC's version", Mac.Read(Card1));
        Assert.Equal("the Mac's version, written during the round", Mac.Read(SyncConflicts.MineName(Card1)));
        Assert.True(r.Pushed);
    }

}

/// <summary>Remotes: one that moved meanwhile, a branch made apart, none, and sync switched off.</summary>
public sealed class SyncRoundRemoteTests : SyncTestBase
{
    [Fact]
    public void A_push_refused_because_the_other_machine_pushed_meanwhile_fetches_merges_and_pushes_again()
    {
        var pcCard = TwoMachines.Side.Card("SYN-0010", "From the PC");
        var macCard = TwoMachines.Side.Card("SYN-0011", "From the Mac");
        Mac.Write(macCard, "mac");
        var once = false;

        var r = Mac.Round(q => q with
        {
            BeforeMerge = _ =>
            {
                if (once) return;
                once = true;
                Pc.Write(pcCard, "pc");
                Assert.True(Pc.Round().Pushed);
            },
        });

        Assert.Equal(SyncKind.Synced, r.State.Kind);
        Assert.True(r.Pushed);
        Assert.Equal("pc", Mac.Read(pcCard));
        Assert.Equal("mac", _m.OnRemote(macCard));
        Assert.Equal("pc", _m.OnRemote(pcCard));
    }

    [Fact]
    public void Two_branches_made_apart_merge()
    {
        // the Mac's .darg was put on a branch of its own while offline: an orphan with no history in common
        Mac.Git("checkout", "-q", "--orphan", "mac-own");
        Mac.Git("rm", "-r", "-q", "--cached", ".");
        foreach (var f in Directory.EnumerateFiles(Mac.Darg, "*", SearchOption.AllDirectories).Where(f => !f.EndsWith(".git")))
            File.Delete(f);
        Mac.Write(TwoMachines.Side.Card("MAC-0001", "Mac only"), "mac");
        Mac.Git("add", "-A");
        Mac.Git("commit", "-q", "-m", "Darg: brought in this machine's .darg");
        Mac.Git("branch", "-f", "darg", "HEAD");
        Mac.Git("checkout", "-q", "darg");

        var r = Mac.Round();

        Assert.Equal(SyncKind.Synced, r.State.Kind);
        Assert.Equal("mac", _m.OnRemote(TwoMachines.Side.Card("MAC-0001", "Mac only")));
        Assert.NotNull(Mac.Read("tasks/Main/board.json"));
    }

    [Fact]
    public void No_remote_commits_only()
    {
        Pc.Write(Card1, "x");
        var r = Pc.Round(q => q with { Remote = null });
        Assert.Equal(SyncKind.NoRemote, r.State.Kind);
        Assert.Equal("Darg: 1 new card", r.Committed);
        Assert.Equal(1, r.State.Ahead);
        Assert.Null(_m.OnRemote(Card1));
    }

    [Fact]
    public void Switched_off_does_nothing()
    {
        Pc.Write(Card1, "x");
        var r = Pc.Round(q => q with { On = false });
        Assert.Equal(SyncKind.Off, r.State.Kind);
        Assert.Contains(Card1.Split('/')[^1], Pc.Git("status", "--porcelain", "-uall"));
    }

    [Fact]
    public void A_plain_folder_is_off_and_no_git_runs()
    {
        var plain = Directory.CreateTempSubdirectory("darg-plain-").FullName;
        try
        {
            var r = SyncRound.Run(new SyncRequest(plain, new MachineMark("t-1", "TEST", "windows"), Darg.Core.Git.Adapters.HubClis.Real, Remote: "origin"));
            Assert.Equal(SyncKind.Off, r.State.Kind);
        }
        finally { Directory.Delete(plain, true); }
    }

}

/// <summary>The sync lock: another copy of Darg holding it, one left by a crash, and two rounds in one process.</summary>
public sealed class SyncLockTests : SyncTestBase
{
    [Fact]
    public void The_lock_is_in_the_worktrees_own_git_folder_never_in_the_folder()
    {
        var file = SyncLock.FileFor(Pc.Darg)!;
        Assert.Equal(Path.GetFullPath(Path.Combine(Pc.Repo, ".git", "worktrees")), Path.GetFullPath(Path.GetDirectoryName(Path.GetDirectoryName(file)!)!));
        using (SyncLock.Take(Pc.Darg, TimeSpan.Zero)) Assert.True(File.Exists(file));
        Assert.False(File.Exists(file));
        Assert.Equal("", Pc.Git("status", "--porcelain").Trim());
    }

    /// <summary>Deletes a lock file the waiting round may have open for a moment; retries on a sharing violation (WOR-0344).</summary>
    static void DeleteWhenFree(string file)
    {
        for (var i = 0; ; i++)
        {
            try { File.Delete(file); return; }
            catch (Exception e) when (i < 100 && e is IOException or UnauthorizedAccessException) { Thread.Sleep(50); }
        }
    }

    [Fact]
    public void A_round_waits_while_another_Darg_process_holds_the_lock_and_goes_once_it_lets_go()
    {
        using var other = OtherProcess();
        HoldFor(other);
        Pc.Write(Card1, "waited");

        var round = Task.Run(() => Pc.Round(q => q with { LockWait = TimeSpan.FromSeconds(30) }));
        Thread.Sleep(1500);
        Assert.False(round.IsCompleted, "the round should wait while the other process holds the lock");
        Assert.Contains(Card1.Split('/')[^1], Pc.Git("status", "--porcelain", "-uall")); // nothing committed meanwhile

        DeleteWhenFree(SyncLock.FileFor(Pc.Darg)!); // the other copy's round ends
        var r = round.Wait(BoundedGit.Limit) ? round.Result : throw new TimeoutException("the round never went");
        Assert.Equal(SyncKind.Synced, r.State.Kind);
        Assert.Equal("waited", _m.OnRemote(Card1));
    }

    [Fact]
    public void A_round_gives_up_as_syncing_while_a_live_holder_keeps_the_lock_however_old()
    {
        using var other = OtherProcess();
        HoldFor(other, taken: DateTimeOffset.Now.AddMinutes(-10));
        Pc.Write(Card1, "x");

        var r = Pc.Round(q => q with { LockWait = TimeSpan.FromMilliseconds(600) });

        Assert.Equal(SyncKind.Syncing, r.State.Kind);
        Assert.Contains("another copy of Darg", r.State.Reason);
        Assert.Null(r.Committed);
        Assert.Null(_m.OnRemote(Card1));
    }

    [Fact]
    public void A_lock_left_by_a_process_that_is_gone_is_taken_over_after_two_minutes()
    {
        var gone = OtherProcess();
        var holder = HoldFor(gone, taken: DateTimeOffset.Now.AddMinutes(-3));
        gone.Dispose(); // ended without letting go: a crash
        Assert.False(SyncLock.IsLive(holder));
        Pc.Write(Card1, "after a crash");

        var r = Pc.Round(q => q with { LockWait = TimeSpan.Zero });

        Assert.Equal(SyncKind.Synced, r.State.Kind);
        Assert.False(File.Exists(SyncLock.FileFor(Pc.Darg)));
    }

    [Fact]
    public void A_lock_left_by_a_process_that_is_gone_is_waited_on_until_two_minutes_have_passed()
    {
        var gone = OtherProcess();
        HoldFor(gone, taken: DateTimeOffset.Now.AddSeconds(-30));
        gone.Dispose();
        Pc.Write(Card1, "x");

        Assert.Equal(SyncKind.Syncing, Pc.Round(q => q with { LockWait = TimeSpan.FromMilliseconds(400) }).State.Kind);
        // the same lock with the take-over time passed
        Assert.Equal(SyncKind.Synced, Pc.Round(q => q with { LockWait = TimeSpan.Zero, TakeOverAfter = TimeSpan.FromSeconds(20) }).State.Kind);
    }

    [Fact]
    public void Two_rounds_in_one_process_take_turns()
    {
        var inRound = 0;
        var most = 0;
        Pc.Write(Card1, "x");
        Action<int> watch = _ =>
        {
            var n = Interlocked.Increment(ref inRound);
            most = Math.Max(most, n);
            Thread.Sleep(300);
            Interlocked.Decrement(ref inRound);
        };
        // the second waits out the first, which under a loaded suite took longer than TwoMachines' 10 s lock wait (DAR-0006's run)
        var rounds = Enumerable.Range(0, 2).Select(_ => Task.Run(() => Pc.Round(q => q with { BeforeMerge = watch, LockWait = TimeSpan.FromSeconds(50) }))).ToArray();
        Task.WaitAll(rounds, TimeSpan.FromSeconds(60));
        Assert.Equal(1, most);
        Assert.All(rounds, t => Assert.Equal(SyncKind.Synced, t.Result.State.Kind));
    }

    /// <summary>A second process standing in for another copy of Darg mid-round: git waiting on its input, alive until disposed.</summary>
    static OtherCopy OtherProcess()
    {
        var psi = new ProcessStartInfo("git") { RedirectStandardInput = true, RedirectStandardOutput = true, UseShellExecute = false, CreateNoWindow = true };
        psi.ArgumentList.Add("hash-object"); psi.ArgumentList.Add("--stdin");
        return new OtherCopy(Process.Start(psi)!);
    }

    /// <summary>Writes the PC's lock as <paramref name="holder"/>'s, taken at <paramref name="taken"/> (now by default).</summary>
    SyncLock.Holder HoldFor(OtherCopy holder, DateTimeOffset? taken = null)
    {
        var h = new SyncLock.Holder(holder.Id, holder.Started, "other-copy", taken ?? DateTimeOffset.Now);
        var file = SyncLock.FileFor(Pc.Darg)!;
        File.WriteAllText(file, h.Render());
        return h;
    }

    /// <summary>The other process; disposing it ends it, without letting the lock go (as a crash would).</summary>
    sealed class OtherCopy(Process p) : IDisposable
    {
        public int Id { get; } = p.Id;
        public long Started { get; } = p.StartTime.ToUniversalTime().Ticks;

        public void Dispose()
        {
            try { if (!p.HasExited) { p.Kill(); p.WaitForExit(5000); } }
            catch (InvalidOperationException) { }
            p.Dispose();
        }
    }
}

/// <summary>The round's words: commit messages, the machine trailer, and each state as the footer says it. No git.</summary>
public sealed class SyncWordsTests
{
    [Fact]
    public void The_message_counts_changes_by_kind_and_an_agent_once()
    {
        var m = SyncRound.Message([
            ('M', "tasks/Main/items/SYN-0001 - A.md"), ('M', "tasks/Main/items/SYN-0002 - B.md"), ('D', "tasks/Main/items/SYN-0003 - C.md"),
            ('M', "tasks/Main/board.json"), ('A', "agents/abc/agent.json"), ('A', "agents/abc/session/x.jsonl"),
            ('M', "mistakes/mistake_log.md"), ('A', "tasks/Main/items/SYN-0001 - A.mine.md"), ('M', "sync/conflicts.json"),
        ]);
        Assert.Equal("Darg: 2 cards changed, 1 card deleted, 1 board changed, 1 mistake log changed, 1 new agent, 1 conflict record changed, 1 new conflict copy", m);
    }

    [Fact]
    public void A_trailer_reads_back_as_the_machine()
    {
        var m = new MachineMark("abc", "the (work) PC", "windows");
        Assert.Equal(m, SyncRound.ParseTrailer(SyncRound.Trailer(m)["Machine: ".Length..]));
        Assert.Null(SyncRound.ParseTrailer("no machine here"));
    }

    [Theory]
    [InlineData(SyncKind.Synced, 0, 0, "", "synced")]
    [InlineData(SyncKind.ToPush, 3, 0, "", "3 changes to push")]
    [InlineData(SyncKind.Offline, 3, 0, "", "offline · 3 changes to push")]
    [InlineData(SyncKind.Offline, 0, 0, "", "offline")]
    [InlineData(SyncKind.CantPush, 1, 0, "Permission denied", "can't push: Permission denied")]
    [InlineData(SyncKind.Conflict, 0, 2, "", "2 conflicts")]
    [InlineData(SyncKind.NoRemote, 0, 0, "", "no remote")]
    [InlineData(SyncKind.Off, 0, 0, "", "off")]
    [InlineData(SyncKind.Syncing, 0, 0, "", "syncing…")]
    public void Each_state_says_itself(SyncKind kind, int ahead, int conflicts, string reason, string text) =>
        Assert.Equal(text, new SyncState(kind, DateTimeOffset.Now, ahead, conflicts, reason).Text);
}
