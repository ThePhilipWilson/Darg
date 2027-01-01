using Darg.Core;

namespace Darg.Core.Tests;

public class DecisionsTests
{

    [Fact]
    public void BriefingIsSafeOnACommandLineAndNamesTheTool()
    {
        Assert.DoesNotContain(Decisions.Briefing, c => c is '<' or '>' or '"' or '&' or '|');
        Assert.Contains("AskUserQuestion", Decisions.Briefing);
    }

    [Fact]
    public void ThreeBriefingsCarryTheItemRule()
    {
        Assert.Contains("about 30 words", Decisions.Briefing);
        Assert.Contains("never a count in place of a list", Decisions.Briefing, StringComparison.OrdinalIgnoreCase);
        var rules = Darg.Core.Boards.CardDecision.Rules("For Human Attention");
        Assert.Contains("about 30 words", rules);
        Assert.Contains("the risk", rules);
        var card = new Card("X-1", "t", "Doing", "", "Task", [], "X-1.md", "d");
        var report = ReportStore.Rules("C:/r", card, "QA Ready", null);
        Assert.Contains("## Left", report);
        Assert.Contains("about 30 words", report);
        Assert.Contains("never a count in place of a list", report);
    }

    [Fact]
    public void DecisionWrittenToTheNewShapeStillParses()
    {
        var d = Darg.Core.Boards.CardDecision.Read(
            "# X-1: t\n\n## Description\n\nd\n\n## Decision\n\n" +
            "**Question:** Ship the flat list?\n**Asked by:** agent abc, 2027-01-01 10:00\n\n" +
            "- **Ship it** (recommended) → done: my pick, tests pass on three shards, risk is a narrow window layout, it changes nothing for you.\n" +
            "- **Hold** → stay: wait for your look.\n\n" +
            "**Context:** one sentence.\n\n## How to check\n\nx\n")!;
        Assert.True(d.Valid);
        Assert.Equal("Ship it", d.Options[0].Label);
        Assert.Contains("risk is a narrow window layout", d.Options[0].Description);
    }

    [Fact]
    public void DefaultContextShowsTheBriefing()
    {
        var folder = Path.Combine(Path.GetTempPath(), "darg-decisions-" + Guid.NewGuid().ToString("N")[..6]);
        Directory.CreateDirectory(folder);
        try
        {
            var text = DefaultContext.Build(new ProjectConfig { Id = "p", Name = "P" }, folder, DiskFileStore.Instance, userHome: folder, instanceFolder: folder, mcpSources: new McpServers.Sources(folder, Path.Combine(folder, ".claude.json"), Darg.Core.Platform.Adapters.DiskFileStore.Instance));
            Assert.Contains(Decisions.Briefing, text);
        }
        finally { Directory.Delete(folder, true); }
    }
}
