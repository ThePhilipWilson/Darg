using Darg.Core;
using Xunit;

namespace Darg.Core.Tests;

public sealed class BulkStartTests
{
    static readonly Column[] Philips = [new("c2", "In Progress"), new("c4", "QA Ready"), new("c5", "For Human Attention"), new("c6", "needs more work"), new("c3", "Done")];
    static readonly Column[] Default = [new("c1", "To Do"), new("c2", "In Progress"), new("c3", "For Human Attention"), new("c4", "Done")];

    [Fact]
    public void WorkAllSitsOnInProgressAndImproveAllOnTheBacklog()
    {
        Assert.Equal(["c2"], BulkStart.WorkLists(Philips));
        Assert.Equal(BulkStart.Kind.Improve, BulkStart.For(Board.Backlog, Philips));
        Assert.Equal(BulkStart.Kind.Work, BulkStart.For("c2", Philips));
        Assert.Equal(BulkStart.Kind.None, BulkStart.For("c5", Philips));
        Assert.Equal(BulkStart.Kind.None, BulkStart.For("c6", Philips));
        Assert.Equal(BulkStart.Kind.None, BulkStart.For("c3", Philips));
        Assert.Equal(BulkStart.Kind.None, BulkStart.For(Board.Completed, Philips));
    }

    [Fact]
    public void ToDoCountsAsWaitingToo()
    {
        // Work on moves a card out of the first column as it does out of the backlog
        Assert.Equal(["c1", "c2"], BulkStart.WorkLists(Default));
        Assert.Equal(BulkStart.Kind.Work, BulkStart.For("c1", Default));
    }

    [Fact]
    public void InProgressWorkAllTakesTheBacklogAndToDoDoesNot()
    {
        // WOR-0218: a board whose first column is In Progress counted nothing, the backlog being Improve All's
        Assert.Equal(["c2", Board.Backlog], BulkStart.Sources("c2", Philips));
        Assert.Equal(["c1", "c2", Board.Backlog], BulkStart.Sources("c2", Default));
        Assert.Equal(["c1", "c2"], BulkStart.Sources("c1", Default));
        Assert.Equal([Board.Backlog], BulkStart.Sources(Board.Backlog, Philips));
        Assert.Equal(["c4"], BulkStart.Sources("c4", Philips));
        Assert.Empty(BulkStart.Sources("c3", Philips));
        Assert.Equal("c2", BulkStart.ButtonList(BulkStart.Kind.Work, Default));
        Assert.Equal("c4", BulkStart.ButtonList(BulkStart.Kind.Qa, Philips));
        Assert.Null(BulkStart.ButtonList(BulkStart.Kind.Qa, Default));
        Assert.Null(BulkStart.ButtonList(BulkStart.Kind.Work, [new("c1", "Done")]));
    }

    [Fact]
    public void QaRunAllSitsOnTheQaColumnOnly()
    {
        Assert.Equal("c4", BulkStart.QaList(Philips));
        Assert.Equal(BulkStart.Kind.Qa, BulkStart.For("c4", Philips));
        Assert.Null(BulkStart.QaList(Default));
    }

    [Fact]
    public void NeverTheDoneColumn()
    {
        Assert.Empty(BulkStart.WorkLists([new("c1", "Done")]));
        Assert.Empty(BulkStart.WorkLists([]));
    }

    [Fact]
    public void AsksAboveThree()
    {
        Assert.False(BulkStart.NeedsAsking(3));
        Assert.True(BulkStart.NeedsAsking(4));
        Assert.Equal("▶ Work All (5)", BulkStart.Label(BulkStart.Kind.Work, 5));
        Assert.Equal("🧪 QA Run All (0)", BulkStart.Label(BulkStart.Kind.Qa, 0));
        Assert.Equal("✦ Improve All (3)", BulkStart.Label(BulkStart.Kind.Improve, 3));
        Assert.Equal("Started improve on A-1", BulkStart.Summary(BulkStart.Kind.Improve, ["A-1"], []));
    }

    [Fact]
    public void SummarySaysWhoStartedAndWhoDidNot()
    {
        Assert.Equal("Started work on 2 cards: A-1, A-2", BulkStart.Summary(BulkStart.Kind.Work, ["A-1", "A-2"], []));
        Assert.Equal("Started QA on A-1; couldn't start A-2 (no claude)", BulkStart.Summary(BulkStart.Kind.Qa, ["A-1"], [("A-2", "no claude")]));
    }

    [Fact]
    public void QaRunAllLeavesOutACardWhoseAgentIsStillAtIt()
    {
        // WOR-0272: a QA card whose agent is mid-turn or waiting on a background task isn't ready to check
        Assert.Equal("its agent is working", BulkStart.Busy(live: true, working: true, background: false, needsYou: false, pending: false));
        Assert.Equal("its agent is waiting on a background task", BulkStart.Busy(live: true, working: false, background: true, needsYou: false, pending: false));
        Assert.Equal("its agent is waiting on you", BulkStart.Busy(live: true, working: false, background: false, needsYou: true, pending: false));
        Assert.Equal("its agent is waiting to start", BulkStart.Busy(live: true, working: false, background: false, needsYou: false, pending: true));
        Assert.Equal("its agent is still on it", BulkStart.Busy(live: true, working: false, background: false, needsYou: false, pending: false));
        // no agent, or one whose turn ended with nothing left running: QA runs
        Assert.Null(BulkStart.Busy(live: false, working: false, background: false, needsYou: false, pending: false));
    }

    [Fact]
    public void QaRunAllNamesTheBusyCardsItLeftOut()
    {
        Assert.Equal("🧪 QA Run All (1, 2 busy)", BulkStart.Label(BulkStart.Kind.Qa, 1, busy: 2));
        Assert.Equal("🧪 QA Run All (1)", BulkStart.Label(BulkStart.Kind.Qa, 1, busy: 0));
        Assert.Equal("Started QA on A-1; left out A-2 (its agent is working), A-3 (its agent is waiting on a background task)",
            BulkStart.Summary(BulkStart.Kind.Qa, ["A-1"], [], busy: [("A-2", "its agent is working"), ("A-3", "its agent is waiting on a background task")]));
    }
}
