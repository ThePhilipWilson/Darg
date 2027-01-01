using Darg.Core;
using Xunit;

namespace Darg.Core.Tests;

public class PlannerTests : IDisposable
{
    readonly string _dir = Path.Combine(Path.GetTempPath(), "darg-planner-" + Guid.NewGuid().ToString("N")[..8], "design");

    public PlannerTests() => Directory.CreateDirectory(_dir);
    public void Dispose() => Directory.Delete(Path.GetDirectoryName(_dir)!, true);

    [Fact]
    public void A_plan_is_named_for_the_words_before_a_colon_and_numbered_past_any_taken()
    {
        Assert.Equal(Path.Combine(_dir, "android-app.md"), Planner.FileFor(_dir, "Android app: answer agents from the phone", DiskFileStore.Instance));
        Assert.Equal(Path.Combine(_dir, "answer-agents-from-the-sofa-on.md"), Planner.FileFor(_dir, "Answer agents from the sofa, on my phone please", DiskFileStore.Instance));
        Assert.Equal(Path.Combine(_dir, "plan.md"), Planner.FileFor(_dir, "!!!", DiskFileStore.Instance));
        File.WriteAllText(Path.Combine(_dir, "android-app.md"), "# Android");
        Assert.Equal(Path.Combine(_dir, "android-app-2.md"), Planner.FileFor(_dir, "Android app: again", DiskFileStore.Instance));
        Assert.Equal(Path.Combine(_dir, "android-app-3.md"), Planner.FileFor(_dir, "Android app", DiskFileStore.Instance, [Path.Combine(_dir, "android-app-2.md")]));
    }

    [Fact]
    public void The_prompt_drafts_every_part_without_an_interview_into_the_named_file()
    {
        var file = Path.Combine(_dir, "phone.md");
        var p = Planner.Prompt("Proj", "Phone app: answer agents from the sofa", PlanKind.Feature, file, "D:/docs", "D:/tasks",
            [Path.Combine(_dir, "proj.md")], "In D:/docs, commit your work without asking, but never push.");
        Assert.Contains("> Phone app: answer agents from the sofa", p);
        Assert.Contains("Plan file: " + file, p);
        Assert.Contains("Don't interview me", p);
        Assert.Contains("Every call you aren't sure of goes into the plan's Questions", p);
        Assert.Contains("D:/docs", p);
        Assert.Contains("D:/tasks", p);
        Assert.Contains(Path.Combine(_dir, "proj.md"), p);
        Assert.Contains("3 of 3", p);
        Assert.Contains("**Blocked by:**", p);
        Assert.Contains("Look for gaps", p);
        Assert.Contains("draft both designs briefly, favouring the one where each piece of state has one owner", p);
        Assert.Contains("whose recommended option is your pick", p);
        Assert.Contains("commit your work without asking, but never push. Commit only the plan file", p);
        Assert.Contains("change only that part's lines", p);
        Assert.Contains("## Cards", p);
        Assert.DoesNotContain("## Features", p);
        Assert.DoesNotContain("parent:", p);

        var project = Planner.Prompt("Proj", "Proj itself", PlanKind.Project, file, null, null, [], null, parent: "darg");
        Assert.Contains("## Features", project);
        Assert.DoesNotContain("## Cards", project);
        Assert.Contains("parent: darg", project);
        Assert.Contains("Don't commit the plan.", project);
        Assert.Contains("Darg starts a planner on each and links its plan here", project);
        Assert.DoesNotContain("one of the Features of the project plan", project);

        var feature = Planner.Prompt("Proj", "Search: find cards", PlanKind.Feature, file, null, null, [], null, parent: "darg");
        Assert.Contains("parent: darg", feature);
        Assert.Contains("one of the Features of the project plan " + Path.Combine(Path.GetDirectoryName(file)!, "darg.md") + ": read it first", feature);
    }

    [Fact]
    public void The_shape_in_the_prompt_parses_as_a_plan_whose_card_scores_three()
    {
        var p = Planner.Prompt("Proj", "Phone", PlanKind.Feature, Path.Combine(_dir, "phone.md"), null, null, [], null);
        var lines = p.Replace("\r\n", "\n").Split('\n');
        var start = Array.IndexOf(lines, "   ---");
        var end = Array.FindIndex(lines, start + 1, l => l.StartsWith("   Questions:"));
        var shape = string.Join("\n", lines[start..end].Select(l => l.Length >= 3 ? l[3..] : l));
        var plan = PlanDoc.Parse(shape);
        Assert.Equal("feature", plan.Kind);
        Assert.Equal("draft", plan.Status);
        Assert.Equal("Name", plan.Title);
        Assert.Single(plan.Goals);
        Assert.Single(plan.NotDoing);
        var q = Assert.Single(plan.Questions);
        Assert.Equal(2, q.Options.Count);
        Assert.Single(q.Options, o => o.Recommended);
        Assert.True(q.Open);
        Assert.Contains("approach", plan.Design);
        var card = Assert.Single(plan.Cards);
        Assert.Equal(3, card.Score.Stars);
        Assert.Empty(card.BlockedBy);
    }

    [Fact]
    public void A_change_message_names_the_file_and_holds_the_planner_to_the_part()
    {
        var m = Planner.ChangeMessage("D:/design/phone.md", "Goals", "make the goals sharper");
        Assert.StartsWith("make the goals sharper", m);
        Assert.Contains("Plan file: D:/design/phone.md", m);
        Assert.Contains("Change only its Goals part", m);
        Assert.DoesNotContain("Change only", Planner.ChangeMessage("D:/design/phone.md", null, "anything"));
    }

    const string Before = """
        ---
        kind: feature
        status: draft
        ---
        # Phone

        On the phone.

        ## Goals
        - Answer agents.

        ## Questions

        ### Which way?
        - **This** (recommended): quick.
        - **That**: slow.

        **Answer:** This (Philip, 2026-11-21)

        ## Design
        A thin client.

        ## Cards

        ### First
        Do it.
        """;

    [Fact]
    public void What_a_planner_changes_outside_the_part_it_was_asked_about_is_put_back()
    {
        var file = Path.Combine(_dir, "phone.md");
        var before = Before.ReplaceLineEndings("\r\n");
        var after = before.Replace("- Answer agents.", "- Answer agents from the sofa.\r\n- Never miss a decision.")
            .Replace("A thin client.", "A thick client.").Replace("**Answer:** This (Philip, 2026-11-21)\r\n", "").Replace("# Phone", "# Phone app");
        File.WriteAllText(file, after);

        var put = Planner.KeepOnly(file, before, "Goals", DiskFileStore.Instance);

        Assert.Equal(["the title and properties", "Questions", "Design"], put);
        var text = File.ReadAllText(file);
        Assert.Equal(before.Replace("- Answer agents.", "- Answer agents from the sofa.\r\n- Never miss a decision."), text);
    }

    [Fact]
    public void A_planner_that_kept_to_the_part_is_left_alone()
    {
        var file = Path.Combine(_dir, "phone.md");
        var after = Before.Replace("A thin client.", "A thin client over the API.");
        File.WriteAllText(file, after);
        Assert.Empty(Planner.KeepOnly(file, Before, "Design", DiskFileStore.Instance));
        Assert.Equal(after, File.ReadAllText(file));
        Assert.Equal("A thin client over the API.", Planner.Part(after, "design"));
    }

    [Fact]
    public void What_darg_writes_to_the_plan_during_a_held_turn_stands_and_only_the_planners_other_changes_go_back()
    {
        var file = Path.Combine(_dir, "phone.md");
        var other = Path.Combine(_dir, "other.md");
        File.WriteAllText(file, Before.ReplaceLineEndings("\r\n"));
        File.WriteAllText(other, Before);
        using var hold = PlanHold.Start(file, "Goals", DiskFileStore.Instance)!;

        File.WriteAllText(file, File.ReadAllText(file).Replace("- Answer agents.", "- Answer agents from the sofa.").Replace("A thin client.", "A thick client."));
        Assert.True(PlanStore.Answer(file, "Which way?", "That", "Philip", new DateTime(2026, 11, 22), DiskFileStore.Instance));
        Assert.True(PlanStore.SetProperty(file, "status", "agreed", DiskFileStore.Instance));
        Assert.True(PlanStore.SetCardId(file, "First", "AND-0009", DiskFileStore.Instance));
        Assert.True(PlanStore.SetSection(file, "Not doing", "- Tablets.", DiskFileStore.Instance));
        Assert.True(PlanStore.SetSection(other, "Design", "Elsewhere.", DiskFileStore.Instance));

        var put = hold.Finish();

        Assert.Equal(["Design"], put);
        var text = File.ReadAllText(file);
        Assert.Contains("- Answer agents from the sofa.", text);
        Assert.Contains("A thin client.", text);
        Assert.DoesNotContain("A thick client.", text);
        Assert.Contains("**Answer:** That (Philip", text);
        Assert.DoesNotContain("**Answer:** This", text);
        Assert.Contains("status: agreed", text);
        Assert.Contains("### AND-0009", text);
        Assert.Equal("- Tablets.", Planner.Part(text, "Not doing"));
        Assert.DoesNotContain("Elsewhere", text);
        Assert.Contains("\r\n", text);
        Assert.DoesNotMatch("[^\r]\n", text);
    }

    [Fact]
    public void A_held_turn_with_nothing_else_written_still_puts_back_what_the_planner_changed()
    {
        var file = Path.Combine(_dir, "phone.md");
        File.WriteAllText(file, Before);
        var hold = PlanHold.Start(file, "Design", DiskFileStore.Instance)!;
        File.WriteAllText(file, Before.Replace("A thin client.", "A thin client over the API.").Replace("# Phone", "# Phone app"));
        Assert.Equal(["the title and properties"], hold.Finish());
        Assert.Equal(Before.Replace("A thin client.", "A thin client over the API."), File.ReadAllText(file));
        Assert.Null(PlanHold.Start(Path.Combine(_dir, "none.md"), "Goals", DiskFileStore.Instance));
    }

    [Fact]
    public void Rebase_takes_the_parts_a_write_changed_and_keeps_the_rest()
    {
        var before = Before.ReplaceLineEndings("\n");
        var pre = before.Replace("A thin client.", "A thick client.");
        var post = pre.Replace("## Questions", "## Not doing\n- Tablets.\n\n## Questions").Replace("### First", "### AND-0001: First");
        var rebased = Planner.Rebase(before, pre, post);
        Assert.Equal(before.Replace("## Questions", "## Not doing\n- Tablets.\n\n## Questions").Replace("### First", "### AND-0001: First"), rebased);
        Assert.Equal(before, Planner.Rebase(before, pre, pre));
        Assert.DoesNotContain("## Design", Planner.Rebase(before, before, before.Replace("## Design\nA thin client.\n\n", "")));
    }

    [Fact]
    public void A_planners_change_in_a_part_the_page_also_writes_still_goes_back()
    {
        var file = Path.Combine(_dir, "phone.md");
        var two = Before.Replace("## Design", "### Second?\n- **Yes** (recommended): y.\n- **No**: n.\n\n## Design");
        File.WriteAllText(file, two);
        using var hold = PlanHold.Start(file, "Goals", DiskFileStore.Instance)!;
        File.WriteAllText(file, File.ReadAllText(file).Replace("- Answer agents.", "- Answer agents fast.").Replace("### Second?", "### Second, reworded?"));
        Assert.True(PlanStore.Answer(file, "Which way?", "That", "Philip", new DateTime(2026, 11, 22), DiskFileStore.Instance));

        var put = hold.Finish();

        Assert.Equal(["Questions"], put);
        var text = File.ReadAllText(file);
        Assert.Contains("- Answer agents fast.", text);
        Assert.Contains("**Answer:** That (Philip", text);
        Assert.Contains("### Second?", text);
        Assert.DoesNotContain("reworded", text);
    }

    const string Qs = "---\nstatus: draft\n---\n# Phone\n\n## Goals\n- Answer agents.\n\n## Questions\n### Which way?\n- **That** (recommended): t.\n- **Other**: o.\n\n## Design\nA thin client.\n\n## Cards\n### Build it\nDescription line.\n";

    [Fact]
    public void A_question_the_planner_adds_after_the_last_one_goes_back_when_the_page_answers_it()
    {
        var file = Path.Combine(_dir, "phone.md");
        File.WriteAllText(file, Qs);
        using var hold = PlanHold.Start(file, "Goals", DiskFileStore.Instance)!;
        File.WriteAllText(file, Qs.Replace("\n## Design", "### Added?\n- **Yes**: y.\n- **No**: n.\n\n## Design"));
        Assert.True(PlanStore.Answer(file, "Which way?", "That", "Philip", new DateTime(2026, 11, 22), DiskFileStore.Instance));

        Assert.Equal(["Questions"], hold.Finish());
        var text = File.ReadAllText(file);
        Assert.DoesNotContain("Added?", text);
        Assert.Contains("**Answer:** That (Philip", text);
    }

    [Fact]
    public void A_deletion_the_planner_made_beside_an_answer_and_an_added_question_goes_back()
    {
        var file = Path.Combine(_dir, "phone.md");
        File.WriteAllText(file, Qs);
        using var hold = PlanHold.Start(file, "Goals", DiskFileStore.Instance)!;
        File.WriteAllText(file, Qs.Replace("- **Other**: o.\n", "").Replace("\n## Design", "### Added?\n- **Yes**: y.\n\n## Design"));
        Assert.True(PlanStore.Answer(file, "Which way?", "That", "Philip", new DateTime(2026, 11, 22), DiskFileStore.Instance));

        Assert.Equal(["Questions"], hold.Finish());
        var text = File.ReadAllText(file);
        Assert.DoesNotContain("Added?", text);
        Assert.Contains("- **Other**: o.", text);
        Assert.Contains("**Answer:** That (Philip", text);
    }

    [Fact]
    public void A_line_the_planner_reworded_under_a_heading_make_cards_wrote_an_id_into_goes_back()
    {
        var file = Path.Combine(_dir, "phone.md");
        File.WriteAllText(file, Qs);
        using var hold = PlanHold.Start(file, "Goals", DiskFileStore.Instance)!;
        File.WriteAllText(file, Qs.Replace("Description line.", "Description reworded."));
        Assert.True(PlanStore.SetCardId(file, "Build it", "AND-0010", DiskFileStore.Instance));

        Assert.Equal(["Cards"], hold.Finish());
        var text = File.ReadAllText(file);
        Assert.Contains("### AND-0010: Build it", text);
        Assert.Contains("Description line.", text);
        Assert.DoesNotContain("reworded", text);
    }

    [Fact]
    public void Merge3_applies_the_writes_lines_to_mine_and_the_writes_win_where_both_changed()
    {
        const string pre = "a\nB\nc\nd\ne\nF\ng";
        const string mine = "a\nb\nc\nd\ne\nf\ng";
        Assert.Equal(mine + "\nh", Planner.Merge3(pre, mine, pre + "\nh"));
        Assert.Equal("x\n" + mine, Planner.Merge3(pre, mine, "x\n" + pre));
        Assert.Equal("a\nb\nc\nD\ne\nf\ng", Planner.Merge3(pre, mine, "a\nB\nc\nD\ne\nF\ng"));
        Assert.Equal("a\nb\nc\nd\nd2\ne\nf\ng", Planner.Merge3(pre, mine, "a\nB\nc\nd\nd2\ne\nF\ng"));
        Assert.Equal("a\nb\nc\ne\nf\ng", Planner.Merge3(pre, mine, "a\nB\nc\ne\nF\ng"));
        Assert.Equal("a\nB!\nc\nd\ne\nf\ng", Planner.Merge3(pre, mine, "a\nB!\nc\nd\ne\nF\ng"));
        Assert.Equal("a\nb\nC\nd\ne\nf\ng", Planner.Merge3(pre, mine, "a\nB\nC\nd\ne\nF\ng"));
        Assert.Equal(mine, Planner.Merge3(pre, mine, pre));
        Assert.Equal("z", Planner.Merge3(mine, mine, "z"));
        Assert.Equal("a\r\nb\r\nc\r\nD\r\ne\r\nf\r\ng", Planner.Merge3(pre, mine.Replace("\n", "\r\n"), "a\nB\nc\nD\ne\nF\ng"));
    }

    [Fact]
    public void Merge3_says_when_a_change_of_the_planners_stays_with_the_writes()
    {
        const string pre = "a\nB\nc\nd\ne\nF\ng";
        const string mine = "a\nb\nc\nd\ne\nf\ng";
        Assert.Equal("a\nB!\nc\nd\ne\nf\ng", Planner.Merge3(pre, mine, "a\nB!\nc\nd\ne\nF\ng", out var kept));
        Assert.False(kept);
        Assert.Equal("a\nb\nC\nd\ne\nf\ng", Planner.Merge3(pre, mine, "a\nB\nC\nd\ne\nF\ng", out kept));
        Assert.False(kept);
        Assert.Equal("a\nB!\nC\nd", Planner.Merge3("a\nB\nC\nd", "a\nb\nc\nd", "a\nB!\nC\nd", out kept));
        Assert.True(kept);
    }

    [Fact]
    public void A_planners_change_on_the_very_lines_the_page_writes_stays_and_is_named()
    {
        var file = Path.Combine(_dir, "phone.md");
        var before = Before.ReplaceLineEndings("\n");
        DiskFileStore.Instance.WriteAllText(file, before);
        using var hold = PlanHold.Start(file, "Goals", DiskFileStore.Instance)!;
        DiskFileStore.Instance.WriteAllText(file, before.Replace("- Answer agents.", "- Answer agents fast.").Replace("### First\nDo it.", "### First one\nDo it now."));
        Assert.True(PlanStore.SetCardId(file, "First one", "AND-0009", DiskFileStore.Instance));

        Assert.Empty(hold.Finish());
        Assert.Equal(["Cards"], hold.Kept);
        Assert.Contains("### AND-0009: First one", DiskFileStore.Instance.ReadAllText(file));
    }

    [Fact]
    public void Nothing_is_named_kept_when_the_planners_change_goes_back()
    {
        var file = Path.Combine(_dir, "phone.md");
        DiskFileStore.Instance.WriteAllText(file, Qs);
        using var hold = PlanHold.Start(file, "Goals", DiskFileStore.Instance)!;
        DiskFileStore.Instance.WriteAllText(file, Qs.Replace("Description line.", "Description reworded."));
        Assert.True(PlanStore.SetCardId(file, "Build it", "AND-0010", DiskFileStore.Instance));
        Assert.Equal(["Cards"], hold.Finish());
        Assert.Empty(hold.Kept);
    }

    [Fact]
    public void Kinds_read_as_typed()
    {
        Assert.Equal(PlanKind.Feature, Planner.ParseKind(null));
        Assert.Equal(PlanKind.Feature, Planner.ParseKind(" Feature "));
        Assert.Equal(PlanKind.Project, Planner.ParseKind("project"));
        Assert.Null(Planner.ParseKind("story"));
    }
}
