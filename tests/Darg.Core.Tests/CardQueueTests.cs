using Darg.Core;

namespace Darg.Core.Tests;

/// <summary>WOR-0212: a named queue of cards, worked one at a time: its order from Blocked by lines (no model), what it
/// does next as cards move, the QA check's reply, and the file it's kept in.</summary>
public sealed class CardQueueTests : IDisposable
{
    readonly string _root = Path.Combine(Path.GetTempPath(), "darg-queue-" + Guid.NewGuid().ToString("N")[..8]);
    public void Dispose() { try { Directory.Delete(_root, true); } catch (IOException) { } }

    /// <summary>A card where the queue sees it: board, column (Backlog, In Progress, QA Ready, For Human Attention, Done).</summary>
    static BoardCard C(string id, string column = "Backlog", string board = "Story", params string[] blockedBy) =>
        new(new Card(id, id + " title", column, "", "Task", [], id + ".md", "") { BlockedBy = blockedBy },
            board, column, id + ".md", column == "QA Ready", column == "For Human Attention", column == "Done");

    /// <summary>WOR-0282: a lane tile's mark: finished in done, needs more work in a needs-more-work column or when sent back
    /// from QA (its QA notes) and not yet back in QA or waiting on the person; nothing otherwise.</summary>
    [Fact]
    public void A_lane_mark_says_finished_or_needs_more_work()
    {
        var sentBack = "## QA notes\n\n### 2026-12-03 10:00\n\nThe button does nothing.";
        BoardCard With(string column, string sections) => C("T-1", column) with { Card = C("T-1", column).Card with { Sections = sections } };
        Assert.Equal(LaneMark.Finished, LaneMarks.Of(C("T-1", "Done")));
        Assert.Equal(LaneMark.NeedsWork, LaneMarks.Of(C("T-1", "needs more work")));
        Assert.Equal(LaneMark.NeedsWork, LaneMarks.Of(C("T-1", "Rework")));
        Assert.Equal(LaneMark.NeedsWork, LaneMarks.Of(With("In Progress", sentBack)));
        Assert.Equal(LaneMark.None, LaneMarks.Of(With("QA Ready", sentBack)));
        Assert.Equal(LaneMark.None, LaneMarks.Of(With("For Human Attention", sentBack)));
        Assert.Equal(LaneMark.Finished, LaneMarks.Of(With("Done", sentBack)));
        Assert.Equal(LaneMark.None, LaneMarks.Of(C("T-1", "In Progress")));
        Assert.Equal(LaneMark.None, LaneMarks.Of(With("Backlog", "## How to check\n\nRun it.")));
        Assert.Equal(LaneMark.None, LaneMarks.Of(null));
    }

    sealed class World
    {
        public readonly Dictionary<string, BoardCard> Cards = new(StringComparer.OrdinalIgnoreCase);
        public readonly Dictionary<string, QueueAgent> Agents = new(StringComparer.OrdinalIgnoreCase);
        public World(params BoardCard[] cards) { foreach (var c in cards) Cards[c.Card.Id] = c; }
        public void Move(string id, string column) { var c = Cards[id]; Cards[id] = C(id, column, c.Board, [.. c.Card.BlockedBy]); }
        public QueueStep Next(CardQueue q) => QueueRun.Next(q, id => Cards.GetValueOrDefault(id), id => Agents.GetValueOrDefault(id), Cards);
    }

    [Fact]
    public void A_boards_queue_puts_each_card_after_what_it_waits_on_and_pulls_in_blockers_from_other_boards()
    {
        var cards = new List<BoardCard>
        {
            C("S-3", blockedBy: ["S-2"]),
            C("S-1"),
            C("S-2", blockedBy: ["M-9"]),
            C("S-4", "Done"),           // done: not queued
            C("S-5", "QA Ready"),       // already worked: not queued
            C("M-9", board: "Main"),    // another board's card S-2 waits on: queued first
            C("M-8", board: "Main"),    // another board's card nothing here waits on: left out
            C("S-6", blockedBy: ["S-5"]), // its blocker is in QA, so cleared: not pulled in
        };
        Assert.Equal(["S-1", "M-9", "S-2", "S-3", "S-6"], QueueOrder.ForBoard("Story", cards));
    }

    [Fact]
    public void A_cycle_keeps_its_given_order_rather_than_losing_cards()
    {
        var index = Blockers.Index([C("A-1", blockedBy: ["A-2"]), C("A-2", blockedBy: ["A-1"]), C("A-3")]);
        Assert.Equal(["A-3", "A-1", "A-2"], QueueOrder.Sort(["A-1", "A-2", "A-3"], index));
    }

    [Fact]
    public void Adding_a_card_brings_its_open_blockers_ahead_of_it_and_nothing_the_queue_has()
    {
        var index = Blockers.Index([C("A-1"), C("A-2", blockedBy: ["A-1"]), C("A-3", blockedBy: ["A-2", "A-0"]), C("A-0", "Done")]);
        var q = new CardQueue { Name = "q", Cards = ["A-1"] };
        Assert.Equal(["A-2", "A-3"], QueueOrder.Add(q, ["A-3"], index));
        Assert.Equal(["A-1", "A-2", "A-3"], q.Cards);
        Assert.Empty(QueueOrder.Add(q, ["A-2", "NOPE-1"], index));
    }

    [Fact]
    public void A_new_queue_waits_for_Run_then_starts_the_first_card_and_holds_while_it_is_worked()
    {
        var w = new World(C("A-1"), C("A-2", blockedBy: ["A-1"]));
        var q = new CardQueue { Name = "q", Cards = ["A-1", "A-2"] };
        Assert.IsType<QueueStep.Held>(w.Next(q));

        QueueRun.Resume(q);
        Assert.Equal(new QueueStep.Start("A-1"), w.Next(q));
        QueueRun.Started(q, "A-1");
        w.Move("A-1", "In Progress"); w.Agents["A-1"] = QueueAgent.Working;
        Assert.IsType<QueueStep.Wait>(w.Next(q));

        // done: the next starts
        w.Move("A-1", "Done"); w.Agents.Remove("A-1");
        Assert.Equal(new QueueStep.Start("A-2"), w.Next(q));
        QueueRun.Started(q, "A-2");
        w.Move("A-2", "Done");
        Assert.IsType<QueueStep.Finished>(w.Next(q));
    }

    /// <summary>WOR-0237: cards already in a queue move to where they are dropped, keeping their own order.</summary>
    [Fact]
    public void MoveBefore_reorders_queued_cards_and_ignores_others()
    {
        var q = new CardQueue { Name = "q", Cards = ["A-1", "A-2", "A-3", "A-4"] };
        Assert.True(QueueOrder.MoveBefore(q, ["A-4"], "A-2"));
        Assert.Equal(["A-1", "A-4", "A-2", "A-3"], q.Cards);
        Assert.True(QueueOrder.MoveBefore(q, ["a-1", "A-4"], null));
        Assert.Equal(["A-2", "A-3", "A-1", "A-4"], q.Cards);
        Assert.False(QueueOrder.MoveBefore(q, ["A-4"], null));
        Assert.False(QueueOrder.MoveBefore(q, ["Z-9"], "A-2"));
    }

    [Fact]
    public void In_QA_it_asks_once_whether_that_blocks_the_next_and_does_as_told()
    {
        var w = new World(C("A-1", "In Progress"), C("A-2"), C("A-3"));
        var q = new CardQueue { Name = "q", Cards = ["A-1", "A-2", "A-3"] };
        QueueRun.Resume(q);
        QueueRun.Started(q, "A-1");

        // still at work in QA (merging, writing its report): wait for the turn to end
        w.Move("A-1", "QA Ready"); w.Agents["A-1"] = QueueAgent.Working;
        Assert.IsType<QueueStep.Wait>(w.Next(q));
        w.Agents.Remove("A-1");
        Assert.Equal(new QueueStep.CheckQa("A-1", "A-2"), w.Next(q));

        // blocking: wait for done
        q.Gates["A-1"] = new QaGate(true, "A-2", "same screen");
        Assert.Contains("same screen", Assert.IsType<QueueStep.Wait>(w.Next(q)).Why);
        // reordered: the answer was about another card, so it asks again
        QueueOrder.Shift(q, "A-3", -1);
        Assert.Equal(new QueueStep.CheckQa("A-1", "A-3"), w.Next(q));
        // not blocking: the next starts with A-1 still in QA
        q.Gates["A-1"] = new QaGate(false, "A-3", "separate");
        Assert.Equal(new QueueStep.Start("A-3"), w.Next(q));
    }

    /// <summary>WOR-0244: a batch of 3 keeps 3 cards at work; a card leaving work (QA, failed, done) lets the next start at
    /// once, with no QA check and no pause; a card with an open blocker is passed over until it clears.</summary>
    [Fact]
    public void A_batch_queue_keeps_N_at_work_and_starts_the_next_as_soon_as_one_leaves()
    {
        var w = new World(C("A-1"), C("A-2"), C("A-3"), C("A-4", blockedBy: ["A-3"]), C("A-5"), C("A-6"));
        var q = new CardQueue { Name = "q", Cards = ["A-1", "A-2", "A-3", "A-4", "A-5", "A-6"], Batch = 3 };
        QueueRun.Resume(q);
        void Begin(string id) { QueueRun.Started(q, id); w.Move(id, "In Progress"); w.Agents[id] = QueueAgent.Working; }
        foreach (var id in new[] { "A-1", "A-2", "A-3" }) { Assert.Equal(new QueueStep.Start(id), w.Next(q)); Begin(id); }
        Assert.IsType<QueueStep.Wait>(w.Next(q)); // full

        // A-2 reaches QA: no check is asked, the next free card (A-4 waits on A-3, so A-5) starts
        w.Move("A-2", "QA Ready");
        Assert.Equal(new QueueStep.Start("A-5"), w.Next(q));
        Begin("A-5");
        // A-1's agent fails: it leaves the batch, nothing pauses; A-4 still waits on A-3, so A-6
        w.Agents["A-1"] = QueueAgent.Failed;
        Assert.Equal(new QueueStep.Start("A-6"), w.Next(q));
        Begin("A-6");
        Assert.False(q.Paused);
        Assert.Equal("failed", QueueRun.StateOf(q, "A-1", w.Cards["A-1"], QueueAgent.Failed));
        var wait = Assert.IsType<QueueStep.Wait>(w.Next(q));
        Assert.Contains("3 of 3", wait.Why);

        // A-3 done: A-4 is free and starts
        w.Move("A-3", "Done"); w.Agents.Remove("A-3");
        Assert.Equal(new QueueStep.Start("A-4"), w.Next(q));
        Begin("A-4");
        foreach (var id in new[] { "A-4", "A-5", "A-6" }) w.Move(id, "Done");
        Assert.IsType<QueueStep.Finished>(w.Next(q));
    }

    [Fact]
    public void A_batch_queue_holds_when_every_card_left_waits_on_a_blocker_and_keeps_its_batch_in_the_file()
    {
        var w = new World(C("A-1"), C("A-2", blockedBy: ["A-1"]), C("A-3", blockedBy: ["A-1"]));
        var q = new CardQueue { Name = "q", Cards = ["A-1", "A-2", "A-3"], Batch = 5 };
        QueueRun.Resume(q);
        Assert.Equal(new QueueStep.Start("A-1"), w.Next(q));
        QueueRun.Started(q, "A-1"); w.Move("A-1", "In Progress"); w.Agents["A-1"] = QueueAgent.Working;
        var wait = Assert.IsType<QueueStep.Wait>(w.Next(q));
        Assert.Contains("A-2 on A-1", wait.Why);
        var file = Path.Combine(_root, "q", "queues.json");
        QueueStore.Save(DiskFileStore.Instance, file, [q]);
        Assert.Equal(5, QueueStore.Load(DiskFileStore.Instance, file).Single().Batch);
        Assert.Equal(1, new CardQueue().Batch);
    }

    [Fact]
    public void A_queue_saved_without_a_batch_keeps_one_and_new_ones_get_five()
    {
        Assert.Equal(5, CardQueue.DefaultBatch);
        var file = Path.Combine(_root, "old", "queues.json");
        Directory.CreateDirectory(Path.GetDirectoryName(file)!);
        File.WriteAllText(file, "{\"queues\":[{\"name\":\"Old\",\"cards\":[\"A-1\"]}]}");
        Assert.Equal(1, QueueStore.Load(DiskFileStore.Instance, file).Single().Batch);
    }

    [Fact]
    public void Waiting_on_the_person_holds_its_place_and_the_queue_goes_on()
    {
        var w = new World(C("A-1", "In Progress"), C("A-2"), C("A-3"));
        var q = new CardQueue { Name = "q", Cards = ["A-1", "A-2", "A-3"] };
        QueueRun.Resume(q);
        QueueRun.Started(q, "A-1");
        w.Agents["A-1"] = QueueAgent.Asking;
        Assert.Equal(new QueueStep.Start("A-2"), w.Next(q));
        QueueRun.Started(q, "A-2");
        w.Move("A-2", "For Human Attention");
        Assert.Equal(new QueueStep.Start("A-3"), w.Next(q));
    }

    [Theory]
    [InlineData(QueueAgent.Failed, "failed")]
    [InlineData(QueueAgent.Stopped, "stopped")]
    [InlineData(QueueAgent.None, "stopped")]
    public void A_failure_pauses_it_and_Resume_moves_on_past_that_card(QueueAgent agent, string said)
    {
        var w = new World(C("A-1", "In Progress"), C("A-2"));
        var q = new CardQueue { Name = "q", Cards = ["A-1", "A-2"] };
        QueueRun.Resume(q);
        QueueRun.Started(q, "A-1");
        w.Agents["A-1"] = agent;
        var pause = Assert.IsType<QueueStep.Pause>(w.Next(q));
        Assert.Equal("A-1", pause.Id);
        Assert.Contains(said, pause.Why);
        QueueRun.Pause(q, pause.Why, pause.Id);
        Assert.IsType<QueueStep.Held>(w.Next(q));
        // its tile says what its line says (third QA pass, finding 3: a stopped agent read "failed" on the tile)
        Assert.Equal(agent == QueueAgent.Failed ? "failed" : QueueRun.StoppedHere, QueueRun.StateOf(q, "A-1", w.Cards["A-1"], agent));

        QueueRun.Resume(q);
        Assert.Equal(new QueueStep.Start("A-2"), w.Next(q));
    }

    /// <summary>QA, 2026-11-25: a card that couldn't be started (the app pauses on it with "Couldn't start") was picked
    /// again on every Resume, since only started cards were passed over. Resume moves on past it as it does a failed one.</summary>
    [Fact]
    public void A_card_that_failed_to_start_is_moved_on_from_by_Resume()
    {
        var w = new World(C("A-1"), C("A-2"));
        var q = new CardQueue { Name = "q", Cards = ["A-1", "A-2"] };
        QueueRun.Resume(q);
        Assert.Equal(new QueueStep.Start("A-1"), w.Next(q));
        QueueRun.Pause(q, "Couldn't start A-1: no agent started.", "A-1"); // as QueuesViewModel.Step does
        Assert.Equal("failed", QueueRun.StateOf(q, "A-1", w.Cards["A-1"], QueueAgent.None));

        QueueRun.Resume(q);
        Assert.Equal(new QueueStep.Start("A-2"), w.Next(q));
        Assert.Equal("moved on", QueueRun.StateOf(q, "A-1", w.Cards["A-1"], QueueAgent.None));
        QueueRun.Started(q, "A-2");
        w.Move("A-2", "Done");
        Assert.IsType<QueueStep.Finished>(w.Next(q));
    }

    /// <summary>QA round 2, 2026-11-25: a card the queue had moved on from stayed "moved on" for good, even taken out (✕)
    /// and added back, since Remove left it in Started and Released. Taking a card out forgets it; added back, it runs.</summary>
    [Theory]
    [InlineData(true)]  // its start failed
    [InlineData(false)] // its agent failed
    public void A_card_moved_on_from_runs_again_once_taken_out_and_added_back(bool startFailed)
    {
        var w = new World(C("A-1"), C("A-2"));
        var q = new CardQueue { Name = "q", Cards = ["A-1", "A-2"] };
        QueueRun.Resume(q);
        Assert.Equal(new QueueStep.Start("A-1"), w.Next(q));
        if (!startFailed) { QueueRun.Started(q, "A-1"); w.Move("A-1", "In Progress"); w.Agents["A-1"] = QueueAgent.Failed; }
        q.Gates["A-1"] = new QaGate(true, "A-2", "stale");
        QueueRun.Pause(q, "A-1 failed.", "A-1");
        QueueRun.Resume(q);
        Assert.Equal(new QueueStep.Start("A-2"), w.Next(q));
        QueueRun.Started(q, "A-2");
        w.Move("A-2", "Done");
        Assert.IsType<QueueStep.Finished>(w.Next(q));
        Assert.Equal("moved on", QueueRun.StateOf(q, "A-1", w.Cards["A-1"], QueueAgent.None));

        // seen to by hand, then taken out and added back
        w.Agents.Remove("A-1"); w.Move("A-1", "Backlog");
        Assert.True(QueueOrder.Remove(q, "A-1"));
        Assert.DoesNotContain("A-1", q.Started);
        Assert.DoesNotContain("A-1", q.Released);
        Assert.False(q.Gates.ContainsKey("A-1"));
        Assert.Equal(["A-1"], QueueOrder.Add(q, ["A-1"], w.Cards));
        Assert.Equal("queued", QueueRun.StateOf(q, "A-1", w.Cards["A-1"], QueueAgent.None));
        Assert.Equal(new QueueStep.Start("A-1"), w.Next(q));
    }

    [Fact]
    public void Taking_out_the_card_a_queue_is_paused_on_leaves_it_paused_on_nothing()
    {
        var q = new CardQueue { Name = "q", Cards = ["A-1", "A-2"] };
        QueueRun.Resume(q);
        QueueRun.Pause(q, "Couldn't start A-1.", "A-1");
        Assert.True(QueueOrder.Remove(q, "A-1"));
        Assert.Null(q.PausedOn);
        Assert.True(q.Paused);
        Assert.False(QueueOrder.Remove(q, "A-1"));
    }

    [Fact]
    public void A_blocked_card_is_passed_over_and_the_queue_says_what_the_rest_wait_on()
    {
        var w = new World(C("A-1", blockedBy: ["X-1"]), C("A-2"), C("X-1", "In Progress", "Other"));
        var q = new CardQueue { Name = "q", Cards = ["A-1", "A-2"] };
        QueueRun.Resume(q);
        Assert.Equal(new QueueStep.Start("A-2"), w.Next(q));
        QueueRun.Started(q, "A-2");
        w.Move("A-2", "Done");
        Assert.Contains("A-1 on X-1", Assert.IsType<QueueStep.Wait>(w.Next(q)).Why);
        w.Move("X-1", "Done");
        Assert.Equal(new QueueStep.Start("A-1"), w.Next(q));
    }

    [Fact]
    public void A_card_started_by_hand_is_taken_on_and_waited_for()
    {
        var w = new World(C("A-1"), C("A-2", "In Progress"));
        var q = new CardQueue { Name = "q", Cards = ["A-1", "A-2"] };
        QueueRun.Resume(q);
        w.Agents["A-1"] = QueueAgent.Working;
        Assert.IsType<QueueStep.Wait>(w.Next(q));
        Assert.Contains("A-1", q.Started);
    }

    [Theory]
    [InlineData("BLOCKING: it edits the same view", true, "it edits the same view")]
    [InlineData("NOT BLOCKING: separate API work.", false, "separate API work")]
    [InlineData("**Not blocking** - different files", false, "different files")]
    [InlineData("`non-blocking`", false, "no reason given")]
    [InlineData("Answer: blocking — same test", true, "same test")]
    [InlineData("\n\n  \"Not Blocking: unrelated\"\nmore words", false, "unrelated")]
    // QA round 2: apostrophes inside the reason stay (real Haiku replies lost them)
    [InlineData("BLOCKING: AGE-0003's saved-agent folder move", true, "AGE-0003's saved-agent folder move")]
    [InlineData("**NOT BLOCKING**: WOR-0215’s Backlog Work All button.", false, "WOR-0215’s Backlog Work All button")]
    [InlineData("'Blocking': it's the same view'", true, "it's the same view")]
    [InlineData("BLOCKING: edits `QueueRun.Next` and **the strip**", true, "edits QueueRun.Next and the strip")]
    public void The_QA_check_takes_the_shapes_a_model_drifts_into(string reply, bool blocking, string why) =>
        Assert.Equal((blocking, why), QueueCheck.Parse(reply));

    [Theory]
    [InlineData(null)]
    [InlineData("")]
    [InlineData("I think it is probably not blocking")]
    [InlineData("Yes")]
    [InlineData("blockingly so")]
    public void Anything_else_is_no_answer(string? reply) => Assert.Null(QueueCheck.Parse(reply));

    [Fact]
    public void The_queues_survive_a_save_and_load_and_names_stay_unique()
    {
        var file = Path.Combine(_root, "queues.json");
        var q = new CardQueue { Name = "Travel", Cards = ["A-1", "A-2"], Started = ["A-1"] };
        q.Gates["a-1"] = new QaGate(false, "A-2", "separate");
        QueueRun.Resume(q);
        QueueStore.Save(DiskFileStore.Instance, file, [q]);
        var back = Assert.Single(QueueStore.Load(DiskFileStore.Instance, file));
        Assert.Equal(["A-1", "A-2"], back.Cards);
        Assert.False(back.Paused);
        Assert.False(back.Gates["A-1"].Blocking); // case aside, after a load too
        Assert.Equal("travel 2", QueueStore.NameFor(" travel ", [back]));
        Assert.Equal("Queue", QueueStore.NameFor("", []));
        Assert.Empty(QueueStore.Load(DiskFileStore.Instance, Path.Combine(_root, "none.json")));
    }

    /// <summary>WOR-0220: a queue renamed in its lane keeps names unique; dragged, it moves among the queues.</summary>
    [Fact]
    public void A_queue_renames_to_a_free_name_and_moves_among_the_queues()
    {
        var a = new CardQueue { Name = "Travel" };
        var b = new CardQueue { Name = "Fixes" };
        var c = new CardQueue { Name = "Later" };
        var all = new List<CardQueue> { a, b, c };
        Assert.Equal("There's a queue called fixes already.", QueueStore.Rename(a, " fixes ", all));
        Assert.Equal("A queue needs a name.", QueueStore.Rename(a, "  ", all));
        Assert.Equal("Travel", a.Name);
        Assert.Null(QueueStore.Rename(a, "travel", all)); // its own name in another case
        Assert.Null(QueueStore.Rename(a, " Trips ", all));
        Assert.Equal("Trips", a.Name);

        Assert.True(QueueStore.Move(all, 0, 2));
        Assert.Equal([b, c, a], all);
        Assert.True(QueueStore.Move(all, 2, 0));
        Assert.Equal([a, b, c], all);
        Assert.True(QueueStore.Move(all, 1, 99)); // past the end: last
        Assert.Equal([a, c, b], all);
        Assert.False(QueueStore.Move(all, 1, 1));
        Assert.False(QueueStore.Move(all, 5, 0));
    }

    /// <summary>WOR-0253: the lane's line says which card and what its agent is at, why a pause is, on which card, and
    /// that Resume moves on past it; a card whose agent is at work again reads as working, not failed.</summary>
    [Fact]
    public void The_line_says_which_card_what_its_agent_is_at_and_why_it_paused()
    {
        var w = new World(C("A-1", "In Progress"), C("A-2"), C("A-3"));
        var q = new CardQueue { Name = "q", Cards = ["A-1", "A-2", "A-3"] };
        Assert.Equal("Not running yet: press Run to start it.", Assert.IsType<QueueStep.Held>(w.Next(q)).Why);
        QueueRun.Resume(q);
        QueueRun.Started(q, "A-1");
        w.Agents["A-1"] = QueueAgent.Working;
        string? Detail(string id) => id == "A-1" ? "Full sweep: QA · stage 2 of 2" : null;
        QueueStep Next() => QueueRun.Next(q, id => w.Cards.GetValueOrDefault(id), id => w.Agents.GetValueOrDefault(id), w.Cards, Detail);
        Assert.Equal("A-1 is being worked on: Full sweep: QA · stage 2 of 2.", Assert.IsType<QueueStep.Wait>(Next()).Why);

        w.Agents["A-1"] = QueueAgent.Stopped;
        var pause = Assert.IsType<QueueStep.Pause>(Next());
        Assert.Equal("A-1's agent stopped with the card still in In Progress (Full sweep: QA · stage 2 of 2).", pause.Why);
        QueueRun.Pause(q, pause.Why, pause.Id);
        var held = QueueRun.HeldText(q);
        Assert.Equal($"Paused: {pause.Why} ▶ Resume moves on past A-1.", held);
        Assert.Equal(QueueRun.StoppedHere, QueueRun.StateOf(q, "A-1", w.Cards["A-1"], QueueAgent.Stopped));
        Assert.Equal("working", QueueRun.StateOf(q, "A-1", w.Cards["A-1"], QueueAgent.Working)); // started again by hand
        Assert.Equal("waits on you", QueueRun.StateOf(q, "A-1", w.Cards["A-1"], QueueAgent.Asking));

        // Resume moves on and doesn't come back to it, however its agent reads
        QueueRun.Resume(q);
        Assert.Equal(new QueueStep.Start("A-2"), Next());
        QueueRun.Started(q, "A-2");
        w.Agents["A-2"] = QueueAgent.Working;
        Assert.IsType<QueueStep.Wait>(Next());
        w.Move("A-2", "Done");
        Assert.Equal(new QueueStep.Start("A-3"), Next());

        // paused by hand: the reason alone
        QueueRun.Pause(q, "Paused by you.");
        Assert.Equal("Paused by you.", QueueRun.HeldText(q));
    }

    /// <summary>WOR-0253: a batch's line names the cards at work and what each is at.</summary>
    [Fact]
    public void A_batch_line_names_the_cards_at_work()
    {
        var w = new World(C("A-1", "In Progress"), C("A-2", "In Progress"), C("A-3"));
        var q = new CardQueue { Name = "q", Cards = ["A-1", "A-2", "A-3"], Batch = 2 };
        QueueRun.Resume(q);
        QueueRun.Started(q, "A-1");
        QueueRun.Started(q, "A-2");
        w.Agents["A-1"] = w.Agents["A-2"] = QueueAgent.Working;
        var wait = Assert.IsType<QueueStep.Wait>(QueueRun.Next(q, id => w.Cards.GetValueOrDefault(id), id => w.Agents.GetValueOrDefault(id), w.Cards,
            id => id == "A-2" ? "agent needs you" : null));
        Assert.Equal("2 of 2 at work (A-1; A-2: agent needs you).", wait.Why);
    }

    QueueAgentFacts F(bool live = false, bool limited = false, bool cutShort = false, bool failed = false) =>
        new(live, false, false, new DateTime(2026, 12, 3), failed, limited, cutShort);

    /// <summary>WOR-0284: an agent waiting out a usage limit is out of usage, not at work or failed; one whose work was cut
    /// short (Darg closed under it, a limit with nothing to carry it on) is cut short, not failed or stopped.</summary>
    [Fact]
    public void A_usage_limit_wait_and_work_cut_short_read_as_neither_working_nor_failed()
    {
        Assert.Equal(QueueAgent.OutOfUsage, QueueAgents.Of([F(live: true, limited: true)]));
        Assert.Equal(QueueAgent.Working, QueueAgents.Of([F(live: true, limited: true), F(live: true)]));
        Assert.Equal(QueueAgent.CutShort, QueueAgents.Of([F(cutShort: true, failed: true)]));
        Assert.Equal(QueueAgent.Failed, QueueAgents.Of([F(failed: true)]));
    }

    /// <summary>WOR-0284: Darg closed with a queue running and its card's agent cut short. Opening again holds the queue for
    /// the person, saying what was left, never "Paused" with a failure, and starts nothing; Resume starts the cut-short card
    /// again (it isn't moved on past) and goes on.</summary>
    [Fact]
    public void A_queue_running_when_Darg_closed_waits_for_you_and_Resume_starts_the_cut_short_card_again()
    {
        var w = new World(C("A-1", "In Progress"), C("A-2"));
        var q = new CardQueue { Name = "q", Cards = ["A-1", "A-2"] };
        QueueRun.Resume(q);
        QueueRun.Started(q, "A-1");
        w.Agents["A-1"] = QueueAgent.CutShort;

        Assert.True(QueueRun.Reopened(q, id => w.Cards.GetValueOrDefault(id), id => w.Agents.GetValueOrDefault(id), w.Cards));
        Assert.True(q.Paused);
        Assert.True(q.CutShort);
        Assert.Null(q.PausedOn);
        var line = QueueRun.HeldText(q);
        Assert.StartsWith("Waiting for you: Darg closed while this queue ran", line);
        Assert.Contains("A-1 was cut short", line);
        Assert.Contains("Resume starts A-1 again", line);
        Assert.DoesNotContain("Paused", line);
        Assert.DoesNotContain("failed", line);
        Assert.IsType<QueueStep.Held>(w.Next(q)); // nothing starts by itself
        Assert.Equal(QueueRun.CutShortHere, QueueRun.StateOf(q, "A-1", w.Cards["A-1"], QueueAgent.CutShort));
        // opened again while held: nothing changes
        Assert.False(QueueRun.Reopened(q, id => w.Cards.GetValueOrDefault(id), id => w.Agents.GetValueOrDefault(id), w.Cards));

        QueueRun.Resume(q, id => w.Agents.GetValueOrDefault(id));
        Assert.False(q.CutShort);
        Assert.Equal(new QueueStep.Start("A-1"), w.Next(q));
    }

    /// <summary>WOR-0284: what Darg closing left, said per card: one cut short, one whose agent carries on by itself. A
    /// queue with nothing left stays as it was, and a real failure still pauses on its card.</summary>
    [Fact]
    public void Opening_again_names_what_carries_on_leaves_a_finished_queue_be_and_still_pauses_on_a_failure()
    {
        var w = new World(C("A-1", "In Progress"), C("A-2", "In Progress"), C("A-3"));
        var q = new CardQueue { Name = "q", Cards = ["A-1", "A-2", "A-3"], Batch = 3 };
        QueueRun.Resume(q);
        QueueRun.Started(q, "A-1"); QueueRun.Started(q, "A-2");
        w.Agents["A-1"] = QueueAgent.CutShort; w.Agents["A-2"] = QueueAgent.Working;
        Assert.True(QueueRun.Reopened(q, id => w.Cards.GetValueOrDefault(id), id => w.Agents.GetValueOrDefault(id), w.Cards));
        Assert.Contains("A-1 was cut short; A-2 carries on by itself", QueueRun.HeldText(q));
        Assert.DoesNotContain("A-3", q.Started); // nothing new was started

        var done = new World(C("B-1", "Done"));
        var finished = new CardQueue { Name = "f", Cards = ["B-1"] };
        QueueRun.Resume(finished);
        QueueRun.Started(finished, "B-1");
        Assert.False(QueueRun.Reopened(finished, id => done.Cards.GetValueOrDefault(id), id => done.Agents.GetValueOrDefault(id), done.Cards));
        Assert.False(finished.Paused);

        var bad = new World(C("C-1", "In Progress"), C("C-2"));
        var failing = new CardQueue { Name = "b", Cards = ["C-1", "C-2"] };
        QueueRun.Resume(failing);
        QueueRun.Started(failing, "C-1");
        bad.Agents["C-1"] = QueueAgent.Failed;
        Assert.True(QueueRun.Reopened(failing, id => bad.Cards.GetValueOrDefault(id), id => bad.Agents.GetValueOrDefault(id), bad.Cards));
        Assert.Equal("C-1", failing.PausedOn);
        Assert.False(failing.CutShort);
        Assert.StartsWith("Paused: C-1's agent failed", QueueRun.HeldText(failing));
        QueueRun.Resume(failing, id => bad.Agents.GetValueOrDefault(id));
        Assert.Equal(new QueueStep.Start("C-2"), bad.Next(failing)); // moved on past the failure
    }

    /// <summary>WOR-0284: Resume on a queue held after a close carries on through every card it can reach, one after
    /// another, passing over a card whose blocker is still open until it clears, and says Finished when none are left.</summary>
    [Fact]
    public void Resume_after_a_close_runs_on_through_the_remaining_cards_to_Finished()
    {
        var w = new World(C("A-1", "In Progress"), C("A-2"), C("A-3", blockedBy: ["X-1"]), C("A-4"), C("X-1", "In Progress", "Other"));
        var q = new CardQueue { Name = "q", Cards = ["A-1", "A-2", "A-3", "A-4"] };
        QueueRun.Resume(q);
        QueueRun.Started(q, "A-1");
        w.Agents["A-1"] = QueueAgent.CutShort;
        QueueRun.Reopened(q, id => w.Cards.GetValueOrDefault(id), id => w.Agents.GetValueOrDefault(id), w.Cards);
        QueueRun.Resume(q, id => w.Agents.GetValueOrDefault(id));

        var started = new List<string>();
        for (var i = 0; i < 20; i++)
        {
            var step = w.Next(q);
            if (step is QueueStep.Finished) break;
            if (step is QueueStep.Start s) { QueueRun.Started(q, s.Id); started.Add(s.Id); w.Agents[s.Id] = QueueAgent.Working; w.Move(s.Id, "In Progress"); continue; }
            Assert.IsType<QueueStep.Wait>(step);
            // the card at work finishes; once A-4 has started, the blocker clears too
            foreach (var id in started.Where(id => w.Agents.GetValueOrDefault(id) == QueueAgent.Working)) { w.Move(id, "Done"); w.Agents.Remove(id); }
            if (started.Contains("A-4")) w.Move("X-1", "Done");
        }
        Assert.Equal(["A-1", "A-2", "A-4", "A-3"], started);
        Assert.IsType<QueueStep.Finished>(w.Next(q));
        Assert.False(q.Paused);
    }

    /// <summary>WOR-0284: a card whose agent waits out a usage limit holds the queue as one at work does, saying so, and a
    /// batch starts nothing new meanwhile; work cut short while the queue runs holds it for the person, not as a failure.</summary>
    [Fact]
    public void A_usage_limit_waits_rather_than_pausing_and_work_cut_short_holds_without_a_failure()
    {
        var w = new World(C("A-1", "In Progress"), C("A-2"));
        var q = new CardQueue { Name = "q", Cards = ["A-1", "A-2"] };
        QueueRun.Resume(q);
        QueueRun.Started(q, "A-1");
        w.Agents["A-1"] = QueueAgent.OutOfUsage;
        var wait = Assert.IsType<QueueStep.Wait>(w.Next(q));
        Assert.Contains("A-1 waits for the usage limit to reset", wait.Why);
        Assert.Equal(QueueRun.OutOfUsage, QueueRun.StateOf(q, "A-1", w.Cards["A-1"], QueueAgent.OutOfUsage));

        var b = new World(C("B-1", "In Progress"), C("B-2"), C("B-3"));
        var batch = new CardQueue { Name = "b", Cards = ["B-1", "B-2", "B-3"], Batch = 3 };
        QueueRun.Resume(batch);
        QueueRun.Started(batch, "B-1");
        b.Agents["B-1"] = QueueAgent.OutOfUsage;
        Assert.Contains("nothing more starts until the usage limit resets", Assert.IsType<QueueStep.Wait>(b.Next(batch)).Why);
        b.Agents["B-1"] = QueueAgent.CutShort; // in a batch too: kept, not moved on from
        var hold = Assert.IsType<QueueStep.Hold>(b.Next(batch));
        Assert.Equal(["B-1"], hold.Ids);
        Assert.False(batch.IsReleased("B-1"));

        w.Agents["A-1"] = QueueAgent.CutShort;
        hold = Assert.IsType<QueueStep.Hold>(w.Next(q));
        Assert.StartsWith("Waiting for you: A-1's work was cut short", hold.Why);
        QueueRun.Hold(q, hold.Why);
        Assert.Equal(hold.Why, QueueRun.HeldText(q));
        QueueRun.Resume(q, id => w.Agents.GetValueOrDefault(id));
        Assert.Equal(new QueueStep.Start("A-1"), w.Next(q));
    }

    /// <summary>WOR-0284: a queue held because its work was cut short says so after a save and load.</summary>
    [Fact]
    public void A_hold_survives_a_save_and_load()
    {
        var file = Path.Combine(_root, "queues.json");
        var q = new CardQueue { Name = "q", Cards = ["A-1"] };
        QueueRun.Hold(q, "Waiting for you: Darg closed while this queue ran.");
        QueueStore.Save(DiskFileStore.Instance, file, [q]);
        var back = Assert.Single(QueueStore.Load(DiskFileStore.Instance, file));
        Assert.True(back.CutShort);
        Assert.True(back.Paused);
        Assert.Equal("Waiting for you: Darg closed while this queue ran.", QueueRun.HeldText(back));
    }
}

/// <summary>WOR-0246: what a queue works its cards with.</summary>
public class QueueWithCoreTests
{
    [Fact]
    public void A_choice_names_the_default_a_profile_or_a_flow_and_round_trips()
    {
        Assert.Equal(QueueWith.Default, QueueWith.Label(null, null));
        Assert.Equal("Profile Deep", QueueWith.Label("Deep", null));
        Assert.Equal("Flow Review", QueueWith.Label(null, "Review"));
        Assert.Equal(("Deep", (string?)null), QueueWith.Parse("Profile Deep")!.Value);
        Assert.Equal(((string?)null, "Review"), QueueWith.Parse("flow Review")!.Value);
        Assert.Equal(((string?)null, (string?)null), QueueWith.Parse(QueueWith.Default)!.Value);
        Assert.Null(QueueWith.Parse("Something else"));
        Assert.Equal([QueueWith.Default, "Profile A", "Flow F"], QueueWith.Choices(["A"], ["F"]));
    }

    [Fact]
    public void Resolve_takes_names_as_spelt_and_refuses_unknown_or_both()
    {
        Assert.Null(QueueWith.Resolve("deep", null, ["Quick", "Deep"], ["F"], out var p, out var f));
        Assert.Equal(("Deep", (string?)null), (p, f));
        Assert.Contains("Quick, Deep", QueueWith.Resolve("nope", null, ["Quick", "Deep"], [], out _, out _));
        Assert.Contains("none", QueueWith.Resolve(null, "nope", [], [], out _, out _));
        Assert.Contains("not both", QueueWith.Resolve("Deep", "F", ["Deep"], ["F"], out _, out _));
        Assert.Null(QueueWith.Resolve(null, null, [], [], out p, out f));
        Assert.Equal(((string?)null, (string?)null), (p, f));
    }

    [Fact]
    public async Task A_profile_named_for_the_job_beats_the_rules_and_a_missing_one_falls_through()
    {
        var set = ModelProfiles.Parse("# P\nAsk Haiku: no\n\n## Quick\nModel: haiku\n\n## Deep\nModel: opus\n\n## Rules\n- kind: card -> Quick\n");
        var job = new AgentJob(JobKinds.Card, "x");
        Assert.Equal("Quick", (await ModelProfiles.Pick(set, job))!.Profile.Name);
        Assert.Equal("Deep", (await ModelProfiles.Pick(set, job with { Profile = "deep" }))!.Profile.Name);
        Assert.Equal("Quick", (await ModelProfiles.Pick(set, job with { Profile = "gone" }))!.Profile.Name);
    }

    [Fact]
    public void A_queues_profile_and_flow_are_kept_in_its_file()
    {
        var file = Path.Combine(Path.GetTempPath(), "darg-wor0246-" + Guid.NewGuid().ToString("N")[..8], "queues.json");
        try
        {
            QueueStore.Save(DiskFileStore.Instance, file, [new CardQueue { Name = "A", Profile = "Deep" }, new CardQueue { Name = "B", Flow = "Review" }, new CardQueue { Name = "C" }]);
            var back = QueueStore.Load(DiskFileStore.Instance, file);
            Assert.Equal(("Deep", (string?)null), (back[0].Profile, back[0].Flow));
            Assert.Equal(((string?)null, "Review"), (back[1].Profile, back[1].Flow));
            Assert.Equal(((string?)null, (string?)null), (back[2].Profile, back[2].Flow));
        }
        finally { try { Directory.Delete(Path.GetDirectoryName(file)!, true); } catch (IOException) { } }
    }

    /// <summary>WOR-0253: a card's agents as the queue reads them. One carrying on though not live (a flow between stages,
    /// an agent cut off by a restart that Darg resumes) is still at work: read as stopped, it paused the queue on a card
    /// that was carrying on, and Resume moved on past it while it worked.</summary>
    [Fact]
    public void A_card_whose_flow_or_cut_off_agent_carries_on_is_still_at_work()
    {
        var t = new DateTime(2026, 12, 1, 20, 0, 0);
        QueueAgentFacts A(bool live = false, bool asking = false, bool carriesOn = false, int at = 0, bool failed = false) =>
            new(live, asking, carriesOn, t.AddMinutes(at), failed);

        Assert.Equal(QueueAgent.None, QueueAgents.Of([]));
        Assert.Equal(QueueAgent.Working, QueueAgents.Of([A(live: true)]));
        Assert.Equal(QueueAgent.Asking, QueueAgents.Of([A(live: true), A(asking: true, at: 1)]));
        // a flow's engineer stopped, its QA not yet started: the flow is still running
        Assert.Equal(QueueAgent.Working, QueueAgents.Of([A(carriesOn: true)]));
        // an older stage failed but the flow (or a cut-off agent) carries on
        Assert.Equal(QueueAgent.Working, QueueAgents.Of([A(failed: true, at: 2), A(carriesOn: true)]));
        // nothing carries on: the newest says how it ended
        Assert.Equal(QueueAgent.Failed, QueueAgents.Of([A(at: 0), A(failed: true, at: 1)]));
        Assert.Equal(QueueAgent.Stopped, QueueAgents.Of([A(failed: true, at: 0), A(at: 1)]));
    }

}
