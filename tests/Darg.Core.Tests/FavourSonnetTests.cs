using Darg.Core;
using Xunit;

namespace Darg.Core.Tests;

/// <summary>WOR-0289: a project can favour Sonnet in the automatic model pick.</summary>
public class FavourSonnetTests
{
    static ProfileSet Starter => ModelProfiles.Parse(ModelProfiles.Starter);
    static ProfileSet WithRules(string rules) => ModelProfiles.Parse(ModelProfiles.Starter + "\n## Rules\n" + rules + "\n");

    [Theory]
    [InlineData(AgentPurposes.Qa)]
    [InlineData(AgentPurposes.Rework)]
    [InlineData(AgentPurposes.Improve)]
    public async Task Check_agents_get_standard_without_asking_haiku(string purpose)
    {
        var job = new AgentJob(JobKinds.Card, "Redesign the whole sync", Purpose: purpose, FavourSonnet: true);
        Assert.False(ModelProfiles.AsksHaiku(Starter, job));
        var pick = await ModelProfiles.Pick(Starter, job);
        Assert.Equal("Standard", pick!.Profile.Name);
    }

    [Fact]
    public async Task A_flow_QA_stage_gets_standard()
    {
        var job = new AgentJob(JobKinds.Flow, "x", Role: "QA", FavourSonnet: true);
        Assert.Equal("Standard", (await ModelProfiles.Pick(Starter, job))!.Profile.Name);
    }

    [Fact]
    public async Task A_rule_naming_deep_is_held_to_standard_but_a_label_rule_is_not()
    {
        var set = WithRules("- kind: flow -> Deep\n- label: deep -> Deep");
        var flow = new AgentJob(JobKinds.Flow, "x", Role: "Engineer", FavourSonnet: true);
        Assert.Equal("Standard", (await ModelProfiles.Pick(set, flow))!.Profile.Name);
        var labelled = new AgentJob(JobKinds.Card, "x", Labels: ["deep"], FavourSonnet: true);
        Assert.Equal("Deep", (await ModelProfiles.Pick(set, labelled))!.Profile.Name);
    }

    [Fact]
    public async Task Without_the_setting_the_pick_is_as_before()
    {
        var set = WithRules("- kind: flow -> Deep");
        Assert.Equal("Deep", (await ModelProfiles.Pick(set, new AgentJob(JobKinds.Flow, "x", Role: "QA")))!.Profile.Name);
        Assert.True(ModelProfiles.AsksHaiku(Starter, new AgentJob(JobKinds.Card, "x", Purpose: AgentPurposes.Qa)));
        Assert.DoesNotContain("favours", ModelProfiles.AskPrompt(Starter, new AgentJob(JobKinds.Card, "x")));
    }

    [Fact]
    public void An_ordinary_card_asks_haiku_told_to_lean_to_standard()
    {
        var job = new AgentJob(JobKinds.Card, "Add a button", FavourSonnet: true);
        Assert.True(ModelProfiles.AsksHaiku(Starter, job));
        var p = ModelProfiles.AskPrompt(Starter, job);
        Assert.Contains("favours the Standard profile", p);
        Assert.Contains("pick Standard for every ordinary task", p);
    }

    [Theory]
    [InlineData("Engineer")]
    [InlineData("Designer")]
    public async Task A_flow_stage_that_would_run_on_the_persons_own_settings_gets_standard(string role)
    {
        // the starter's Otherwise: default and no kind: flow rule; a flow stage never asks Haiku (WOR-0302), so without
        // the setting it runs on the person's own settings, which may be Opus (the QA's round-1 finding)
        var job = new AgentJob(JobKinds.Flow, "Fix the logo", Role: role, Purpose: "flow");
        Assert.Null(Starter.Otherwise);
        Assert.Null(await ModelProfiles.Pick(Starter, job));
        Assert.Equal("Standard", (await ModelProfiles.Pick(Starter, job with { FavourSonnet = true }))!.Profile.Name);
        Assert.True(ModelProfiles.PickWithoutText(Starter, job with { FavourSonnet = true }, out var pick));
        Assert.Equal("Standard", pick!.Profile.Name);
    }

    [Fact]
    public async Task With_haiku_off_and_no_otherwise_an_ordinary_card_gets_standard()
    {
        var set = ModelProfiles.Parse(ModelProfiles.Starter.Replace("Ask Haiku: yes", "Ask Haiku: no"));
        var job = new AgentJob(JobKinds.Card, "Add a button");
        Assert.Null(await ModelProfiles.Pick(set, job));
        Assert.Equal("Standard", (await ModelProfiles.Pick(set, job with { FavourSonnet = true }))!.Profile.Name);
    }

    [Fact]
    public async Task A_deep_otherwise_is_held_to_standard()
    {
        var set = ModelProfiles.Parse("Ask Haiku: no\nOtherwise: Deep\n\n## Standard\nModel: sonnet\n\n## Deep\nModel: opus\n");
        Assert.Equal("Deep", (await ModelProfiles.Pick(set, new AgentJob(JobKinds.Card, "x")))!.Profile.Name);
        Assert.Equal("Standard", (await ModelProfiles.Pick(set, new AgentJob(JobKinds.Card, "x", FavourSonnet: true)))!.Profile.Name);
    }

    [Fact]
    public async Task No_sonnet_profile_leaves_the_pick_alone()
    {
        var set = ModelProfiles.Parse("## Deep\nModel: opus\nUse for: everything\n\n## Rules\n- purpose: qa -> Deep\n");
        var job = new AgentJob(JobKinds.Card, "x", Purpose: AgentPurposes.Qa, FavourSonnet: true);
        Assert.Equal("Deep", (await ModelProfiles.Pick(set, job))!.Profile.Name);
    }

    [Fact]
    public void The_setting_is_saved_in_project_json_and_read_back()
    {
        var f = new ProjectFile { Id = "p", Name = "P", FavourSonnet = true };
        var dir = Path.Combine(Path.GetTempPath(), "favour-" + Guid.NewGuid().ToString("N")[..8], "box");
        Directory.CreateDirectory(dir);
        try
        {
            var path = Path.Combine(dir, "project.json");
            Assert.True(f.Write(path).Wrote);
            Assert.Contains("\"favourSonnet\": true", File.ReadAllText(path));
            Assert.True(ProjectFile.Read(path).File!.FavourSonnet);
            var off = new ProjectFile { Id = "p", Name = "P" };
            off.Write(path);
            Assert.DoesNotContain("favourSonnet", File.ReadAllText(path));
        }
        finally { Directory.Delete(Path.GetDirectoryName(dir)!, true); }
    }
}
