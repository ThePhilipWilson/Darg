#pragma warning disable RS0030, SEAM001 // contract test of a real git repository and the commits in it, which is where a checker stage's findings come from
using Avalonia.Headless.XUnit;
using Darg.Core;

namespace Darg.Desktop.Tests;

public class FlowWeakeningTests
{
    static void Commit(DargApp app, string subject)
    {
        DargApp.Git(app.Repo, "add", "-A");
        DargApp.Git(app.Repo, "-c", "user.name=Darg tests", "-c", "user.email=tests@example.com", "commit", "-q", "-m", subject);
    }

    [AvaloniaFact]
    public async Task A_checker_stage_on_a_card_whose_commits_removed_a_test_is_told_and_one_without_is_not()
    {
        using var app = DargApp.Make();
        var card = app.Card("weaken it", "To Do", "Something.");
        await app.Start();
        var tests = Path.Combine(app.Repo, "tests");
        Directory.CreateDirectory(tests);
        File.WriteAllText(Path.Combine(tests, "FooTests.cs"), "[Fact]\nvoid A() { Assert.True(x); }\n");
        Commit(app, "an earlier test");
        File.WriteAllText(Path.Combine(tests, "FooTests.cs"), "void A() { }\n");
        Commit(app, $"{card.Id}: make it green");
        var flow = new Flow("Solo QA", "", [new FlowStage("QA", "Check it.", "Engineer")], 1);

        app.Agents.RunFlow(flow, "Check the card.", "weakened", cwd: app.Repo, cardId: card.Id);
        await app.Until(() => app.Prompts().Count > 0, "the checker to be sent its prompt");
        Assert.Contains("Tests removed (tests/FooTests.cs)", app.Prompts()[0]);

        var clean = app.Card("clean", "To Do", "Something.");
        app.Agents.RunFlow(flow, "Check the card.", "clean", cwd: app.Repo, cardId: clean.Id);
        await app.Until(() => app.Prompts().Count > 1, "the second checker to be sent its prompt");
        Assert.DoesNotContain("Tests removed", app.Prompts()[1]);
    }
}
