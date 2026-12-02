using Darg.Core;

namespace Darg.Core.Tests;

public sealed class UsageLimitTests
{
    // 16 Nov 2026, 17:19 in London (GMT, so UTC+0)
    static readonly DateTimeOffset Now = new(2026, 11, 16, 17, 19, 0, TimeSpan.Zero);

    [Theory]
    [InlineData("You've hit your 5-hour limit · resets 6:20pm (Europe/London)")]
    [InlineData("You've hit your session limit · resets 5:30am (Europe/London)")]
    [InlineData("You've hit your weekly limit · resets Nov 20, 5pm (Europe/London)")]
    [InlineData("You've hit your limit · resets 3pm")]
    [InlineData("Claude AI usage limit reached|1757036400")]
    [InlineData("5-hour limit reached ∙ resets 3am")]
    [InlineData("Your org is out of usage · contact your admin")]
    public void Knows_a_usage_limit(string text) => Assert.True(UsageLimit.IsLimit(text));

    [Theory]
    [InlineData("API Error: 500 Internal server error")]
    [InlineData("Prompt is too long")]
    [InlineData("")]
    public void Other_errors_are_not_a_limit(string text) => Assert.False(UsageLimit.IsLimit(text));

    [Fact]
    public void A_normal_turn_quoting_the_limit_is_not_stopped_by_it()
    {
        const string said = "The usage limit resets when you've hit your 5-hour limit, so wait.";
        Assert.False(UsageLimit.StoppedByLimit(false, said, false, said));
        Assert.False(UsageLimit.StoppedByLimit(false, "done", false, said));
    }

    [Fact]
    public void An_errored_turn_is_stopped_by_a_limit_event_or_its_text()
    {
        Assert.True(UsageLimit.StoppedByLimit(true, "", true, null));
        Assert.True(UsageLimit.StoppedByLimit(true, "You've hit your 5-hour limit · resets 6:20pm (Europe/London)", false, null));
        Assert.False(UsageLimit.StoppedByLimit(true, "API Error: 500", false, "ok"));
    }

    [Fact]
    public void A_time_later_today_is_today() =>
        Assert.Equal(new DateTimeOffset(2026, 11, 16, 18, 20, 0, TimeSpan.Zero),
            UsageLimit.ResetFrom("You've hit your 5-hour limit · resets 6:20pm (Europe/London)", Now));

    [Fact]
    public void A_time_already_gone_is_tomorrow() =>
        Assert.Equal(new DateTimeOffset(2026, 11, 17, 5, 30, 0, TimeSpan.Zero),
            UsageLimit.ResetFrom("You've hit your session limit · resets 5:30am (Europe/London)", Now));

    [Fact]
    public void The_named_zone_is_used() =>
        // 9am in New York is 2pm in London in November
        Assert.Equal(new DateTimeOffset(2026, 11, 17, 9, 0, 0, TimeSpan.FromHours(-5)),
            UsageLimit.ResetFrom("You've hit your limit · resets 9am (America/New_York)", Now));

    [Fact]
    public void A_date_is_read() =>
        Assert.Equal(new DateTimeOffset(2026, 11, 20, 17, 0, 0, TimeSpan.Zero),
            UsageLimit.ResetFrom("You've hit your weekly limit · resets Nov 20, 5pm (Europe/London)", Now));

    [Fact]
    public void A_date_early_next_year_is_next_year() =>
        Assert.Equal(new DateTimeOffset(2027, 1, 2, 17, 0, 0, TimeSpan.Zero),
            UsageLimit.ResetFrom("resets Jan 2 at 5pm (Europe/London)", new DateTimeOffset(2026, 12, 30, 12, 0, 0, TimeSpan.Zero)));

    [Fact]
    public void An_epoch_is_read() =>
        Assert.Equal(DateTimeOffset.FromUnixTimeSeconds(1757036400), UsageLimit.ResetFrom("Claude AI usage limit reached|1757036400", Now));

    [Fact]
    public void No_time_said_gives_null() => Assert.Null(UsageLimit.ResetFrom("Your org is out of usage", Now));

    [Fact]
    public void Carries_on_after_the_reported_reset_first()
    {
        var reported = Now.AddHours(2);
        Assert.Equal(reported + UsageLimit.Margin, UsageLimit.ContinueAt(reported, "resets 9pm (Europe/London)", Now));
        Assert.Equal(new DateTimeOffset(2026, 11, 16, 21, 0, 0, TimeSpan.Zero) + UsageLimit.Margin,
            UsageLimit.ContinueAt(null, "resets 9pm (Europe/London)", Now));
        Assert.Equal(Now + UsageLimit.Unknown, UsageLimit.ContinueAt(null, "out of usage", Now));
    }

    /// <summary>WOR-0271: a project's auto-continue on makes a turn stopped by the limit carry on by itself at the reset; off,
    /// only a turn sent at a reset or a flow's stage does, as before, and anything else waits for the person.</summary>
    [Theory]
    [InlineData(false, false, true, true)]   // auto-continue on: carries on by itself
    [InlineData(false, false, false, false)] // off: waits for the person
    [InlineData(true, false, false, true)]   // a turn sent at the reset hit a limit again
    [InlineData(false, true, false, true)]   // a flow's stage
    public void Auto_continue_decides_whether_a_limited_agent_carries_on_by_itself(bool sentAtReset, bool inFlow, bool autoContinue, bool carriesOn) =>
        Assert.Equal(carriesOn, UsageLimit.CarriesOnByItself(sentAtReset, inFlow, autoContinue));

    [Fact]
    public void Auto_continue_is_saved_per_project()
    {
        var dir = Path.Combine(Path.GetTempPath(), "darg-autocontinue-" + Guid.NewGuid().ToString("N"));
        try
        {
            new InstanceConfig { Projects = [new ProjectConfig { Id = "on", AutoContinue = true }, new ProjectConfig { Id = "off" }] }.Save(dir);
            Assert.Contains("\"autoContinue\": true", File.ReadAllText(InstanceConfig.FilePath(dir)));
            var read = InstanceConfig.Load(dir).Projects;
            Assert.True(read.Single(p => p.Id == "on").AutoContinue);
            Assert.Null(read.Single(p => p.Id == "off").AutoContinue);
        }
        finally { Directory.Delete(dir, true); }
    }

    [Fact]
    public void A_rate_limit_event_is_parsed()
    {
        var e = Assert.IsType<UsageLimited>(Assert.Single(StreamParser.Parse(
            """{"type":"rate_limit_event","rate_limit_info":{"status":"rejected","resetsAt":1763317200,"rateLimitType":"five_hour","unifiedRateLimitFallbackAvailable":false},"uuid":"u","session_id":"s"}""")));
        Assert.True(e.Rejected);
        Assert.Equal(DateTimeOffset.FromUnixTimeSeconds(1763317200), e.ResetsAt);
        Assert.Equal("five_hour", e.Kind);
        Assert.False(Assert.IsType<UsageLimited>(Assert.Single(StreamParser.Parse(
            """{"type":"rate_limit_event","rate_limit_info":{"status":"allowed"}}"""))).Rejected);
    }
}
