using Darg.Core;

namespace Darg.Core.Tests;

public sealed class MistakeGateTests
{
    readonly MemoryFileStore _files = new();
    readonly string _board = Path.Combine(Path.GetTempPath(), "darg-mem-gate", "boards", "Main");

    static string Entry(int n, string category) =>
        $"### 2026-12-{n:00}: Mistake number {n}\n\n- **Caught by:** user\n- **Category:** `{category}`\n- **What was wrong:** it was wrong {n} times.\n\n";

    static List<Mistake> Log(params (int N, string Category)[] entries) =>
        MistakeLog.Parse("## Entries\n\n" + string.Concat(entries.Select(e => Entry(e.N, e.Category))));

    List<BoardCard> Cards() => CardIndex.Cards("Main", BoardStore.Load(_files, _board));

    void MakeDue(List<Mistake> log)
    {
        foreach (var g in MistakeGate.Due(log, Cards())) BoardStore.Create(_files, _board, g.Title, g.Description, g.Labels);
    }

    public MistakeGateTests() => BoardStore.CreateBoard(_files, Path.GetDirectoryName(_board)!, "Main", ["To Do", "In Progress", "Done"], "MAI");

    [Fact]
    public void Three_of_a_class_make_one_card_quoting_the_three_entries_and_a_fourth_makes_no_second()
    {
        var log = Log((1, "tooling-error"), (2, "tooling-error"));
        MakeDue(log);
        Assert.Empty(Cards());

        log = Log((1, "tooling-error"), (2, "tooling-error"), (3, "tooling-error"));
        MakeDue(log);
        var card = Assert.Single(Cards()).Card;
        Assert.Contains("mistakes", card.Labels);
        Assert.Contains("gate:tooling-error", card.Labels);
        foreach (var n in new[] { 1, 2, 3 }) Assert.Contains($"Mistake number {n}", card.Description);
        Assert.Contains("it was wrong 2 times", card.Description);

        MakeDue(log);
        MakeDue(Log((1, "tooling-error"), (2, "tooling-error"), (3, "tooling-error"), (4, "tooling-error")));
        Assert.Single(Cards());
    }

    [Fact]
    public void The_card_asks_for_the_highest_level_fix_in_order_and_for_proof_the_check_fails()
    {
        var text = MistakeGate.Describe("plan-drift", 3, Log((1, "plan-drift"), (2, "plan-drift"), (3, "plan-drift")));
        var order = new[] { "architecture", "types", "analyzer", "a test", "docs" }.Select(w => text.IndexOf(w, StringComparison.Ordinal)).ToList();
        Assert.All(order, i => Assert.True(i >= 0));
        Assert.Equal(order.OrderBy(i => i), order);
        Assert.Contains("prove the check fails", text, StringComparison.OrdinalIgnoreCase);
        Assert.Contains("real past mistakes", text);
        Assert.Contains("rule text", text);
        Assert.Contains("**What is wanted:**", text);
        Assert.Contains("**Where:**", text);
        Assert.Contains("**Done when:**", text);
    }

    [Fact]
    public void Each_class_gets_its_own_card_and_a_class_under_three_gets_none()
    {
        var log = Log((1, "a-class"), (2, "a-class"), (3, "a-class"), (4, "b-class"), (5, "b-class"), (6, "b-class"), (7, "c-class"));
        var due = MistakeGate.Due(log, Cards());
        Assert.Equal(["a-class", "b-class"], due.Select(d => d.Category).Order());
    }

    [Fact]
    public void A_done_card_lets_the_class_be_gated_again_only_once_it_has_grown()
    {
        var three = Log((1, "a-class"), (2, "a-class"), (3, "a-class"));
        MakeDue(three);
        var made = Assert.Single(Cards()).Card;
        BoardStore.MoveToDone(_files, _board, made.Id);
        Assert.Empty(MistakeGate.Due(three, Cards()));
        Assert.Single(MistakeGate.Due(Log((1, "a-class"), (2, "a-class"), (3, "a-class"), (4, "a-class")), Cards()));
    }

    [Fact]
    public void A_card_made_for_one_class_does_not_hold_back_another()
    {
        MakeDue(Log((1, "a-class"), (2, "a-class"), (3, "a-class")));
        var both = Log((1, "a-class"), (2, "a-class"), (3, "a-class"), (4, "b-class"), (5, "b-class"), (6, "b-class"));
        Assert.Equal(["b-class"], MistakeGate.Due(both, Cards()).Select(d => d.Category));
    }
}
