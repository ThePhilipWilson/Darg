using System.Text.Json.Nodes;
using Avalonia.Headless.XUnit;
using Darg.Core;
using Darg.Desktop.ViewModels;

namespace Darg.Desktop.Tests;

public class AgentsMoveByStatusTests
{
    static List<string> ListIds(DargApp app, string column) =>
        BoardStore.Load(DiskFileStore.Instance, app.BoardFolder).Lists[app.ColumnId(column)].Select(c => c.Id).ToList();

    [AvaloniaFact]
    public async Task A_card_agent_moves_its_card_to_QA_by_its_Status_line_alone_and_it_sits_at_the_top_of_QA()
    {
        using var app = DargApp.Make();
        var waiting = app.Card("Already waiting in QA", "QA Ready");
        var card = app.Card("Moved by its agent", "To Do", description: "Do the thing.\nFAKE_MOVE_TO QA Ready");
        await app.Start();
        Assert.Equal([waiting.Id], ListIds(app, "QA Ready"));

        await app.Api("work-on", new { project = "proj", card = card.Id });
        await app.Until(() => app.Read(card.Id).Status == "QA Ready", "the card's agent to move it to QA by its Status line");

        var text = File.ReadAllText(Path.Combine(app.BoardFolder, "items", app.Read(card.Id).File));
        Assert.DoesNotContain("- **Rank:**", text);
        Assert.Equal([card.Id, waiting.Id], ListIds(app, "QA Ready"));
        Assert.Equal("", app.Crashes());
    }

    [AvaloniaFact]
    public async Task Nothing_sent_to_a_card_agent_or_Fettle_tells_it_to_edit_board_json()
    {
        using var app = DargApp.Make();
        var card = app.Card("Moved by its agent", "To Do", description: "Do the thing.\nFAKE_MOVE_TO QA Ready");
        await app.Start();
        await app.Api("work-on", new { project = "proj", card = card.Id });
        await app.Until(() => app.Read(card.Id).Status == "QA Ready", "the card's agent to move it to QA");
        Assert.DoesNotContain(app.Prompts(), p => p.Contains("nextId") || p.Contains("board.json's order") || p.Contains("order.backlog"));

        var fettle = app.Main.Mascot;
        fettle.Compose = "what is on the board";
        fettle.SendCommand.Execute(null);
        await app.Until(() => app.ClaudeCalls().Any(c => (string?)c["kind"] == "start" && ((JsonArray)c["args"]!).Any(a => (string?)a == "--append-system-prompt-file")),
            "Fettle's process to start");
        var args = app.ClaudeCalls().Last(c => (string?)c["kind"] == "start")["args"]!.AsArray().Select(a => (string)a!).ToList();
        var briefing = File.ReadAllText(args[args.IndexOf("--append-system-prompt-file") + 1]);
        Assert.DoesNotContain("nextId", briefing);
        Assert.DoesNotContain("order {", briefing);
        Assert.Contains("new-card", briefing);
    }

    [AvaloniaFact]
    public async Task A_story_made_in_done_is_a_story_with_a_done_line_at_the_top_of_done_at_the_rank_it_is_given()
    {
        using var app = DargApp.Make();
        var older = app.Card("Finished earlier", "Done");
        await app.Start();
        var rank = CardRank.Before(app.Read(older.Id).Rank);

        var reply = JsonNode.Parse(await app.Api("new-card", new
        {
            project = "proj", title = "Look and feel", description = "A story of the look.", board = "Main", column = "done",
            type = "Story", rank,
        }))!.AsObject();

        var id = (string)reply["id"]!;
        var story = app.Read(id);
        Assert.Equal("Story", story.Type);
        Assert.Equal("Done", story.Status);
        Assert.Equal(rank, story.Rank);
        Assert.Contains($"- **Done:** {DateTime.Now:yyyy-MM-dd}", File.ReadAllText(Path.Combine(app.BoardFolder, "items", story.File)));
        Assert.Equal([id, older.Id], ListIds(app, "Done"));
        Assert.Equal("", app.Crashes());
    }

    [AvaloniaFact]
    public async Task A_rank_that_is_not_a_rank_or_comes_with_no_column_is_refused_and_makes_no_card()
    {
        using var app = DargApp.Make();
        await app.Start();

        var bad = await Assert.ThrowsAsync<InvalidOperationException>(() => app.Api("new-card", new
            { project = "proj", title = "x", description = "x", board = "Main", column = "done", rank = "a0" }));
        Assert.Contains("isn't a rank", bad.Message);
        var inbox = await Assert.ThrowsAsync<InvalidOperationException>(() => app.Api("new-card", new
            { project = "proj", title = "x", description = "x", rank = "V" }));
        Assert.Contains("rank goes with board or column", inbox.Message);
        Assert.Empty(BoardStore.ReadCards(DiskFileStore.Instance, app.BoardFolder));
    }

    [Fact]
    public void The_sorting_prompt_moves_cards_by_their_Status_line_and_never_by_board_json()
    {
        var prompt = BoardViewModel.SortPrompt("Darg", "C:/b", ["Main"], [], null);
        Assert.DoesNotContain("nextId", prompt);
        Assert.DoesNotContain("board.json's order", prompt);
        Assert.DoesNotContain("order {", prompt);
        Assert.Contains("take its Rank line out", prompt);
        Assert.Contains("Never edit a board.json to move a card.", prompt);
    }
}
