using Avalonia.Headless.XUnit;
using Darg.Core;
using Darg.Core.Boards;

namespace Darg.Desktop.Tests;

public class FlowQaReportTests
{
    [AvaloniaFact]
    public async Task A_passing_Full_sweep_leaves_the_QA_stages_last_message_as_an_archived_qa_report_and_the_done_report_says_so()
    {
        using var app = DargApp.Make();
        var card = app.Card("FAKE_VERDICT PASS a sound change", "Backlog");
        await app.Start();
        _ = new MemoryClaude(app);
        await app.Api("show", new { project = "proj", section = "Board" });
        await app.Api("queue-new", new { project = "proj", name = "Sweep" });
        await app.Api("queue-run", new { project = "proj", queue = "Sweep" });
        var done = app.Board.Columns.Last().Name;
        await app.Until(() => app.Read(card.Id).Status == done, "the passing card to go to done", 60);

        var files = DiskFileStore.Instance;
        var reports = app.Project.Reports!.Folder;
        var archive = Path.Combine(reports, DecisionReport.ArchiveFolder);
        IEnumerable<AgentReport> Of(string folder) => ReportStore.List(folder, files).Where(r => r.Card == card.Id);
        await app.Until(() => Of(archive).Any(r => r.Qa), "the QA report to be archived", 30);
        var qa = Of(archive).Single(r => r.Qa);
        Assert.EndsWith($"-{card.Id}-qa.md", qa.File);
        Assert.Contains("VERDICT: PASS", qa.Body);
        Assert.DoesNotContain(Of(reports), r => r.Qa);

        await app.Until(() => Of(reports).Any(r => !r.Qa), "the done report", 30);
        var doneReport = files.ReadAllText(Of(reports).Single(r => !r.Qa).File);
        Assert.Contains("its QA report is in the reports archive folder", doneReport);
        Assert.Contains("Checked: Checked the work.", doneReport);
        Assert.Equal("", app.Crashes());
    }

    [Fact]
    public void A_done_report_only_claims_an_archived_QA_report_when_there_is_one()
    {
        var card = new Card("T-0001", "A change", "Done", "", "", [], "", "");
        var now = new DateTime(2027, 1, 1, 10, 0, 0);
        var without = DecisionReport.BuildDone(card, "", [], "", null, now);
        Assert.DoesNotContain("QA report is in the reports archive folder", without);
        var qa = new AgentReport("x-qa.md", "T-0001", "A change", "QA", [], "", "2027-01-01 10:00", false, "## Checked\n\nDid it.", Qa: true);
        var with = DecisionReport.BuildDone(card, "", [], "", qa, now);
        Assert.Contains("QA report is in the reports archive folder", with);
    }
}
