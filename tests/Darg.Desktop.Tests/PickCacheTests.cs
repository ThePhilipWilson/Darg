using Avalonia.Headless.XUnit;
using Darg.Core;

namespace Darg.Desktop.Tests;

public class PickCacheTests
{
    [AvaloniaFact]
    public async Task A_repeat_start_on_an_unchanged_card_asks_no_haiku_and_an_edit_asks_again()
    {
        using var app = DargApp.Make();
        File.WriteAllText(ModelProfiles.FilePath(app.Home), ModelProfiles.Starter);
        var card = app.Card("fix the logo aliasing", "To Do", "The logo's edges are jagged.");
        await app.Start();

        int Picks() => app.ClaudeCalls().Count(c => (string?)c["kind"] == "ask" && ((string?)c["text"] ?? "").Contains("Pick its profile"));
        async Task WorkOnce(int prompts)
        {
            using var turns = app.HoldTurns();
            await app.Api("work-on", new { project = "proj", card = card.Id });
            await app.Until(() => app.Prompts().Count >= prompts, $"agent {prompts} to be sent its prompt");
            Assert.Equal("Standard", app.Agents.Agents.Last().Profile);
            turns.Release();
            await app.Until(() => app.Agents.Agents.Count == 0, $"agent {prompts} to finish");
        }

        await WorkOnce(1);
        Assert.Equal(1, Picks());

        await WorkOnce(2);
        Assert.Equal(1, Picks());

        var file = Directory.GetFiles(Path.Combine(app.BoardFolder, "items"), $"{card.Id}*.md").Single();
        File.WriteAllText(file, File.ReadAllText(file).Replace("The logo's edges are jagged.", "The logo's edges are jagged at 2x."));
        app.Board.ReloadAll();
        await app.Until(() => app.Board.Lists.SelectMany(l => l.Cards).Any(t => t.Card.Id == card.Id && t.Card.Description.Contains("2x")),
            "the board to read the edited card");
        await WorkOnce(3);
        Assert.Equal(2, Picks());

        File.AppendAllText(ModelProfiles.FilePath(app.Home), "\n# edited\n");
        await WorkOnce(4);
        Assert.Equal(3, Picks());

        await WorkOnce(5);
        Assert.Equal(3, Picks());
        Assert.Equal("", app.Crashes());
    }
}
