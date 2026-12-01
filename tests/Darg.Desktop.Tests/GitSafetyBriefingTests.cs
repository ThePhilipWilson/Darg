using System.Text.Json.Nodes;
using Avalonia.Headless.XUnit;
using Darg.Core;

namespace Darg.Desktop.Tests;

/// <summary>DAR-0008: a planner's pull with rebase in the main checkout once cost 210 cards, and git still writes over a
/// <c>.darg</c> worktree's files (<c>DargCheckoutTests</c>). So every agent is told the two lines: <c>.darg</c> is Darg's,
/// and no pull, rebase, stash or branch switch in the main checkout, stopping when a push is refused.</summary>
public class GitSafetyBriefingTests
{
    static void Carries(string text)
    {
        Assert.Contains(FettleRules.DargIsDargs, text);
        Assert.Contains(FettleRules.MainCheckout, text);
    }

    static List<string> StartArgs(DargApp app, int index) =>
        app.ClaudeCalls().Where(c => (string?)c["kind"] == "start").ElementAt(index)["args"]!.AsArray().Select(a => (string)a!).ToList();

    [AvaloniaFact]
    public async Task A_planners_and_a_card_agents_prompts_carry_both_lines()
    {
        using var app = DargApp.Make();
        var card = app.Card("Export the board", "To Do");
        await app.Start();

        await app.Api("plan", new { project = "proj", idea = "Themes: colours to pick from FAKE_PLAN" });
        await app.Until(() => app.Prompts().Any(p => p.Contains("Themes: colours")), "the planner to be sent its prompt");
        Carries(app.Prompts().Single(p => p.Contains("Themes: colours")));

        await app.Api("work-on", new { project = "proj", card = card.Id });
        await app.Until(() => app.Prompts().Any(p => p.Contains(card.Id)), "the card agent to be sent its card");
        Carries(app.Prompts().Single(p => p.Contains(card.Id)));
        Assert.Equal("", app.Crashes());
    }

    [AvaloniaFact]
    public async Task A_chat_and_Fettle_are_told_both_lines_in_their_briefings()
    {
        using var app = DargApp.Make();
        await app.Start();

        await app.Api("start-agent", new { project = "proj", prompt = "look at the code" });
        await app.Until(() => app.ClaudeCalls().Any(c => (string?)c["kind"] == "start"), "the chat's process to start");
        var chat = StartArgs(app, 0);
        Carries(chat[chat.IndexOf("--append-system-prompt") + 1]);

        var fettle = app.Main.Mascot;
        fettle.Compose = "what's on the board?";
        fettle.SendCommand.Execute(null);
        await app.Until(() => app.ClaudeCalls().Count(c => (string?)c["kind"] == "start") >= 2, "Fettle's process to start");
        var args = StartArgs(app, 1);
        Carries(File.ReadAllText(args[args.IndexOf("--append-system-prompt-file") + 1]));
        Assert.Equal("", app.Crashes());
    }
}
