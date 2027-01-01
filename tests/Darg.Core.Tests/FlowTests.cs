using Darg.Core;

namespace Darg.Core.Tests;

public class FlowTests
{
    [Fact]
    public void Starter_flow_parses_into_designer_engineer_qa()
    {
        var f = FlowStore.Parse(FlowStore.Starter)!;
        Assert.Equal("Designer, engineer, QA", f.Name);
        Assert.Equal(["Designer", "Engineer", "QA"], f.Stages.Select(s => s.Role));
        Assert.Equal(2, f.MaxRounds);
        Assert.Equal("Engineer", f.Stages[2].SendsBackTo);
        Assert.False(f.Stages[1].Checks);
        Assert.DoesNotContain("Sends back to", f.Stages[2].Brief);
        Assert.StartsWith("Check the engineer's work", f.Stages[2].Brief);
        Assert.Contains("A designer specifies", f.Description);
    }

    [Fact]
    public void A_send_back_to_a_later_or_unknown_stage_is_dropped()
    {
        var f = FlowStore.Parse("# X\n## A\nSends back to: B\nbrief\n## B\nSends back to: Nobody\nbrief")!;
        Assert.All(f.Stages, s => Assert.False(s.Checks));
    }

    [Fact]
    public void No_stages_is_no_flow() => Assert.Null(FlowStore.Parse("# Just a title\nsome words"));

    [Fact]
    public void Name_falls_back_to_the_file_name() =>
        Assert.Equal("my-flow", FlowStore.Parse("## Only\nDo it", Path.Combine("x", "my-flow.md"))!.Name);

    [Theory]
    [InlineData("All good.\nVERDICT: PASS", Verdict.Pass)]
    [InlineData("Broken.\n**VERDICT: FAIL**", Verdict.Fail)]
    [InlineData("The brief says end with VERDICT: PASS or VERDICT: FAIL.\n\nVERDICT: fail", Verdict.Fail)]
    [InlineData("I think it's fine", Verdict.None)]
    [InlineData("Couldn't reach the UI.\n**VERDICT: INCONCLUSIVE**", Verdict.Inconclusive)]
    [InlineData("VERDICT: FAIL\nthen, on a second look:\nverdict: inconclusive", Verdict.Inconclusive)]
    [InlineData("VERDICT: INCONCLUSIVE\nbut then I got it running.\nVERDICT: PASS", Verdict.Pass)]
    public void Verdict_is_the_last_one_given(string report, Verdict expected) => Assert.Equal(expected, FlowStore.VerdictOf(report));

    [Fact]
    public void A_checker_is_told_it_may_say_INCONCLUSIVE_and_the_decision_it_leads_to_is_valid()
    {
        var flow = FlowStore.Parse(FlowStore.FullSweep)!;
        var qa = FlowStore.StagePrompt(flow, 1, "the task", [("Engineer", "done")]);
        Assert.Contains("VERDICT: INCONCLUSIVE", qa);
        Assert.Contains("VERDICT: INCONCLUSIVE", FlowStore.RecheckPrompt("Engineer", "x"));
        var d = CardDecision.ForInconclusive("QA", "I could not reach the UI.", new DateTime(2027, 1, 1, 9, 0, 0));
        Assert.True(d.Valid);
        Assert.Equal([DecisionAction.Done, DecisionAction.Back, DecisionAction.Agent], d.Options.Select(o => o.Action));
        Assert.Single(d.Options, o => o.Recommended);
        var again = CardDecision.Parse(d.Format());
        Assert.Equal(d.Question, again.Question);
        Assert.Equal(d.Options.Count, again.Options.Count);
        Assert.Contains("I could not reach the UI.", d.Context);
    }

    [Theory]
    [InlineData("VERDICT: PASS", false)]
    [InlineData("Looks fine.\n## Evidence\n\nVERDICT: PASS", false)]
    [InlineData("I checked the evidence and it is fine.\nVERDICT: PASS", false)]
    [InlineData("## Evidence\n### Checked\n- [ran] dotnet test: Passed (card: tests pass)\n### Not checked\n- None\n\nVERDICT: PASS", true)]
    [InlineData("## Evidence\n- [read] the diff\n## Other\nVERDICT: PASS", true)]
    [InlineData("### Evidence:\n- [said] engineer says built\nVERDICT: PASS", true)]
    public void Evidence_is_a_heading_with_something_under_it(string report, bool has) => Assert.Equal(has, FlowStore.HasEvidence(report));

    [Fact]
    public void Checker_prompts_describe_the_Evidence_section_and_its_tags()
    {
        var f = FlowStore.Parse(FlowStore.Starter)!;
        foreach (var p in new[] { FlowStore.StagePrompt(f, 2, "t", []), FlowStore.RecheckPrompt("Engineer", "did it"), FlowStore.FullSweep, FlowStore.EvidenceAsk, ReportStore.QaEvidence })
        {
            Assert.Contains("Evidence", p);
            Assert.Contains("[ran]", p);
            Assert.Contains("[read]", p);
            Assert.Contains("[said]", p);
            Assert.Contains("Not checked", p);
        }
    }

    [Theory]
    [InlineData("The briefs conflict.\nFLOW: STOP", true)]
    [InlineData("**FLOW: STOP**", true)]
    [InlineData("I could say FLOW: STOP but won't", false)]
    [InlineData("VERDICT: FAIL", false)]
    public void Stop_line_is_a_line_of_its_own(string report, bool stop) => Assert.Equal(stop, FlowStore.AsksToStop(report));

    [Fact]
    public void Stage_prompt_carries_task_brief_and_handoffs()
    {
        var f = FlowStore.Parse(FlowStore.Starter)!;
        var p = FlowStore.StagePrompt(f, 2, "Make the button blue", [("Designer", "Spec: blue"), ("Engineer", "Did it")]);
        Assert.Contains("You are the QA", p);
        Assert.Contains("stage 3 of 3", p);
        Assert.Contains("Make the button blue", p);
        Assert.Contains("## Handed on by the Designer\nSpec: blue", p.Replace("\r\n", "\n"));
        Assert.Contains("VERDICT: PASS", p);
        Assert.DoesNotContain("VERDICT", FlowStore.StagePrompt(f, 0, "t", []));
    }

    const string RemovedFact = "diff --git a/tests/FooTests.cs b/tests/FooTests.cs\n--- a/tests/FooTests.cs\n+++ b/tests/FooTests.cs\n@@ -10,4 +10,0 @@\n-    [Fact]\n-    public void Old() => Assert.True(true);\n";

    [Fact]
    public void A_checker_stage_prompt_lists_the_test_weakening_findings_and_a_plain_stage_does_not()
    {
        var f = FlowStore.Parse(FlowStore.Starter)!;
        var weakening = TestWeakening.Section(TestWeakening.Find(RemovedFact));
        Assert.Contains("Tests removed", weakening);
        var qa = FlowStore.StagePrompt(f, 2, "t", [], weakening);
        Assert.Contains("Tests removed (tests/FooTests.cs)", qa);
        Assert.True(qa.IndexOf("Tests removed", StringComparison.Ordinal) < qa.IndexOf("## The task", StringComparison.Ordinal));
        Assert.DoesNotContain("Tests removed", FlowStore.StagePrompt(f, 0, "t", [], weakening));
        Assert.DoesNotContain("weakened", FlowStore.StagePrompt(f, 2, "t", [], TestWeakening.Section(TestWeakening.Find(""))));
    }

    [Fact]
    public void Starters_are_written_once_and_listed()
    {
        var files = new MemoryFileStore();
        var dir = Path.Combine(Path.GetTempPath(), "darg-mem-flows");
        {
            Assert.Equal(["Designer, engineer, QA", FlowStore.FullSweepName], FlowStore.List(files, dir).Select(f => f.Name));
            files.WriteAllText(Path.Combine(dir, "a.md"), "# Another\n## Solo\nDo it all");
            files.Delete(Path.Combine(dir, "designer-engineer-qa.md"));
            files.Delete(Path.Combine(dir, "full-sweep.md"));
            Assert.Equal(["Another"], FlowStore.List(files, dir).Select(f => f.Name));
        }
    }

    [Fact]
    public void A_folder_from_before_gets_the_new_starter_and_not_a_deleted_old_one()
    {
        var files = new MemoryFileStore();
        var dir = Path.Combine(Path.GetTempPath(), "darg-mem-flows");
        {
            files.WriteAllText(Path.Combine(dir, "mine.md"), "# Mine\n## Solo\nDo it all");
            Assert.Equal([FlowStore.FullSweepName, "Mine"], FlowStore.List(files, dir).Select(f => f.Name));
            files.Delete(Path.Combine(dir, "full-sweep.md"));
            Assert.Equal(["Mine"], FlowStore.List(files, dir).Select(f => f.Name));
        }
    }

    [Fact]
    public void Full_sweep_is_work_then_QA_sending_back_until_it_passes_then_done()
    {
        var f = FlowStore.Parse(FlowStore.FullSweep, "full-sweep.md")!;
        Assert.Equal(FlowStore.FullSweepName, f.Name);
        Assert.Equal(["Engineer", "QA"], f.Stages.Select(s => s.Role));
        Assert.Equal("Engineer", f.Stages[1].SendsBackTo);
        Assert.True(f.DoneOnPass);
        Assert.Equal(3, f.MaxRounds);
        Assert.False(FlowStore.Parse(FlowStore.Starter)!.DoneOnPass);
        Assert.True(FlowStore.Parse("# X\nOn pass: move the card to done\n## A\ndo")!.DoneOnPass);
        Assert.False(FlowStore.Parse("# X\nOn pass: nothing\n## A\ndo")!.DoneOnPass);
        var finish = FlowStore.CardFinish(f);
        Assert.Contains("Full sweep", finish);
        Assert.Contains("Don't move the card", finish);
        Assert.Contains("QA passes it", finish);
    }
}

public class ProjectFlowTests
{
    [Fact]
    public void A_project_lists_the_shared_flows_and_its_own_and_its_own_wins_a_name()
    {
        var files = new MemoryFileStore();
        var root = Path.Combine(Path.GetTempPath(), "darg-mem-flows");
        var shared = Path.Combine(root, "flows");
        var own = FlowStore.ProjectFolder("alpha", root);
        {
            files.WriteAllLines(Path.Combine(shared, FlowStore.StartersFile), FlowStore.Starters.Select(s => s.File));
            files.WriteAllText(Path.Combine(shared, "review.md"), "# Review\n## Reviewer\nRead it");
            files.WriteAllText(Path.Combine(shared, "build.md"), "# Build\n## Builder\nBuild it");
            Assert.Equal(["Build", "Review"], FlowStore.ForProject("alpha", files, shared, own).Select(f => f.Name));
            files.WriteAllText(Path.Combine(own, "card-art.md"), "# Card art\n## Artist\nMake it");
            files.WriteAllText(Path.Combine(own, "review.md"), "# review\n## Art reviewer\nLook at it");
            var flows = FlowStore.ForProject("alpha", files, shared, own);
            Assert.Equal(["Build", "Card art", "review"], flows.Select(f => f.Name));
            Assert.True(flows[0].Shared);
            Assert.Equal("alpha", flows[1].Project);
            Assert.Equal("Art reviewer", flows[2].Stages[0].Role);
            Assert.Equal("Card art · this project", flows[1].ToString());
            Assert.Equal(Path.Combine(root, "projects", "alpha", "flows"), own);
        }
    }
}

public class FlowGeneratorTests
{
    static readonly string[] Others = ["C:/i/flows", "C:/i/projects/alpha/flows"];

    [Fact]
    public void A_basic_project_flow_goes_in_the_projects_folder_with_the_format_and_no_art()
    {
        var p = FlowGenerator.Prompt("Alpha", FlowKind.Basic, "write card text, then check it", "C:/i/projects/alpha/flows", shared: false, Others);
        Assert.Contains("for the Alpha project only", p);
        Assert.Contains("> write card text, then check it", p);
        Assert.Contains("one markdown file in C:/i/projects/alpha/flows", p);
        Assert.Contains("Sends back to:", p);
        Assert.Contains("Max rounds: 2", p);
        Assert.Contains("AskUserQuestion", p);
        Assert.Contains("C:/i/flows", p);
        Assert.DoesNotContain("Forge", p);
        Assert.Contains("can name its files", p);
    }

    [Fact]
    public void An_art_flow_names_the_image_tools_the_projects_recipe_and_ends_with_a_review()
    {
        List<ToolConfig> tools = [new() { Name = "Forge", Kind = "forge", Url = "http://127.0.0.1:7860" }, new() { Name = "Ollama", Kind = "ollama", Url = "http://x" }];
        var p = FlowGenerator.Prompt("Alpha", FlowKind.Art, "card art", "C:/i/flows", shared: true, Others, tools);
        Assert.Contains("art flow", p);
        Assert.Contains("shared by every project", p);
        Assert.Contains("Forge (forge) at http://127.0.0.1:7860", p);
        Assert.DoesNotContain("Ollama", p);
        Assert.Contains("art skill", p);
        Assert.Contains(".review.json", p);
        Assert.Contains("name no repo", p);
    }

    [Fact]
    public void With_no_words_it_asks_what_the_flow_is_for()
    {
        var p = FlowGenerator.Prompt("Darg", FlowKind.Basic, "  ", "C:/i/flows", shared: true, Others);
        Assert.Contains("I haven't said what it's for", p);
        Assert.DoesNotContain("in my words", p);
    }
}
