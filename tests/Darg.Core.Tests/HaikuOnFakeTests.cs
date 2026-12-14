using Darg.Core;

namespace Darg.Core.Tests;

/// <summary>WOR-0524: every Haiku question (chat title, model pick, story placing, ticket title, card decision draft) goes
/// through the launcher it is handed, so none starts a claude process: the fake launcher sees each prompt on stdin.</summary>
public class HaikuOnFakeTests
{
    static FakeAgentLauncher Answering(string text) => new()
    {
        OnCreate = p => p.OnInputClosed = q =>
        {
            q.Say(System.Text.Json.JsonSerializer.Serialize(new { type = "result", is_error = false, result = text }));
            q.Exit(0);
        },
    };

    static void SawOneQuestion(FakeAgentLauncher l, string contains)
    {
        var p = Assert.Single(l.Made);
        Assert.True(p.Started);
        Assert.Contains(contains, string.Join("\n", p.Written));
        Assert.Equal("fake-claude", p.Launch.FileName);
        Assert.True(p.Launch.HasArg("haiku"));
        Assert.Null(p.Launch.WorkingDirectory); // the fake has no disk to make Haiku's scratch folder on
    }

    [Fact]
    public async Task ChatTitle_asks_through_the_launcher()
    {
        var l = Answering("Fix the login page");
        Assert.Equal("Fix the login page", await ChatTitle.Make("please fix the login page crash", launcher: l));
        SawOneQuestion(l, "login page crash");
    }

    [Fact]
    public async Task ModelPick_asks_through_the_launcher()
    {
        var set = ModelProfiles.Parse("""
            # Profiles

            ## Quick
            Model: haiku
            Use for: small edits

            ## Deep
            Model: opus
            Use for: designs and vague tasks
            """);
        var l = Answering("Deep");
        var pick = await ModelProfiles.Pick(set, new AgentJob(JobKinds.Chat, "WOR-0524 launcher pick, text unique to this test"), launcher: l);
        Assert.Equal("Deep", pick?.Profile.Name);
        SawOneQuestion(l, "WOR-0524 launcher pick");
    }

    [Fact]
    public async Task TicketTitle_asks_through_the_launcher()
    {
        var l = Answering("Tidy the sync footer");
        Assert.Equal("Tidy the sync footer", await TicketTitle.Suggest("the sync footer needs tidying up a bit", launcher: l));
        SawOneQuestion(l, "sync footer");
    }

    [Fact]
    public async Task StoryPlacing_asks_through_the_launcher()
    {
        var l = Answering("Sync");
        var card = new Card("X-0001", "Sync footer wording", "Backlog", "", "", [], "x.md", "");
        await StoryBoards.Suggest(card, [("Sync", ["Sync round"])], launcher: l);
        SawOneQuestion(l, "Sync footer wording");
    }

    [Fact]
    public async Task CardDecisionDraft_asks_through_the_launcher()
    {
        var l = Answering("nothing usable");
        var card = new Card("X-0002", "Pick a colour", "For Human Attention", "", "", [], "x.md", "");
        await CardDecision.Draft(card, "Pick a colour for the tab.", "For Human Attention", launcher: l);
        SawOneQuestion(l, "Pick a colour");
    }

    [Fact]
    public async Task No_claude_means_no_answer_and_no_process()
    {
        var l = new FakeAgentLauncher { Claude = null };
        Assert.Null(await Haiku.Ask("anything", TimeSpan.FromSeconds(5), l));
        Assert.Empty(l.Made);
    }
}
