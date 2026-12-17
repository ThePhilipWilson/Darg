using System.Text.Json.Nodes;
using Avalonia.Headless.XUnit;
using Darg.Core;

namespace Darg.Desktop.Tests;

public class NewCardTests
{
    internal const string Description =
        "**What is wanted:** a button on the board's menu that saves every card as one row of a CSV file, so the board can go into a spreadsheet.\n" +
        "**Where:** `src/Darg.Desktop/Views/BoardView.axaml` and the board's view model.\n" +
        "**Done when:** the button saves a file holding a row per card.";

    [AvaloniaFact]
    public async Task One_call_makes_a_well_formed_card_in_the_backlog_and_returns_its_id()
    {
        using var app = DargApp.Make();
        await app.Start();

        var reply = JsonNode.Parse(await app.Api("new-card", new
        {
            project = "proj", title = "Export the board as CSV", description = Description,
            type = "story", labels = new[] { "fettle", "board view" }, priority = "High",
        }))!.AsObject();

        var id = (string)reply["id"]!;
        Assert.Equal("T-0001", id);
        Assert.Equal("Main", (string?)reply["board"]);
        Assert.False((bool)reply["placing"]!);
        var card = app.Read(id);
        Assert.Equal("Export the board as CSV", card.Title);
        Assert.Equal("Backlog", card.Status);
        Assert.Equal("Story", card.Type);
        Assert.Equal("High", card.Priority);
        Assert.Equal(["fettle", "board view"], card.Labels);
        Assert.Equal(Description, card.Description.Trim().Replace("\r\n", "\n"));
        Assert.Equal(Path.Combine(app.BoardFolder, "items", card.File), (string)reply["file"]!, ignoreCase: true);
        Assert.True(File.Exists((string)reply["file"]!));
        Assert.Contains(id, BoardStore.Load(DiskFileStore.Instance, app.BoardFolder).Lists[Board.Backlog].Select(c => c.Id));

        await app.Api("show", new { project = "proj", section = "Board", card = id });
        Assert.Equal(id, app.Board.Editor?.Heading);
        Assert.Equal("", app.Crashes());
    }

    [AvaloniaFact]
    public async Task Labels_can_be_one_string_and_the_type_is_guessed_from_the_words()
    {
        using var app = DargApp.Make();
        await app.Start();

        var id = (string)JsonNode.Parse(await app.Api("new-card", new
        {
            project = "proj", title = "Fettle's box crashes when dragged", labels = "fettle, ui polish", description = Description,
        }))!["id"]!;

        var card = app.Read(id);
        Assert.Equal("Bug", card.Type);
        Assert.Equal(["fettle", "ui polish"], card.Labels);
    }

    [AvaloniaFact]
    public async Task A_bad_type_or_no_title_is_refused_and_makes_nothing()
    {
        using var app = DargApp.Make();
        await app.Start();

        var bad = await Assert.ThrowsAsync<InvalidOperationException>(() => app.Api("new-card", new { project = "proj", title = "x", type = "epic" }));
        Assert.Contains("No card type", bad.Message);
        var none = await Assert.ThrowsAsync<InvalidOperationException>(() => app.Api("new-card", new { project = "proj" }));
        Assert.Contains("title", none.Message);
        Assert.Empty(BoardStore.ReadCards(DiskFileStore.Instance, app.BoardFolder));
    }

    [AvaloniaFact]
    public async Task A_card_under_amber_is_refused_saying_what_is_missing_and_one_made_shows_amber_or_better()
    {
        using var app = DargApp.Make();
        await app.Start();

        var thin = await Assert.ThrowsAsync<InvalidOperationException>(() =>
            app.Api("new-card", new { project = "proj", title = "Export the board as CSV", description = "A button on the board's menu." }));
        Assert.Contains("Nothing was made", thin.Message);
        Assert.Contains("**Where:**", thin.Message);
        Assert.Contains("**Done when:**", thin.Message);
        await Assert.ThrowsAsync<InvalidOperationException>(() => app.Api("new-card", new { project = "proj", title = "Export the board as CSV" }));
        Assert.Empty(BoardStore.ReadCards(DiskFileStore.Instance, app.BoardFolder));

        var amber = JsonNode.Parse(await app.Api("new-card", new
        {
            project = "proj", title = "Export the board as CSV",
            description = "## What is wanted\nA button on the board's menu that saves every card as one row of a CSV file, so the board can go into a spreadsheet.\n\n## Done when\n- The file holds a row per card.",
        }))!;
        Assert.Equal("amber", TicketQuality.Score(app.Read((string)amber["id"]!)).Colour);
        var green = JsonNode.Parse(await app.Api("new-card", new { project = "proj", title = "Export the board as CSV", description = Description, labels = "board" }))!;
        Assert.Equal("green", TicketQuality.Score(app.Read((string)green["id"]!)).Colour);

        var quick = JsonNode.Parse(await app.Api("new-card", new { project = "proj", title = "Sort the backlog", column = "backlog" }))!;
        Assert.Equal("Sort the backlog", app.Read((string)quick["id"]!).Title);
    }

    [AvaloniaFact]
    public async Task Fettle_is_told_to_write_what_where_and_done_when()
    {
        using var app = DargApp.Make();
        await app.Start();
        var fettle = app.Main.Mascot;
        fettle.Compose = "make a card for the CSV export";
        fettle.SendCommand.Execute(null);
        await app.Until(() => app.ClaudeCalls().Any(c => (string?)c["kind"] == "start"), "Fettle's process to start");
        var args = app.ClaudeCalls().First(c => (string?)c["kind"] == "start")["args"]!.AsArray().Select(a => (string)a!).ToList();
        var briefing = File.ReadAllText(args[args.IndexOf("--append-system-prompt-file") + 1]);
        Assert.Contains(TicketQuality.Shape, briefing);
        Assert.Contains("refuses a description under amber", briefing);
        Assert.Contains("{id,name}", briefing);
    }

    [AvaloniaFact]
    public async Task With_story_boards_Haiku_is_asked_where_the_card_goes()
    {
        using var app = DargApp.Make();
        BoardStore.CreateBoard(DiskFileStore.Instance, app.Boards, "Art", DargApp.Columns, "T");
        await app.Start();

        var reply = JsonNode.Parse(await app.Api("new-card", new { project = "proj", title = "Paint the splash screen", description = Description }))!.AsObject();

        Assert.Equal("Main", (string?)reply["board"]);
        Assert.True((bool)reply["placing"]!);
        await app.Until(() => app.ClaudeCalls().Any(c => (string?)c["kind"] == "ask" && ((string?)c["text"] ?? "").Contains("Paint the splash screen")),
            "Haiku asked which story board the new card fits");
    }

    [AvaloniaFact]
    public async Task A_Haiku_question_starts_no_MCP_servers()
    {
        using var app = DargApp.Make();
        BoardStore.CreateBoard(DiskFileStore.Instance, app.Boards, "Art", DargApp.Columns, "T");
        await app.Start();

        await app.Api("new-card", new { project = "proj", title = "Paint the title screen", description = Description });

        await app.Until(() => app.ClaudeCalls().Any(c => (string?)c["kind"] == "ask"), "a Haiku question");
        var args = app.ClaudeCalls().First(c => (string?)c["kind"] == "ask")["args"]!.AsArray().Select(a => (string)a!).ToList();
        Assert.Contains("--strict-mcp-config", args);
        Assert.DoesNotContain("--mcp-config", args);
        Assert.Equal("", args[args.IndexOf("--setting-sources") + 1]);
        Assert.Equal("json", args[args.IndexOf("--output-format") + 1]);
    }
}
