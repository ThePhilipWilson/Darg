using Darg.Core.Platform.Adapters;
using Darg.Core;

namespace Darg.Core.Tests;

public class ReportStoreTests
{
    readonly MemoryFileStore _files = new();

    const string Report = """
        ---
        card: WOR-0061
        title: Finished agent reports
        agent: abc1234567
        commits: 1a2b3c4 5d6e7f8
        repo: D:/repo
        date: 2026-11-16 22:40
        read: false
        ---

        ## Asked

        Agents should file a report.

        ## Done

        Added the Reports section.
        """;

    [Fact]
    public void Parses_properties_and_body()
    {
        var r = ReportStore.Parse(Report, "x/20261116-2240-WOR-0061.md", _files);
        Assert.Equal("WOR-0061", r.Card);
        Assert.Equal("Finished agent reports", r.Title);
        Assert.Equal("abc1234567", r.Agent);
        Assert.Equal(["1a2b3c4", "5d6e7f8"], r.Commits);
        Assert.Equal("D:/repo", r.Repo);
        Assert.Equal("2026-11-16 22:40", r.Date);
        Assert.False(r.Read);
        Assert.StartsWith("## Asked", r.Body);
        Assert.Equal("WOR-0061: Finished agent reports", r.Heading);
        Assert.Equal("20261116-2240-WOR-0061", r.Id);
    }

    [Theory]
    [InlineData("commits: [1a2b3c4, 5d6e7f8]")]
    [InlineData("commits:\n  - 1a2b3c4\n  - 5d6e7f8")]
    [InlineData("commits: 1a2b3c4, 5d6e7f8 (rebased)")]
    public void Commits_read_in_any_list_shape(string line)
    {
        var r = ReportStore.Parse($"---\ncard: WOR-1\n{line}\nread: true\n---\nbody", "r.md", _files);
        Assert.Equal(["1a2b3c4", "5d6e7f8"], r.Commits);
        Assert.True(r.Read);
    }

    [Fact]
    public void No_properties_is_unread_and_titled_by_its_heading()
    {
        var r = ReportStore.Parse("# Fixed the thing\n\nIt works.", "r.md", _files);
        Assert.False(r.Read);
        Assert.Equal("Fixed the thing", r.Heading);
    }

    [Fact]
    public void SetRead_rewrites_only_the_read_property()
    {
        var dir = Path.Combine(Path.GetTempPath(), "darg-mem-reports");
        {
            var file = Path.Combine(dir, "a.md");
            _files.WriteAllText(file, Report);
            ReportStore.SetRead(file, true, _files);
            var r = ReportStore.Parse(_files.ReadAllText(file), file, _files);
            Assert.True(r.Read);
            Assert.Equal(["1a2b3c4", "5d6e7f8"], r.Commits);
            Assert.StartsWith("## Asked", r.Body);
            ReportStore.SetRead(file, false, _files);
            Assert.False(ReportStore.Parse(_files.ReadAllText(file), file, _files).Read);

            var bare = Path.Combine(dir, "b.md");
            _files.WriteAllText(bare, "---\ncard: WOR-2\n---\nbody");
            ReportStore.SetRead(bare, true, _files);
            Assert.True(ReportStore.Parse(_files.ReadAllText(bare), bare, _files).Read);
            Assert.Equal("WOR-2", ReportStore.Parse(_files.ReadAllText(bare), bare, _files).Card);
        }
    }

    [Fact]
    public void List_is_newest_first()
    {
        var dir = Path.Combine(Path.GetTempPath(), "darg-mem-reports");
        {
            _files.WriteAllText(Path.Combine(dir, "20261115-0900-WOR-1.md"), "---\ncard: WOR-1\ndate: 2026-11-15 09:00\n---\n");
            _files.WriteAllText(Path.Combine(dir, "20261116-0900-WOR-2.md"), "---\ncard: WOR-2\ndate: 2026-11-16 09:00\n---\n");
            Assert.Equal(["WOR-2", "WOR-1"], ReportStore.List(dir, _files).Select(r => r.Card));
        }
    }

    [Fact]
    public void Qa_column_is_found_by_name_but_never_the_done_column()
    {
        Column[] cols = [new("c1", "To Do"), new("c2", "In Progress"), new("c4", "QA Ready"), new("c3", "Done")];
        Assert.Equal("QA Ready", BoardColumns.Qa(cols));
        Assert.Equal("Review", BoardColumns.Qa([new("a", "To Do"), new("b", "Review"), new("c", "Done")]));
        Assert.Null(BoardColumns.Qa([new("a", "To Do"), new("b", "In Progress"), new("c", "Done")]));
        Assert.Null(BoardColumns.Qa([new("a", "To Do"), new("b", "QA")]));
        Assert.Null(BoardColumns.Qa([new("a", "Quality")]));
    }

    [Fact]
    public void Rework_column_is_found_by_name_but_never_the_done_column()
    {
        Assert.Equal("Needs More Work", BoardColumns.Rework([new("a", "To Do"), new("b", "Needs More Work"), new("c", "QA Ready"), new("d", "Done")]));
        Assert.Equal("Rework", BoardColumns.Rework([new("a", "Rework"), new("b", "Done")]));
        Assert.Null(BoardColumns.Rework([new("a", "To Do"), new("b", "QA Ready"), new("c", "Done")]));
        Assert.Null(BoardColumns.Rework([new("a", "To Do"), new("b", "Send back")]));
    }

    [Fact]
    public void Rules_name_the_report_file_and_the_qa_column_and_go_on_a_command_line()
    {
        var card = new Card("WOR-0061", "Reports", "In Progress", "", "Task", [], "x.md", "");
        var rules = ReportStore.Rules("C:\\inst\\reports", card, "QA Ready", "abc1234567");
        Assert.Contains("set its Status to QA Ready", rules);
        Assert.Contains("C:/inst/reports/", rules);
        Assert.Contains("-WOR-0061.md", rules);
        Assert.Contains("agent: abc1234567", rules);
        Assert.DoesNotContain("\"", rules);
        foreach (var c in "<>&|") Assert.DoesNotContain(c, rules);
        Assert.Contains("this board has no QA column", ReportStore.Rules("r", card, null, null));
        Assert.Contains("## How to check", rules);
        Assert.DoesNotContain("write no report", rules);
    }

    [Fact]
    public void Reports_divide_into_finished_investigation_and_qa()
    {
        Assert.Equal(ReportKind.Finished, ReportStore.Parse(Report, "x.md", _files).Kind);
        Assert.Equal(ReportKind.Investigation, ReportStore.Parse(Report.Replace("card: WOR-0061", "status: Investigation\ncard: WOR-0061"), "x.md", _files).Kind);
        Assert.Equal(ReportKind.Qa, ReportStore.Parse(Report.Replace("card: WOR-0061", "status: qa\ncard: WOR-0061"), "x.md", _files).Kind);
        var card = new Card("WOR-0091", "Split", "In Progress", "", "Task", [], "x.md", "");
        Assert.Contains("status: investigation", ReportStore.Rules("r", card, "QA", "a1"));
    }

    [Fact]
    public void A_bug_that_does_not_reproduce_goes_to_done_labelled_cnr_with_a_cnr_report()
    {
        var card = new Card("WOR-0109", "Gone already", "In Progress", "", "Bug", [], "x.md", "");
        var rules = ReportStore.Rules("C:\\inst\\reports", card, "QA Ready", "abc1234567");
        Assert.Contains(ReportStore.Cnr("C:/inst/reports/x.md").Split(':')[0], rules);
        Assert.Contains(ReportStore.CnrHeading, rules);
        Assert.Contains($"add {ReportStore.CnrLabel} to its Labels line", rules);
        Assert.Contains("status: cnr", rules);
        Assert.Matches(@"write the report to C:/inst/reports/\d{8}-\d{4}-WOR-0109\.md as above\s+but with status: cnr", rules);
        Assert.Contains("if you could not exercise it at all, that is not CNR", rules);
        Assert.True(rules.IndexOf("status: cnr") < rules.IndexOf("Leave the card where it is, with no report"));
        Assert.DoesNotContain("\"", rules);
        foreach (var c in "<>&|") Assert.DoesNotContain(c, rules);

        var r = ReportStore.Parse(Report.Replace("card: WOR-0061", "status: CNR\ncard: WOR-0061"), "x.md", _files);
        Assert.True(r.Cnr);
        Assert.Equal(ReportKind.Investigation, r.Kind);
        Assert.False(ReportStore.Parse(Report, "x.md", _files).Cnr);
        Assert.False(ReportStore.Parse(Report.Replace("card: WOR-0061", "status: investigation\ncard: WOR-0061"), "x.md", _files).Cnr);
    }

    [Fact]
    public void A_qa_handoff_writes_a_qa_report_of_its_own_and_the_agent_stays()
    {
        var card = new Card("WOR-0088", "QA reports", "In Progress", "", "Task", [], "x.md", "");
        var rules = ReportStore.Rules("C:\\inst\\reports", card, "QA Ready", "abc1234567");
        Assert.Matches(@"C:/inst/reports/\d{8}-\d{4}-WOR-0088-qa\.md", rules);
        Assert.Matches(@"C:/inst/reports/\d{8}-\d{4}-WOR-0088\.md", rules);
        Assert.Contains("status: qa", rules);
        Assert.Contains("keeps this agent", rules);
        Assert.Contains("## Look at", rules);
        Assert.Contains("## Checked", rules);
        Assert.True(rules.IndexOf("set its Status to QA Ready") < rules.IndexOf("status: qa"));
        Assert.Contains("status: qa", ReportStore.Rules("r", card, null, null));

        var r = ReportStore.Parse(Report.Replace("card: WOR-0061", "status: qa\ncard: WOR-0061"), "x/20261117-0100-WOR-0061-qa.md", _files);
        Assert.True(r.Qa);
        Assert.Equal("WOR-0061", r.Card);
        Assert.True(ReportStore.Parse(Report.Replace("read: false", "read: false\nstatus: \"QA\""), "x.md", _files).Qa);
        Assert.False(ReportStore.Parse(Report, "x.md", _files).Qa);
    }

    [Fact]
    public void Qa_notes_go_in_a_section_of_their_own_one_dated_entry_per_send_back()
    {
        var dir = Path.Combine(Path.GetTempPath(), "darg-mem-qanotes");
        {
            var file = Path.Combine(dir, "items", "WOR-0001 - X.md");
            _files.WriteAllText(file, "# WOR-0001: X\r\n\r\n- **Status:** QA Ready\r\n\r\n## Description\r\n\r\nDo it.\r\n\r\n## How to check\r\n\r\nRun it.\r\n");
            QaNotes.Add(file, "The button is grey.\n", new DateTime(2026, 11, 17, 9, 5, 0), _files);
            QaNotes.Add(file, "Still grey.", new DateTime(2026, 11, 17, 10, 0, 0), _files);
            var text = _files.ReadAllText(file);
            Assert.DoesNotContain("\n\n\n", text.Replace("\r\n", "\n"));
            Assert.Contains("\r\n", text);
            var t = text.Replace("\r\n", "\n");
            Assert.Single(System.Text.RegularExpressions.Regex.Matches(t, "## QA notes"));
            Assert.True(t.IndexOf("## How to check") < t.IndexOf("## QA notes"));
            Assert.True(t.IndexOf("### 2026-11-17 09:05\n\nThe button is grey.") < t.IndexOf("### 2026-11-17 10:00\n\nStill grey."));
            var card = BoardStore.Parse(t, "WOR-0001 - X.md")!;
            Assert.Equal("Do it.", card.Description);

            _files.WriteAllText(file, "# WOR-0001: X\n\n## Description\n\nDo it.\n\n## QA notes\n\n### old\n\nA.\n\n## How to check\n\nRun it.\n");
            QaNotes.Add(file, "B.", new DateTime(2026, 11, 17, 11, 0, 0), _files);
            t = _files.ReadAllText(file);
            Assert.Contains("### old\n\nA.\n\n### 2026-11-17 11:00\n\nB.\n\n## How to check\n\nRun it.\n", t);
        }
    }

    [Fact]
    public void Attention_reason_goes_into_the_card_and_the_decision_report()
    {
        var dir = Path.Combine(Path.GetTempPath(), "darg-mem-attn");
        {
            var file = Path.Combine(dir, "WOR-0001 - X.md");
            _files.WriteAllText(file, "# WOR-0001: X\n\n- **Status:** QA Ready\n\n## Description\n\nDo it.\n\n## How to check\n\nRun it.\n");
            QaNotes.Add(file, "Needs a decision on the colour.", new DateTime(2026, 11, 17, 9, 5, 0), QaNotes.AttentionHeading, _files);
            var text = _files.ReadAllText(file);
            Assert.Contains("## Why it needs attention\n\n### 2026-11-17 09:05\n\nNeeds a decision on the colour.", text);
            Assert.DoesNotContain("## QA notes", text);
            var card = BoardStore.Parse(text, "WOR-0001 - X.md")!;
            var report = DecisionReport.Build(card, text, [], "", null, new DateTime(2026, 11, 17, 9, 6, 0));
            Assert.Contains("## Why it needs attention", report);
            Assert.Contains("Needs a decision on the colour.", report);
        }
    }

    [Fact]
    public void Rework_preface_carries_the_notes_and_points_at_how_to_check()
    {
        var p = ReportStore.ReworkPreface("  The button is grey.  ");
        Assert.Contains("The button is grey.", p);
        Assert.Contains("How to check", p);
        Assert.Contains("## QA notes", p);
        Assert.Contains("fresh QA report", p);
        var own = p.Replace("The button is grey.", "");
        Assert.DoesNotContain("\"", own);
        foreach (var c in "<>&|") Assert.DoesNotContain(c, own);
    }

    [Fact]
    public void Rework_preface_adds_the_premise_step_from_the_second_QA_note()
    {
        string Card(int n) => "# T\n\n## QA notes\n\n" + string.Join("\n\n", Enumerable.Range(1, n).Select(i => $"### 2026-12-0{i} 10:00\n\nNote {i}.")) + "\n";
        Assert.Equal(1, QaNotes.Count(Card(1)));
        Assert.Equal(2, QaNotes.Count(Card(2)));
        Assert.DoesNotContain(ReportStore.PremiseStep, ReportStore.ReworkPreface("x", QaNotes.Count(Card(1))));
        Assert.Contains(ReportStore.PremiseStep, ReportStore.ReworkPreface("x", QaNotes.Count(Card(2))));
        Assert.Contains("assumption the earlier fixes shared", ReportStore.ReworkPreface("x", 3));
    }

    [Fact]
    public void Flow_send_back_adds_the_premise_step_on_the_third_engineer_round()
    {
        Assert.DoesNotContain(ReportStore.PremiseStep, FlowStore.SendBackPrompt("QA", "bad", 1, 3));
        Assert.Contains(ReportStore.PremiseStep, FlowStore.SendBackPrompt("QA", "bad", 2, 3));
    }

    [Fact]
    public void Qa_run_prompt_checks_without_changing_and_goes_on_a_command_line()
    {
        var card = new Card("WOR-0108", "QA", "QA Ready", "", "Task", [], "x.md", "");
        var p = ReportStore.QaRunPrompt("Darg", card, "C:\\b\\x.md");
        Assert.Contains(ReportStore.QaEvidence, p);
        Assert.Contains("How to check", p);
        Assert.Contains("Change no code", p);
        Assert.DoesNotContain("\"", p);
        foreach (var c in "<>&|") Assert.DoesNotContain(c, p);
    }

    [Fact]
    public void Card_and_QA_agents_run_the_whole_suite_and_pass_over_no_failing_test()
    {
        var card = new Card("WOR-0127", "tests", "QA Ready", "", "Task", [], "x.md", "");
        var qa = ReportStore.QaRunPrompt("Darg", card, "C:\\b\\x.md", "Done", "For Human Attention", "needs more work");
        var work = ReportStore.Rules("r", card, "QA Ready", "a1");
        foreach (var p in new[] { qa, work })
        {
            Assert.Contains("whole test suite", p);
            Assert.Contains("never passed over as unrelated", p);
        }
        Assert.Contains("add one that fails without your change", work);
        Assert.DoesNotContain("add one that fails", qa);
        foreach (var c in "\"<>&|") Assert.DoesNotContain(c, ReportStore.TestSuite + ReportStore.AddTest);
    }

    [Fact]
    public void QA_prompts_and_the_Full_sweep_QA_stage_fail_a_card_only_for_what_they_can_show()
    {
        var card = new Card("RIG-0004", "QA", "QA Ready", "", "Task", [], "x.md", "");
        var sweep = string.Join(' ', FlowStore.FullSweep.Split('\n').Select(l => l.Trim()));
        foreach (var p in new[] { ReportStore.CheckPrompt("Darg", card, "x.md"), ReportStore.QaRunPrompt("Darg", card, "x.md"), sweep })
        {
            Assert.Contains("FAIL only for a problem you can show with a command and its output against what the card asked for", p);
            Assert.Contains("a worry, style point or out-of-scope issue becomes a follow-up card and does not fail the card", p);
        }
        // the Engineer's side is untouched
        Assert.Contains("never passed over as unrelated", ReportStore.Rules("r", card, "QA Ready", "a1"));
    }

    [Fact]
    public void Check_prompt_points_at_the_card_and_goes_on_a_command_line()
    {
        var card = new Card("WOR-0075", "QA", "QA Ready", "", "Task", [], "x.md", "");
        var p = ReportStore.CheckPrompt("Darg", card, "C:\\b\\x.md");
        Assert.Contains("How to check", p);
        Assert.Contains("WOR-0075", p);
        Assert.DoesNotContain("\"", p);
        foreach (var c in "<>&|") Assert.DoesNotContain(c, p);
    }

    [Fact]
    public void QA_prompts_name_the_folder_for_worktrees_and_stay_command_line_safe()
    {
        var card = new Card("WOR-0277", "QA", "QA Ready", "", "Task", [], "x.md", "");
        var folder = QaWorktrees.FolderFor("D:/r/Repo", "ab12");
        Assert.EndsWith("/Repo/.claude/worktrees/qa/ab12", folder);
        foreach (var p in new[] { ReportStore.CheckPrompt("Darg", card, "x.md", folder), ReportStore.QaRunPrompt("Darg", card, "x.md", "Done", "Attention", "Rework", folder) })
        {
            Assert.Contains(folder + "/", p);
            Assert.DoesNotContain("\"", p);
            Assert.Contains("never make a copy of the repo or a build of it", p);
            foreach (var c in "<>&|") Assert.DoesNotContain(c, p);
        }
        Assert.DoesNotContain(".claude/worktrees/qa", ReportStore.QaRunPrompt("Darg", card, "x.md"));
    }

    [Fact]
    public void Follow_up_card_rules_name_the_project_and_card_and_stay_command_line_safe()
    {
        var card = new Card("WOR-0303", "follow-ups", "QA Ready", "", "Task", [], "x.md", "");
        var rules = FollowUpCards.Rules("darg", card.Id);
        Assert.Contains("project: darg", rules);
        Assert.Contains("$DARG_API/new-card", rules);
        Assert.Contains("follow-up from WOR-0303", rules);
        Assert.Contains("make none", rules);
        Assert.Contains(TicketQuality.Shape, rules);
        foreach (var p in new[] { ReportStore.CheckPrompt("Darg", card, "x.md", null, "darg"), ReportStore.QaRunPrompt("Darg", card, "x.md", "Done", "Attention", "Rework", null, "darg") })
        {
            Assert.Contains(FollowUpCards.QaRules("darg", card.Id), p);
            Assert.DoesNotContain("\"", p);
            foreach (var c in "<>&|") Assert.DoesNotContain(c, p);
        }
        Assert.DoesNotContain("new-card", ReportStore.QaRunPrompt("Darg", card, "x.md"));
        var report = ReportStore.Rules("r", card, "QA Ready", "a1");
        Assert.Contains("## Left (anything not done, each with the id of the follow-up card you made for it, or None;", report);
        Assert.Contains("only if you made follow-up cards, ## Left", report);
    }

    [Fact]
    public void QA_prompts_tell_the_agent_to_use_the_projects_verify_skill_when_it_has_one()
    {
        var card = new Card("RIG-0006", "verify", "QA", "", "Task", [], "x.md", "");
        var skills = new[] { "verify-darg" };
        foreach (var p in new[] { ReportStore.CheckPrompt("Darg", card, "x.md", null, "darg", skills), ReportStore.QaRunPrompt("Darg", card, "x.md", "Done", "Attention", "Rework", null, "darg", skills) })
        {
            Assert.Contains("`verify-darg`", p);
            Assert.Contains("read it and use it", p);
            Assert.DoesNotContain("\"", p);
            foreach (var c in "<>&|") Assert.DoesNotContain(c, p);
        }
        Assert.Contains("verify-darg", ReportStore.QaRunPrompt("Darg", card, "x.md", verifySkills: skills));
    }

    [Fact]
    public void QA_prompts_say_nothing_of_verify_skills_when_the_project_has_none()
    {
        var card = new Card("RIG-0006", "verify", "QA", "", "Task", [], "x.md", "");
        foreach (var p in new[] { ReportStore.CheckPrompt("Darg", card, "x.md"), ReportStore.QaRunPrompt("Darg", card, "x.md"), ReportStore.QaRunPrompt("Darg", card, "x.md", verifySkills: []) })
            Assert.DoesNotContain("verify skill", p);
    }

    [Fact]
    public void Verify_skills_are_found_by_name_in_a_repo_and_its_worktree_each_once_and_only_with_a_SKILL_md()
    {
        _files.WriteAllText("D:/r/.claude/skills/verify-darg/SKILL.md", "---\nname: verify-darg\n---");
        _files.WriteAllText("D:/r/.claude/skills/verify-site/SKILL.md", "x");
        _files.WriteAllText("D:/r/.claude/skills/verify-empty/notes.md", "no SKILL.md here");
        _files.WriteAllText("D:/r/.claude/skills/other/SKILL.md", "not a verify skill");
        _files.WriteAllText("D:/w/.claude/skills/verify-darg/SKILL.md", "the same skill in a worktree");
        Assert.Equal(["verify-darg", "verify-site"], VerifySkills.Find(_files, ["D:/r", "D:/w", "D:/none", ""]));
        Assert.Empty(VerifySkills.Find(_files, ["D:/none"]));
    }
}
