using Darg.Core;

namespace Darg.Core.Tests;

public class ModelProfilesTests
{
    static ProfileSet Starter => ModelProfiles.Parse(ModelProfiles.Starter);

    [Fact]
    public void StarterParses()
    {
        var set = Starter;
        Assert.Equal(["Quick", "Standard", "Deep"], set.Profiles.Select(p => p.Name));
        Assert.Equal(("haiku", "low"), (set.Profiles[0].Model, set.Profiles[0].Effort));
        Assert.Equal(("opus", "high"), (set.Profiles[2].Model, set.Profiles[2].Effort));
        Assert.All(set.Profiles, p => Assert.NotEmpty(p.UseFor));
        Assert.True(set.AskHaiku);
        Assert.Null(set.Otherwise);
        Assert.Equal(3, set.Rules.Count); // the prose lines in Rules aren't taken for rules
    }

    [Fact] // WOR-0236: a profile can start its agents without the person's hooks; every other keeps them
    public void HooksOffIsReadPerProfile()
    {
        Assert.All(Starter.Profiles, p => Assert.True(p.Hooks)); // the starter's Hooks line is prose, above the profiles
        var set = ModelProfiles.Parse("""
            ## Fast
            Model: sonnet
            Hooks: off
            ## Same
            Model: sonnet
            Hooks: on
            ## Plain
            Model: opus
            ## No
            Hooks: No
            """);
        Assert.Equal([false, true, true, false], set.Profiles.Select(p => p.Hooks));
        Assert.Equal("sonnet, no hooks", set.Profiles[0].Summary);
        Assert.Equal("opus", set.Profiles[2].Summary);

        var args = ModelProfiles.NoHooksArgs();
        Assert.Equal("--settings", args[0]);
        Assert.Equal("""{"disableAllHooks": true}""", File.ReadAllText(args[1]));
    }

    [Fact]
    public void RulesMatchInOrder()
    {
        var set = ModelProfiles.Parse("""
            ## Quick
            Model: haiku
            ## Deep
            Model: opus
            Effort: max
            ## Rules
            - label: Deep → Deep
            - type: bug -> Quick
            * role: QA => Quick
            - kind: fettle -> Missing
            - project: work -> Deep
            """);
        Assert.Equal(4, set.Rules.Count); // the rule naming a missing profile is dropped
        Assert.Equal("Deep", ModelProfiles.ByRule(set, new AgentJob(JobKinds.Card, "x", "Bug", ["deep"]))?.Profile.Name);
        Assert.Equal("Quick", ModelProfiles.ByRule(set, new AgentJob(JobKinds.Card, "x", "BUG", []))?.Profile.Name);
        Assert.Equal("Quick", ModelProfiles.ByRule(set, new AgentJob(JobKinds.Flow, "x", Role: "qa"))?.Profile.Name);
        Assert.Equal("Deep", ModelProfiles.ByRule(set, new AgentJob(JobKinds.Chat, "x", Project: "Work"))?.Profile.Name);
        Assert.Null(ModelProfiles.ByRule(set, new AgentJob(JobKinds.Fettle, "x")));
        Assert.Equal("rule type: bug", ModelProfiles.ByRule(set, new AgentJob(JobKinds.Card, "x", "Bug"))?.Why);
    }

    [Fact]
    public void HeaderSettings()
    {
        var set = ModelProfiles.Parse("# P\nAsk Haiku: no\nOtherwise: Mid\n\n## Mid\nModel: sonnet\n");
        Assert.False(set.AskHaiku);
        Assert.Equal("Mid", set.Otherwise);
        Assert.Equal(AgentChoices.Default, set.Profiles[0].Effort);
        Assert.Equal("sonnet", set.Profiles[0].Summary);
    }

    [Theory]
    [InlineData("Deep | a design question across many files", "Deep", "Haiku: a design question across many files")]
    [InlineData("**Deep** - needs judgement", "Deep", "Haiku: needs judgement")]
    [InlineData("Profile: quick: a rename", "Quick", "Haiku: a rename")]
    [InlineData("\"Standard\"", "Standard", "picked by Haiku")]
    [InlineData("Standard (one bug fix).", "Standard", "Haiku: one bug fix")]
    [InlineData("I'd go with Deep here because it's vague.", "Deep", "picked by Haiku")]
    [InlineData("\n\nQuick|typo\nsecond line", "Quick", "Haiku: typo")]
    public void ReadsHaikusReply(string reply, string profile, string why)
    {
        var pick = ModelProfiles.ReadReply(Starter, reply);
        Assert.Equal(profile, pick?.Profile.Name);
        Assert.Equal(why, pick?.Why);
    }

    [Theory]
    [InlineData("Quickly done, I think Standard or Deep")] // two names: no pick
    [InlineData("I can't tell")]
    [InlineData("")]
    public void RefusesAnUnclearReply(string reply) => Assert.Null(ModelProfiles.ReadReply(Starter, reply));

    [Fact]
    public async Task PickFallsBackWithoutHaiku()
    {
        var set = ModelProfiles.Parse("Ask Haiku: no\nOtherwise: B\n## A\nModel: haiku\n## B\nModel: opus\n## Rules\n- kind: fettle -> A\n");
        Assert.Equal("A", (await ModelProfiles.Pick(set, new AgentJob(JobKinds.Fettle, "hi")))?.Profile.Name);
        Assert.Equal("B", (await ModelProfiles.Pick(set, new AgentJob(JobKinds.Chat, "hi")))?.Profile.Name);
        Assert.Null(await ModelProfiles.Pick(ProfileSet.None, new AgentJob(JobKinds.Chat, "hi")));
        Assert.Null(await ModelProfiles.Pick(set with { Otherwise = null }, new AgentJob(JobKinds.Chat, "hi")));
    }

    [Fact] // WOR-0302: a flow stage never waits on a Haiku pick; a rule still wins, else Otherwise
    public async Task FlowStageIsNotPickedByHaiku()
    {
        var set = ModelProfiles.Parse("Otherwise: B\n## A\nModel: haiku\n## B\nModel: opus\n## Rules\n- role: QA -> A\n");
        var stage = new AgentJob(JobKinds.Flow, "build the thing", Role: "Engineer");
        Assert.False(ModelProfiles.AsksHaiku(set, stage));
        var picking = ModelProfiles.StartPick(stage, () => set);
        Assert.Null(await picking.Waiting);
        var pick = await picking.Result;
        Assert.Equal("B", pick?.Profile.Name);
        Assert.Equal("no rule matched", pick?.Why);
        Assert.Equal("A", (await ModelProfiles.Pick(set, stage with { Role = "QA" }))?.Profile.Name);
        Assert.True(ModelProfiles.PickWithoutText(set, stage, out _));
        Assert.True(ModelProfiles.AsksHaiku(set, new AgentJob(JobKinds.Card, "build the thing")));
    }

    [Fact] // WOR-0233: whether Haiku is asked is known before its pick, and the hooks an agent starts with meanwhile
    public async Task StartPickSaysFirstWhetherHaikuIsAsked()
    {
        var set = ModelProfiles.Parse("Otherwise: B\n## A\nModel: haiku\nHooks: off\n## B\nModel: opus\n## Rules\n- kind: fettle -> A\n");
        var byRule = ModelProfiles.StartPick(new AgentJob(JobKinds.Fettle, "hi"), () => set);
        Assert.Null(await byRule.Waiting);
        Assert.Equal("A", (await byRule.Result)?.Profile.Name);

        Assert.True(ModelProfiles.AsksHaiku(set, new AgentJob(JobKinds.Chat, "hi")));
        Assert.False(ModelProfiles.AsksHaiku(set, new AgentJob(JobKinds.Chat, " ")));
        Assert.False(ModelProfiles.AsksHaiku(set with { AskHaiku = false }, new AgentJob(JobKinds.Chat, "hi")));
        var allOff = ModelProfiles.Parse("## A\nModel: haiku\nHooks: off\n## B\nModel: opus\nHooks: off\n");
        Assert.True(ModelProfiles.AsksHaiku(allOff, new AgentJob(JobKinds.Chat, "hi")));
        // a queue's profile (WOR-0246) is the pick at once; one that's gone leaves Haiku to pick
        Assert.False(ModelProfiles.AsksHaiku(set, new AgentJob(JobKinds.Chat, "hi", Profile: "B")));
        Assert.True(ModelProfiles.AsksHaiku(set, new AgentJob(JobKinds.Chat, "hi", Profile: "Gone")));
        var named = ModelProfiles.StartPick(new AgentJob(JobKinds.Chat, "hi", Profile: "B"), () => set);
        Assert.Null(await named.Waiting);
        Assert.Equal("B", (await named.Result)?.Profile.Name);

        var failing = ModelProfiles.StartPick(new AgentJob(JobKinds.Chat, "hi"), () => throw new IOException("unreadable"));
        Assert.Null(await failing.Waiting); // settled even when the read fails, so nothing waits on it for ever
        await Assert.ThrowsAsync<IOException>(() => failing.Result);
    }

    [Fact] // WOR-0321: a kept Haiku reply is the pick at once, keyed on profiles.md's text and the whole question
    public async Task KeptPickIsReusedUntilTheTextOrProfilesChange()
    {
        var set = ModelProfiles.Parse("## A\nModel: haiku\n## B\nModel: opus\n");
        var job = new AgentJob(JobKinds.Card, "fix the logo " + Guid.NewGuid().ToString("N"), Purpose: AgentPurposes.Work);
        Assert.True(ModelProfiles.AsksHaiku(set, job));
        Assert.Null(ModelProfiles.PickCache.Get(set, ModelProfiles.AskPrompt(set, job)));
        ModelProfiles.PickCache.Put(set, ModelProfiles.AskPrompt(set, job), "B | big job");

        var picking = ModelProfiles.StartPick(job, () => set);
        Assert.Null(await picking.Waiting); // nothing to wait for: the session starts on the kept pick
        var pick = await picking.Result;
        Assert.Equal("B", pick?.Profile.Name);
        Assert.Contains("big job", pick!.Why);
        Assert.Contains("picked before", pick.Why);

        // another purpose, other words, or an edited profiles.md is another question
        Assert.False(ModelProfiles.PickCache.Has(set, ModelProfiles.AskPrompt(set, job with { Purpose = AgentPurposes.Qa })));
        Assert.False(ModelProfiles.PickCache.Has(set, ModelProfiles.AskPrompt(set, job with { Text = job.Text + "!" })));
        var edited = ModelProfiles.Parse("## A\nModel: haiku\n## B\nModel: opus\n# edited\n");
        Assert.NotEqual(set.Stamp, edited.Stamp);
        Assert.Equal(ModelProfiles.AskPrompt(set, job), ModelProfiles.AskPrompt(edited, job));
        Assert.False(ModelProfiles.PickCache.Has(edited, ModelProfiles.AskPrompt(edited, job)));
    }

    [Fact]
    public void PickCacheStaysUnderItsLimit()
    {
        var set = ModelProfiles.Parse("## A\nModel: haiku\n## B\nModel: opus\n" + Guid.NewGuid());
        for (var i = 0; i <= ModelProfiles.PickCache.Limit + 5; i++) ModelProfiles.PickCache.Put(set, "q" + i, "A");
        Assert.True(ModelProfiles.PickCache.Count <= ModelProfiles.PickCache.Limit);
        Assert.NotNull(ModelProfiles.PickCache.Get(set, "q" + (ModelProfiles.PickCache.Limit + 5))); // the newest stays
    }

    [Fact]
    public void LoadWritesTheStarterOnce()
    {
        var dir = Path.Combine(Path.GetTempPath(), "wb-profiles-" + Guid.NewGuid().ToString("N"));
        try
        {
            Assert.Equal(3, ModelProfiles.Load(dir).Profiles.Count);
            File.WriteAllText(ModelProfiles.FilePath(dir), "## Only\nModel: sonnet\n");
            Assert.Equal("Only", Assert.Single(ModelProfiles.Load(dir).Profiles).Name);
        }
        finally { Directory.Delete(dir, true); }
    }

    [Fact]
    public void AskPromptCarriesProfilesAndTask()
    {
        var p = ModelProfiles.AskPrompt(Starter, new AgentJob(JobKinds.Card, "Fix the typo in the header", "Bug", ["ui"]));
        Assert.Contains("- Deep (opus, effort high): design and planning", p);
        Assert.Contains("Card type: Bug", p);
        Assert.Contains("Labels: ui", p);
        Assert.EndsWith("Fix the typo in the header", p);
    }

    [Fact] // WOR-0263: Haiku is told the bar for the dearest profile, and that several files, tests or a bug don't reach it
    public void AskPromptSaysWhatTheDearestIsFor()
    {
        var p = ModelProfiles.AskPrompt(Starter, new AgentJob(JobKinds.Card, "Fix the sync", "Bug"));
        Assert.Contains(ModelProfiles.HowToPick, p);
        Assert.Contains("cheapest first", p);
        Assert.DoesNotContain("What the agent does", p); // a work agent's task is the card's words
    }

    [Fact] // WOR-0263: profiles go cheapest first whatever order the file has them in; a default-model one keeps its place
    public void ProfilesAreListedCheapestFirst()
    {
        var set = ModelProfiles.Parse("## Big\nModel: opus\n## Mine\n## Small\nModel: haiku\n## Mid\nModel: sonnet\n");
        Assert.Equal(["Small", "Mine", "Mid", "Big"], ModelProfiles.ByCost(set.Profiles).Select(p => p.Name));
        var p = ModelProfiles.AskPrompt(set, new AgentJob(JobKinds.Chat, "x"));
        Assert.True(p.IndexOf("- Small") < p.IndexOf("- Mid") && p.IndexOf("- Mid") < p.IndexOf("- Big"));
        Assert.Contains("Small | a one-line fix", p); // the example names the cheapest
    }

    [Theory] // WOR-0263: a card's QA, rework and Improve agents read the card's words too; Haiku is told their smaller job
    [InlineData(AgentPurposes.Qa, "checks work another agent has already done")]
    [InlineData(AgentPurposes.Rework, "fixes what a check found wrong")]
    [InlineData(AgentPurposes.Improve, "it writes no code")]
    public void AskPromptSaysWhatACardsAgentDoes(string purpose, string says)
    {
        var p = ModelProfiles.AskPrompt(Starter, new AgentJob(JobKinds.Card, "Redesign sync", Purpose: purpose));
        Assert.Contains("What the agent does: ", p);
        Assert.Contains(says, p);
    }

    [Fact] // WOR-0263: a rule can pick by what a card's agent does
    public void RulesMatchPurpose()
    {
        var set = ModelProfiles.Parse("## Quick\nModel: haiku\n## Deep\nModel: opus\n## Rules\n- purpose: qa -> Quick\n");
        Assert.Equal("Quick", ModelProfiles.ByRule(set, new AgentJob(JobKinds.Card, "x", Purpose: "QA"))?.Profile.Name);
        Assert.Null(ModelProfiles.ByRule(set, new AgentJob(JobKinds.Card, "x", Purpose: AgentPurposes.Work)));
        Assert.Equal("rule purpose: qa", ModelProfiles.ByRule(set, new AgentJob(JobKinds.Card, "x", Purpose: "qa"))?.Why);
    }

    /// <summary>Real Haiku calls (DARG_LIVE=1), WOR-0263: ordinary cards (features and bug fixes across a few files, with
    /// tests: each picked Deep by the old prompt) mostly get a cheaper profile than Deep, and a QA run never gets Deep.</summary>
    [Fact]
    public async Task A_live_pick_keeps_ordinary_cards_off_the_dearest()
    {
        if (Environment.GetEnvironmentVariable("DARG_LIVE") != "1") return;
        var picks = await Task.WhenAll(OrdinaryCards.Select(c =>
            ModelProfiles.Pick(Starter, new AgentJob(JobKinds.Card, c.Text, c.Type, Purpose: AgentPurposes.Work), TimeSpan.FromSeconds(120))));
        var qa = await Task.WhenAll(OrdinaryCards.Select(c =>
            ModelProfiles.Pick(Starter, new AgentJob(JobKinds.Card, c.Text, c.Type, Purpose: AgentPurposes.Qa), TimeSpan.FromSeconds(120))));
        string Said(ProfilePick?[] ps) => string.Join("; ", ps.Select(p => p is null ? "none" : $"{p.Profile.Name} ({p.Why})"));
        Console.WriteLine($"work: {Said(picks)}\nqa: {Said(qa)}");
        // measured 2026-12-01 on these cards: the old prompt picked Deep for all six
        Assert.True(picks.Count(p => p?.Profile.Name == "Deep") <= 1, $"ordinary cards went to Deep: {Said(picks)}");
        Assert.True(qa.All(p => p?.Profile.Name != "Deep"), $"a QA run went to Deep: {Said(qa)}");
    }

    static readonly (string Type, string Text)[] OrdinaryCards =
    [
        ("Task", "The leaving-check API command\n\n**What is wanted:** a leaving-check command in the Darg API that runs the leaving check for a project and answers its findings as JSON, pushing only with push: true.\n\n**Where:** src/Darg.Desktop/ViewModels/MainViewModel.Api.cs, a new MainViewModel.Leaving.cs, src/Darg.Core/LeavingCheck.cs.\n\n**Done when:** the command answers clean or the findings, the phone gets a 403 for it, and an integration test covers both."),
        ("Task", "Live agents in the check\n\n**What is wanted:** the leaving check lists the agents live on this machine with their cards and repos, and can wait for mid-turn ones to finish, up to 10 minutes.\n\n**Where:** src/Darg.Desktop/ViewModels/AgentsViewModel.cs, src/Darg.Core/LeavingCheck.cs, a new LeavingWait in Core.\n\n**Done when:** unit tests cover the wait ending, giving up and being stopped, and an integration test lists a live agent."),
        ("Bug", "Do not idle-close agents waiting on a detached job\n\n**What is wanted:** an agent waiting on a background task of its own isn't closed by the idle close, since Claude Code starts its next turn when the task ends.\n\n**Where:** src/Darg.Desktop/ViewModels/AgentViewModel.cs (ArmIdle, IdleTick), src/Darg.Core/StreamParser.cs (background_tasks_changed).\n\n**Done when:** an agent with a running background task stays open past the idle time, and a test plays it with fake claude."),
        ("Task", "Darg's readers skip .mine files\n\n**What is wanted:** every reader of .darg (cards, notes, reports, artifacts, flows) leaves out sync conflict copies named <name>.mine<ext>.\n\n**Where:** BoardStore, NoteStore, ReportStore, ArtifactStore, FlowStore in src/Darg.Core, and a MineCopy helper.\n\n**Done when:** a unit test per store shows a .mine file isn't listed."),
        ("Task", "Sync now in the footer and the API\n\n**What is wanted:** a Sync now button in the footer and a sync API command that run one sync round for the project's .darg and show its state.\n\n**Where:** src/Darg.Desktop/ViewModels/MainViewModel.cs, the footer in MainWindow.axaml, MainViewModel.Api.cs.\n\n**Done when:** pressing it runs SyncRound.Run off the UI thread and the footer shows the result; an integration test covers the API command."),
        ("Bug", "View jumps back after answering an agent question\n\n**What is wanted:** after answering an agent's question in its transcript with a button, the view stays at the bottom instead of jumping up the history.\n\n**Where:** src/Darg.Desktop/Views/TranscriptPanel.cs, StickToBottom.\n\n**Done when:** answering keeps the newest entry in view, checked by an integration test."),
    ];
}
