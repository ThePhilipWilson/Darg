using System.Text.Json.Nodes;
using Avalonia.Headless.XUnit;
using Darg.Core;
using Darg.Desktop.ViewModels;

namespace Darg.Desktop.Tests;

/// <summary>WOR-0551: the new-board command makes a board as the Make board button does, so the sorting agent writes no board.json.</summary>
public class NewBoardApiTests
{
    [AvaloniaFact]
    public async Task New_board_makes_a_board_with_its_columns_and_prefix()
    {
        using var app = DargApp.Make();
        await app.Start();

        var said = JsonNode.Parse(await app.Api("new-board", new { project = "proj", name = "Sync work", columns = new[] { "To Do", "Doing", "Done" }, prefix = "snc" }))!;
        Assert.Equal("Sync work", (string?)said["board"]);
        Assert.Equal("SNC", (string?)said["prefix"]);

        var folder = Path.Combine(app.Boards, "Sync work");
        Assert.True(Directory.Exists(Path.Combine(folder, "items")));
        var json = JsonNode.Parse(File.ReadAllText(Path.Combine(folder, "board.json")))!;
        Assert.Equal("SNC", (string?)json["prefix"]);
        // Darg adds its For Human Attention column before the last one as it reads a board, so the three given are in order, not the only ones.
        var names = json["columns"]!.AsArray().Select(c => (string?)c!["name"]).ToList();
        Assert.Equal(["To Do", "Doing", "Done"], names.Where(n => n != "For Human Attention"));
        Assert.Equal(["To Do", "Doing", "Done"], said["columns"]!.AsArray().Select(c => (string?)c).Where(n => n != "For Human Attention"));
        Assert.Contains("Sync work", BoardStore.List(DiskFileStore.Instance, app.Boards));
    }

    [AvaloniaFact]
    public async Task New_board_refuses_a_name_already_there()
    {
        using var app = DargApp.Make();
        await app.Start();
        await app.Api("new-board", new { project = "proj", name = "Phone" });
        await Assert.ThrowsAnyAsync<Exception>(() => app.Api("new-board", new { project = "proj", name = "Phone" }));
    }

    [Fact]
    public void The_sort_prompt_names_new_board_and_never_tells_an_agent_to_write_a_board_json()
    {
        var prompt = BoardViewModel.SortPrompt("Proj", @"C:\b", ["Main"], [], null);
        Assert.Contains("new-board", prompt);
        Assert.DoesNotContain("A board is a folder with board.json", prompt);
        Assert.DoesNotContain("write board.json", prompt);
        Assert.Contains("never by writing", prompt);
    }
}
