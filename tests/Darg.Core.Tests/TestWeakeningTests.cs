using Darg.Core.Boards;
using Darg.Core.Git;

namespace Darg.Core.Tests;

public class TestWeakeningTests
{
    static string Diff(string path, string removed = "", string added = "", bool deleted = false) =>
        $"diff --git a/{path} b/{path}\n" + (deleted ? "deleted file mode 100644\n" : "") + $"--- a/{path}\n+++ b/{path}\n@@ -1,3 +1,3 @@\n" +
        string.Concat(removed.Split('\n', StringSplitOptions.RemoveEmptyEntries).Select(l => "-" + l + "\n")) +
        string.Concat(added.Split('\n', StringSplitOptions.RemoveEmptyEntries).Select(l => "+" + l + "\n"));

    static string[] Kinds(string diff) => [.. TestWeakening.Find(diff).Select(f => f.Kind)];

    [Fact]
    public void A_removed_test_is_found()
    {
        var f = Assert.Single(TestWeakening.Find(Diff("tests/Darg.Core.Tests/FooTests.cs", "    [Fact]\n    public void Works() { }")));
        Assert.Equal("Tests removed", f.Kind);
        Assert.Equal("tests/Darg.Core.Tests/FooTests.cs", f.File);
    }

    [Fact]
    public void A_deleted_test_file_is_found()
    {
        Assert.Equal(["Tests removed"], Kinds(Diff("tests/A/BarTests.cs", "[Fact]\nvoid A() { Assert.True(x); }\n[Theory]\nvoid B() { }", deleted: true)));
    }

    [Fact]
    public void A_skip_added_is_found()
    {
        Assert.Equal(["Test skipped"], Kinds(Diff("tests/A/FooTests.cs", "[Fact]", "[Fact(Skip = \"flaky\")]")));
        Assert.Equal(["Test skipped"], Kinds(Diff("tests/A/FooTests.cs", "", "[Ignore]")));
    }

    [Fact]
    public void A_deleted_assert_is_found()
    {
        var f = Assert.Single(TestWeakening.Find(Diff("tests/A/FooTests.cs", "        Assert.Equal(3, x.Count);\n        Assert.True(x.Ok);", "        Assert.True(x.Ok);")));
        Assert.Equal("Asserts removed", f.Kind);
    }

    [Fact]
    public void A_raised_timeout_is_found()
    {
        var f = Assert.Single(TestWeakening.Find(Diff("tests/A/FooTests.cs", "    await app.Until(() => done, timeout: TimeSpan.FromSeconds(30));", "    await app.Until(() => done, timeout: TimeSpan.FromSeconds(300));")));
        Assert.Equal("Timeout raised", f.Kind);
        Assert.Contains("30 became 300", f.Detail);
        Assert.Equal(["Timeout raised"], Kinds(Diff("tests/A/FooTests.cs", "[Fact(Timeout = 1000)]", "[Fact(Timeout = 60000)]")));
    }

    [Fact]
    public void A_lowered_timeout_is_not_found()
    {
        Assert.Empty(TestWeakening.Find(Diff("tests/A/FooTests.cs", "var timeout = 300;", "var timeout = 30;")));
    }

    [Fact]
    public void A_baseline_increase_is_found()
    {
        var f = Assert.Single(TestWeakening.Find(Diff("src/.editorconfig", "# count RS0030: 4", "# count RS0030: 6")));
        Assert.Equal("Baseline raised", f.Kind);
        Assert.Contains("RS0030", f.Detail);
        Assert.Equal(["Baseline raised"], Kinds(Diff("tests/.editorconfig", "", "[Foo.cs]\n# count SEAM001: 2")));
    }

    [Fact]
    public void A_baseline_decrease_is_not_found()
    {
        Assert.Empty(TestWeakening.Find(Diff("src/.editorconfig", "# count RS0030: 6", "# count RS0030: 4")));
    }

    [Fact]
    public void An_ordinary_refactor_is_not_flagged()
    {
        var refactor =
            Diff("tests/A/FooTests.cs", "    [Fact]\n    public void Old_name() { Assert.Equal(1, Make().Count); }", "    [Fact]\n    public void New_name() { Assert.Equal(1, Make().Count); }") +
            Diff("src/Darg.Core/Foo.cs", "var wait = 5;\n[Fact]\nAssert.True(a);", "var wait = 5;\nvar timeout = 1;") +
            Diff("tests/A/Moved.cs", "", "[Fact]\nvoid Moved() { Assert.True(x); }") +
            Diff("tests/A/Old.cs", "[Fact]\nvoid Moved() { Assert.True(x); }", "");
        Assert.Empty(TestWeakening.Find(refactor));
    }

    [Fact]
    public void Non_test_files_are_not_read_for_tests()
    {
        Assert.Empty(TestWeakening.Find(Diff("src/Darg.Core/Foo.cs", "[Fact]\nAssert.True(a);", "Skip = true;")));
    }

    [Fact]
    public void The_prompt_lists_the_findings_and_is_silent_without_any()
    {
        var card = new Card("WOR-0108", "QA", "QA Ready", "", "Task", [], "x.md", "");
        var found = TestWeakening.Find(Diff("tests/A/FooTests.cs", "[Fact]"));
        var section = TestWeakening.Section(found);
        var with = ReportStore.QaRunPrompt("Darg", card, "x.md", "Done", "Attention", "Rework", weakening: section);
        Assert.Contains("Tests removed (tests/A/FooTests.cs)", with);
        Assert.Contains("QA report", with);
        Assert.DoesNotContain("Tests removed", ReportStore.QaRunPrompt("Darg", card, "x.md", "Done", "Attention", "Rework", weakening: TestWeakening.Section([])));
        Assert.Equal("", TestWeakening.Section([]));
    }

    [Fact]
    public void A_finding_leaves_the_command_line_safe()
    {
        var section = TestWeakening.Section([new("Timeout raised", "tests/a.cs", "1 became 2 in `x && \"y\" | z < 1`")]);
        foreach (var c in "\"<>&|\n") Assert.DoesNotContain(c, section);
    }

    [Fact]
    public void A_checker_stage_prompt_carries_the_findings_and_another_stage_or_no_findings_leaves_it_alone()
    {
        var section = TestWeakening.Section(TestWeakening.Find(Diff("tests/A/FooTests.cs", "[Fact]")));
        var checker = TestWeakening.ForStage("You are the QA.", true, section);
        Assert.StartsWith("You are the QA.", checker);
        Assert.Contains("Tests removed (tests/A/FooTests.cs)", checker);
        Assert.Equal("You are the Engineer.", TestWeakening.ForStage("You are the Engineer.", false, section));
        Assert.Equal("You are the QA.", TestWeakening.ForStage("You are the QA.", true, TestWeakening.Section([])));
    }

    sealed class ScriptedGit(Func<string[], GitOutput> answer) : IGit
    {
        public List<string[]> Asked { get; } = [];
        public bool IsRepo(string root) => true;
        public GitOutput Run(string dir, IReadOnlyList<string> args, TimeSpan timeout, IReadOnlyDictionary<string, string>? env = null, string? input = null)
        {
            Asked.Add([.. args]);
            return answer([.. args]);
        }
    }

    [Fact]
    public void A_branch_ahead_of_head_is_diffed_against_it()
    {
        var git = new ScriptedGit(a => a[0] switch
        {
            "rev-parse" => GitOutput.Text(0, "abc\n"),
            "rev-list" => GitOutput.Text(0, "2\n"),
            "diff" => GitOutput.Text(0, Diff("tests/A/FooTests.cs", "[Fact]")),
            _ => GitOutput.Text(1, ""),
        });
        var found = TestWeakening.Read(new GitClient(git), "/r", "RIG-0005", "rig-0005");
        Assert.Equal("Tests removed", Assert.Single(found).Kind);
        Assert.Contains(git.Asked, a => a[0] == "diff" && a.Contains("HEAD...rig-0005"));
    }

    [Fact]
    public void A_merged_branch_is_found_by_the_card_id_in_commit_subjects()
    {
        var git = new ScriptedGit(a => a[0] switch
        {
            "rev-parse" => GitOutput.Text(1, ""),
            "log" => GitOutput.Text(0, "aaa111\tRIG-0005: the thing\nbbb222\tRIG-00050: another card\n"),
            "show" => GitOutput.Text(0, Diff("tests/A/FooTests.cs", "[Fact]")),
            _ => GitOutput.Text(1, ""),
        });
        var found = TestWeakening.Read(new GitClient(git), "/r", "RIG-0005", "rig-0005");
        Assert.Single(found);
        var show = Assert.Single(git.Asked, a => a[0] == "show");
        Assert.Contains("aaa111", show);
        Assert.DoesNotContain("bbb222", show);
    }

    [Fact]
    public void A_repo_git_cannot_read_gives_no_findings()
    {
        var git = new ScriptedGit(_ => GitOutput.Text(128, "", "not a repo"));
        Assert.Empty(TestWeakening.Read(new GitClient(git), "/r", "RIG-0005", "rig-0005"));
    }
}
