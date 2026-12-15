using Darg.Core.Platform.Adapters;
using Darg.Core;
using Xunit;

namespace Darg.Core.Tests;

/// <summary>WOR-0092: a card landing in Needs Attention gets a decision report.</summary>
public class DecisionReportTests
{
    static readonly Card C = new("WOR-0200", "Do the thing", "For Human Attention", "", "Task", [], "WOR-0200 - Do the thing.md", "Make it do the thing.");
    const string CardText = "# WOR-0200: Do the thing\n\n- **Status:** For Human Attention\n\n## Description\n\nMake it do the thing.\n\n## How to check\n\nRun it and look.\n";

    [Fact]
    public void The_column_is_found_by_its_name_and_never_the_last()
    {
        Assert.Equal("For Human Attention", AttentionColumn.Find([new("a", "In Progress"), new("b", "For Human Attention"), new("c", "Done")]));
        Assert.Equal("Attention", AttentionColumn.Find([new("a", "Attention"), new("c", "Done")]));
        Assert.Null(AttentionColumn.Find([new("a", "In Progress"), new("c", "Needs Attention")]));
        Assert.Null(AttentionColumn.Find([new("a", "In Progress"), new("c", "Done")]));
    }

    [Fact]
    public void A_report_ends_in_a_decision_section_and_is_an_unread_pending_qa_report()
    {
        var text = DecisionReport.Build(C, CardText, ["abc1234"], "D:/repo", null, new DateTime(2026, 11, 17, 11, 0, 0));
        var r = ReportStore.Parse(text, "x/20261117-1100-WOR-0200-qa.md", DiskFileStore.Instance);
        Assert.True(r.Qa);
        Assert.False(r.Read);
        Assert.Equal("pending", r.Decision);
        Assert.Equal("WOR-0200", r.Card);
        Assert.Equal(["abc1234"], r.Commits);
        Assert.Contains("Make it do the thing.", DecisionReport.Section(text, "Asked"));
        Assert.Contains("Run it and look.", DecisionReport.Section(text, "Look at"));
        Assert.Contains("unchecked", DecisionReport.Section(text, "Checked"));
        var decision = text.IndexOf("## Decision", StringComparison.Ordinal);
        Assert.True(decision > text.IndexOf("## Checked", StringComparison.Ordinal));
        Assert.DoesNotContain("\n## ", text[(decision + 5)..]); // Decision is the last section
        Assert.Contains("- [ ] Approve", text);
        Assert.Contains("- [ ] Send back", text);
    }

    [Fact]
    public void An_agents_report_supplies_what_changed_and_what_was_checked()
    {
        var agent = new AgentReport("a.md", "WOR-0200", "t", "ag1", ["fff0001"], "D:/repo", "2026-11-17 10:00", true,
            "## Changed\n\nEdited X.\n\n## Look at\n\nPress Y.\n\n## Checked\n\nTests pass.", Qa: true);
        var text = DecisionReport.Build(C, CardText, [], "", agent, DateTime.Now);
        Assert.Contains("Edited X.", DecisionReport.Section(text, "Changed"));
        Assert.Contains("Press Y.", DecisionReport.Section(text, "Look at"));
        Assert.Contains("Tests pass.", DecisionReport.Section(text, "Checked"));
        Assert.Equal(["fff0001"], ReportStore.Parse(text, "x.md", DiskFileStore.Instance).Commits);
        Assert.Equal("ag1", ReportStore.Parse(text, "x.md", DiskFileStore.Instance).Agent);
    }

    [Fact]
    public void Write_makes_the_file_once_and_settling_ticks_the_box_and_keeps_the_notes()
    {
        var dir = Path.Combine(Path.GetTempPath(), "darg-decision-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(dir);
        try
        {
            var card = Path.Combine(dir, "card.md");
            File.WriteAllText(card, CardText);
            var reports = Path.Combine(dir, "reports");
            var now = new DateTime(2026, 11, 17, 11, 0, 0);
            var file = DecisionReport.Write(Darg.Core.Platform.Adapters.DiskFileStore.Instance, reports, C, card, "", now, TimeSpan.FromMinutes(2));
            Assert.NotNull(file);
            Assert.EndsWith("20261117-1100-WOR-0200-qa.md", file);
            Assert.Single(ReportStore.List(reports, DiskFileStore.Instance));
            // landing again straight away makes no second one
            Assert.Null(DecisionReport.Write(Darg.Core.Platform.Adapters.DiskFileStore.Instance, reports, C, card, "", now.AddSeconds(30), TimeSpan.FromMinutes(2)));
            Assert.Single(ReportStore.List(reports, DiskFileStore.Instance));

            DecisionReport.Settle(file!, DecisionReport.SentBack, "Wrong colour");
            var r = ReportStore.List(reports, DiskFileStore.Instance).Single();
            Assert.Equal("sent back", r.Decision);
            Assert.Contains("- [x] Send back", r.Body);
            Assert.Contains("- [ ] Approve", r.Body);
            Assert.Contains("Notes: Wrong colour", r.Body);
        }
        finally { Directory.Delete(dir, true); }
    }

    [Fact]
    public void Reaching_done_archives_the_qa_report_and_writes_a_done_report_carrying_it_over()
    {
        var dir = Path.Combine(Path.GetTempPath(), "darg-done-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(dir);
        try
        {
            var card = Path.Combine(dir, "card.md");
            File.WriteAllText(card, CardText);
            var reports = Path.Combine(dir, "reports");
            var enteredQa = new DateTime(2026, 11, 17, 11, 0, 0);
            // into QA: a QA report; again straight away: none
            Assert.NotNull(DecisionReport.Write(Darg.Core.Platform.Adapters.DiskFileStore.Instance, reports, C, card, "", enteredQa, TimeSpan.FromMinutes(2)));
            var qa = ReportStore.List(reports, DiskFileStore.Instance).Single();
            File.WriteAllText(qa.File, File.ReadAllText(qa.File).Replace("## Changed\n\n", "## Changed\n\nEdited X.\n\n").Replace("\r\n", "\n"));

            var done = enteredQa.AddMinutes(30);
            var archived = DecisionReport.Archive(Darg.Core.Platform.Adapters.DiskFileStore.Instance, reports, C.Id);
            Assert.Single(archived);
            Assert.Empty(ReportStore.List(reports, DiskFileStore.Instance));                         // gone from the list...
            Assert.True(File.Exists(Path.Combine(reports, "archive", "20261117-1100-WOR-0200-qa.md"))); // ...but kept
            Assert.Equal("approved", ReportStore.Parse(File.ReadAllText(archived[0].File), archived[0].File, DiskFileStore.Instance).Decision);

            var file = DecisionReport.WriteDone(Darg.Core.Platform.Adapters.DiskFileStore.Instance, reports, C, card, "", done, archived, TimeSpan.FromMinutes(10));
            Assert.NotNull(file);
            var r = ReportStore.List(reports, DiskFileStore.Instance).Single();
            Assert.Equal(ReportKind.Finished, r.Kind);
            Assert.False(r.Qa);
            Assert.False(r.Read);
            Assert.Contains("Edited X.", DecisionReport.Section(File.ReadAllText(file!), "Done"));
            Assert.Contains("Make it do the thing.", DecisionReport.Section(File.ReadAllText(file!), "Asked"));
            // an agent's (or an earlier) done report since the QA one means no second
            Assert.Null(DecisionReport.WriteDone(Darg.Core.Platform.Adapters.DiskFileStore.Instance, reports, C, card, "", done.AddMinutes(5), archived, TimeSpan.FromMinutes(10)));
            Assert.Single(ReportStore.List(reports, DiskFileStore.Instance));
        }
        finally { Directory.Delete(dir, true); }
    }

    [Fact]
    public void Clean_up_archives_done_cards_qa_reports_writes_the_done_report_and_is_idempotent()
    {
        var dir = Path.Combine(Path.GetTempPath(), "darg-clean-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(dir);
        try
        {
            var card = Path.Combine(dir, "card.md");
            File.WriteAllText(card, CardText);
            var reports = Path.Combine(dir, "reports");
            DecisionReport.Write(Darg.Core.Platform.Adapters.DiskFileStore.Instance, reports, C, card, "", new DateTime(2026, 11, 17, 11, 0, 0), TimeSpan.FromMinutes(2));
            var now = new DateTime(2026, 11, 17, 12, 0, 0);
            var (archived, written) = DecisionReport.CleanUp(Darg.Core.Platform.Adapters.DiskFileStore.Instance, reports, [(C, card)], _ => "", now);
            Assert.Equal((1, 1), (archived, written));
            Assert.Equal(ReportKind.Finished, ReportStore.List(reports, DiskFileStore.Instance).Single().Kind);
            Assert.Equal((0, 0), DecisionReport.CleanUp(Darg.Core.Platform.Adapters.DiskFileStore.Instance, reports, [(C, card)], _ => "", now.AddMinutes(1)));
            // a done card that never had a QA report is left alone
            var other = new Card("WOR-0999", "Old", "Done", "", "Task", [], "x.md", "");
            Assert.Equal((0, 0), DecisionReport.CleanUp(Darg.Core.Platform.Adapters.DiskFileStore.Instance, reports, [(other, card)], _ => "", now));
        }
        finally { Directory.Delete(dir, true); }
    }

    [Fact]
    public void An_agents_done_report_stops_darg_writing_one_and_approving_still_settles_the_archived_report()
    {
        var dir = Path.Combine(Path.GetTempPath(), "darg-done2-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(dir);
        try
        {
            var card = Path.Combine(dir, "card.md");
            File.WriteAllText(card, CardText);
            var reports = Path.Combine(dir, "reports");
            var now = new DateTime(2026, 11, 17, 12, 0, 0);
            File.Delete(card); File.WriteAllText(card, CardText);
            Directory.CreateDirectory(reports);
            File.WriteAllText(Path.Combine(reports, "20261117-1159-WOR-0200.md"),
                "---\ncard: WOR-0200\ntitle: t\ndate: 2026-11-17 11:59\nread: false\n---\n\n## Asked\n\nx\n\n## Done\n\ny\n\n## Left\n\nNone\n");
            Assert.Null(DecisionReport.WriteDone(Darg.Core.Platform.Adapters.DiskFileStore.Instance, reports, C, card, "", now, [], TimeSpan.FromMinutes(10)));
            Assert.Single(ReportStore.List(reports, DiskFileStore.Instance));

            // Approve in Reports settles by the old path after the card's move already archived it
            var qa = DecisionReport.Write(Darg.Core.Platform.Adapters.DiskFileStore.Instance, reports, C, card, "", now.AddHours(1), TimeSpan.FromMinutes(2))!;
            DecisionReport.Archive(Darg.Core.Platform.Adapters.DiskFileStore.Instance, reports, C.Id);
            DecisionReport.Settle(qa, DecisionReport.Approved, "ok");
            Assert.Contains("Notes: ok", File.ReadAllText(Path.Combine(reports, "archive", Path.GetFileName(qa))));
        }
        finally { Directory.Delete(dir, true); }
    }

    [Fact]
    public void Rules_tell_an_agent_the_report_for_that_column_is_darg_s()
    {
        var rules = ReportStore.Rules("r", C, "QA Ready", null, "For Human Attention");
        Assert.Contains("move the card to For Human Attention, don't write its decision report", rules);
        Assert.DoesNotContain("decision report", ReportStore.Rules("r", C, "QA Ready", null));
        foreach (var c in "<>&|\"") Assert.DoesNotContain(c, rules);
    }

    /// <summary>WOR-0298: a stub done report lists and links the docs the card's commits added or changed, and a card
    /// whose commits touch no docs gets the report it always did.</summary>
    [Fact]
    public void A_done_report_links_the_docs_the_cards_commits_wrote()
    {
        var dir = Path.Combine(Path.GetTempPath(), "darg-docs-" + Guid.NewGuid().ToString("N"));
        var repo = Path.Combine(dir, "repo");
        Directory.CreateDirectory(Path.Combine(repo, "docs", "design"));
        Directory.CreateDirectory(Path.Combine(repo, "src"));
        try
        {
            Git(repo, "init", "-q", "-b", "main");
            File.WriteAllText(Path.Combine(repo, "docs", "old.md"), "old");
            Git(repo, "add", "-A"); Git(repo, "commit", "-q", "-m", "start");
            File.WriteAllText(Path.Combine(repo, "docs", "agent cost.md"), "new doc");
            File.WriteAllText(Path.Combine(repo, "docs", "design", "plan.md"), "plan");
            File.WriteAllText(Path.Combine(repo, "docs", "chart.png"), "png");
            File.WriteAllText(Path.Combine(repo, "src", "Code.cs"), "code");
            Git(repo, "add", "-A"); Git(repo, "commit", "-q", "-m", "WOR-0200: measure it");
            File.WriteAllText(Path.Combine(repo, "docs", "design", "plan.md"), "plan, changed");
            File.Delete(Path.Combine(repo, "docs", "old.md")); // a deleted doc isn't one the card wrote
            Git(repo, "add", "-A"); Git(repo, "commit", "-q", "-m", "WOR-0200: more");
            File.WriteAllText(Path.Combine(repo, "src", "Code.cs"), "code 2");
            Git(repo, "add", "-A"); Git(repo, "commit", "-q", "-m", "WOR-0201: code only");

            var commits = DecisionReport.CommitsFor(repo, C.Id);
            Assert.Equal(2, commits.Count);
            var docs = DecisionReport.DocsFor(repo, commits, null);
            Assert.Equal(["docs/agent cost.md", "docs/chart.png", "docs/design/plan.md"], docs.Order(StringComparer.Ordinal));
            // the project's docs folder, full or relative, narrows it; one outside the repo has none
            Assert.Equal(["docs/design/plan.md"], DecisionReport.DocsFor(repo, commits, Path.Combine(repo, "docs", "design")));
            Assert.Equal(["docs/design/plan.md"], DecisionReport.DocsFor(repo, commits, "docs/design"));
            Assert.Empty(DecisionReport.DocsFor(repo, commits, Path.Combine(dir, "vault", "Code")));

            var card = Path.Combine(dir, "card.md");
            File.WriteAllText(card, CardText);
            var reports = Path.Combine(dir, "reports");
            var file = DecisionReport.WriteDone(Darg.Core.Platform.Adapters.DiskFileStore.Instance, reports, C, card, repo, new DateTime(2026, 12, 5, 10, 0, 0), [], TimeSpan.FromMinutes(10), Path.Combine(repo, "docs"));
            var done = DecisionReport.Section(File.ReadAllText(file!), "Done");
            Assert.Contains("[docs/agent cost.md](docs/agent%20cost.md)", done);
            Assert.Contains("[docs/design/plan.md](docs/design/plan.md)", done);
            Assert.Contains("`docs/chart.png`", done); // not a markdown file: named, not linked
            Assert.DoesNotContain("Code.cs", done);
            Assert.DoesNotContain("old.md", done);
            Assert.Contains("Docs: ", done);

            // a card whose commits wrote no docs: just the commits, as before
            var other = C with { Id = "WOR-0201" };
            var otherFile = DecisionReport.WriteDone(Darg.Core.Platform.Adapters.DiskFileStore.Instance, reports, other, card, repo, new DateTime(2026, 12, 5, 10, 0, 0), [], TimeSpan.FromMinutes(10), Path.Combine(repo, "docs"));
            var otherDone = DecisionReport.Section(File.ReadAllText(otherFile!), "Done");
            Assert.DoesNotContain("Docs", otherDone);
            Assert.Equal(DecisionReport.BuildDone(other, CardText, DecisionReport.CommitsFor(repo, other.Id), repo, null, new DateTime(2026, 12, 5, 10, 0, 0)),
                File.ReadAllText(otherFile!));
        }
        finally
        {
            foreach (var f in Directory.EnumerateFiles(dir, "*", SearchOption.AllDirectories)) File.SetAttributes(f, FileAttributes.Normal);
            Directory.Delete(dir, true);
        }
    }

    [Fact]
    public void The_docs_folder_is_read_from_the_repos_top()
    {
        var repo = Path.Combine(Path.GetTempPath(), "r");
        Assert.Equal("docs/", DecisionReport.DocsUnder(repo, null));
        Assert.Equal("docs/", DecisionReport.DocsUnder(repo, Path.Combine(repo, "docs") + Path.DirectorySeparatorChar));
        Assert.Equal("notes/docs/", DecisionReport.DocsUnder(repo, "notes/docs"));
        Assert.Equal("", DecisionReport.DocsUnder(repo, repo));
        Assert.Null(DecisionReport.DocsUnder(repo, Path.Combine(Path.GetTempPath(), "vault")));
        Assert.Null(DecisionReport.DocsUnder(repo, Path.Combine(Path.GetTempPath(), "repo2", "docs")));
        Assert.Equal("", DecisionReport.DocsLine([]));
    }

    static string Git(string cwd, params string[] args)
    {
        var (o, e, code) = BoundedGit.Git(cwd, args, before: new[] { "-c", "user.name=t", "-c", "user.email=t@example.com" });
        if (code != 0) throw new InvalidOperationException($"git {string.Join(' ', args)}: {e}");
        return o;
    }
}
