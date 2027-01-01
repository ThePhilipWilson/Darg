using Darg.Core;

namespace Darg.Core.Tests;

public class SinceLookedTests
{
    static readonly DateTime Noon = new(2027, 1, 1, 12, 0, 0);

    static AgentReport Report(string date, string body, bool qa = false) =>
        new("r.md", "PRO-1", "A title", "agent", [], "repo", date, false, body, Qa: qa);

    [Fact]
    public void The_outcome_is_the_first_sentence_of_the_Done_section()
    {
        var r = Report("2027-01-01 10:00", "## Asked\n\nA thing.\n\n## Done\n\n- Fixed the crop. Then checked it.\n\n## Left\n\nNone");
        Assert.Equal("Fixed the crop.", SinceLooked.OutcomeOf(r));
    }

    [Fact]
    public void A_report_with_no_Done_section_gives_its_first_plain_line()
    {
        Assert.Equal("Found nothing wrong", SinceLooked.OutcomeOf(Report("2027-01-01 10:00", "# Title\n\nFound nothing wrong")));
    }

    [Fact]
    public void Only_finished_reports_at_or_after_since_land_and_a_date_alone_counts_for_its_day()
    {
        var since = new DateTime(2027, 1, 1, 12, 0, 0);
        Assert.True(SinceLooked.Landed(Report("2027-01-01 12:00", "x"), since));
        Assert.False(SinceLooked.Landed(Report("2027-01-01 11:59", "x"), since));
        Assert.True(SinceLooked.Landed(Report("2027-01-01", "x"), since));
        Assert.False(SinceLooked.Landed(Report("2026-12-31", "x"), since));
        Assert.False(SinceLooked.Landed(Report("2027-01-01 13:00", "x", qa: true), since));
    }

    [Fact]
    public void The_next_move_answers_an_ask_first_then_a_decision_then_what_is_stuck()
    {
        var ask = new NeedsYouItem(NeedKind.Question, "p", "Proj", "Which board?", AgentName: "Bench");
        var decision = new NeedsYouItem(NeedKind.Decision, "p", "Proj", "Works?", Card: "PRO-2", CardTitle: "Voice");
        var stuck = new SinceStuck("p", "Proj", "queue", "Night", "paused");
        var none = Array.Empty<SinceLanded>();
        Assert.StartsWith("Answer Bench", SinceLooked.Build(Noon, Noon, none, [stuck], [decision, ask]).Next);
        Assert.StartsWith("Decide PRO-2", SinceLooked.Build(Noon, Noon, none, [stuck], [decision]).Next);
        Assert.StartsWith("Look at Night", SinceLooked.Build(Noon, Noon, none, [stuck], []).Next);
    }

    [Fact]
    public void Catch_up_is_a_command_the_phone_may_call()
    {
        Assert.Contains("catch-up", RemoteAccess.Commands);
    }

    [Fact]
    public void A_since_that_is_not_a_date_is_refused()
    {
        Assert.Null(SinceLooked.ParseSince("whenever"));
        Assert.Equal(new DateTime(2027, 1, 1, 14, 30, 0), SinceLooked.ParseSince("2027-01-01 14:30"));
    }
}
