using System.Text.RegularExpressions;

namespace Darg.Core.Tests;

public sealed class AgentsNeverEditBoardJsonTests
{
    static readonly Regex Forbidden = new(
        @"nextId|board\.json'?s? order|\border\.\w|\border \{|""order""|into that column|move its id", RegexOptions.IgnoreCase);

    const string File = "C:/b/Main/items/WOR-0001 - A card.md";

    static Card Made(string status = "In Progress", string? rank = null) =>
        new("WOR-0001", "A card", status, "", "Task", [], "WOR-0001 - A card.md", "Some description.") { Rank = rank };

    [Fact]
    public void No_prompt_the_core_builds_mentions_board_json_order_or_nextId()
    {
        var prompts = new Dictionary<string, string>
        {
            ["card agent with a QA column and an attention column"] =
                ReportStore.Rules("C:/r/reports", Made(), "QA Ready", "a70fb8f17e", "For Human Attention"),
            ["card agent with no QA column"] = ReportStore.Rules("C:/r/reports", Made(), null, null),
            ["QA check"] = ReportStore.CheckPrompt("Darg", Made("QA Ready"), File),
            ["QA run"] = ReportStore.QaRunPrompt("Darg", Made("QA Ready"), File, "Done", "For Human Attention", "needs more work"),
            ["rework"] = ReportStore.ReworkPreface("The button is grey."),
            ["wrap up"] = Stories.Prompt("Darg", "C:/b/Main", new Column("c4", "Done"), [Made("Done")], [], [], "C:/docs/Stories", null, []),
            ["decision rules"] = CardDecision.Rules("For Human Attention"),
            ["decision nudge"] = CardDecision.Nudge(Made("For Human Attention"), File, "For Human Attention"),
            ["decision draft"] = CardDecision.DraftPrompt(Made("For Human Attention"), "Some text.", "For Human Attention"),
        };
        foreach (var (name, text) in prompts)
            Assert.False(Forbidden.IsMatch(text), $"{name} says \"{Forbidden.Match(text).Value}\", which tells the agent to edit board.json: {text}");
    }

    [Fact]
    public void A_wrap_up_story_goes_above_every_card_in_done_when_it_is_ranked_above_the_top_one()
    {
        var done = new Column("c4", "Done");
        var prompt = Stories.Prompt("Darg", "C:/b/Main", done, [Made("Done", "V")], [], [], null, null, [],
            allInDone: [Made("Done", "B"), Made("Done", "V")]);
        var key = CardRank.Before("B");
        Assert.Contains($"\"rank\": \"{key}\"", prompt);
        Assert.True(string.CompareOrdinal(key, "B") < 0);
    }

    [Fact]
    public void A_wrap_up_prompt_names_new_card_with_the_board_the_cards_are_on_and_its_done_column()
    {
        var prompt = Stories.Prompt("Darg", "C:/b/Main", new Column("c4", "Done"), [Made("Done")], [], [], null, null, []);
        Assert.Contains("POST $DARG_API/new-card", prompt);
        Assert.Contains("\"board\": \"Main\", \"column\": \"done\", \"type\": \"Story\"", prompt);
    }
}
