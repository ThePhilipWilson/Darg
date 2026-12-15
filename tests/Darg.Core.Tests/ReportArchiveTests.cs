using Darg.Core;
using Xunit;

namespace Darg.Core.Tests;

public class ReportArchiveTests
{
    static string Folder() => Path.Combine(Path.GetTempPath(), "darg-mem-reports-" + Guid.NewGuid().ToString("N"));

    static void Write(MemoryFileStore files, string folder, string name, string status, string card) =>
        files.WriteAllText(Path.Combine(folder, name + ".md"), $"---\nstatus: {status}\ncard: {card}\ntitle: t\ndate: 2026-11-17 10:00\nread: true\n---\n\n## Done\nx\n");

    [Fact]
    public void ArchivesDoneReportsOutOfTheMainListAndRestoresThem()
    {
        var files = new MemoryFileStore();
        var f = Folder();
        {
            Write(files, f, "20261117-1000-WOR-1", "done", "WOR-1");
            Write(files, f, "20261117-1001-WOR-2", "qa", "WOR-2");
            var all = ReportStore.List(f, files);
            Assert.Equal(1, ReportArchive.Archive(f, "Story: A/B", all, files)); // the QA one stays; odd characters are made safe
            Assert.Single(ReportStore.List(f, files));
            var archived = ReportArchive.List(f, files);
            Assert.Single(archived);
            Assert.Equal("Story_ A_B", archived[0].Story);
            Assert.Equal(1, ReportArchive.Restore(f, archived, files));
            Assert.Equal(2, ReportStore.List(f, files).Count);
            Assert.Empty(ReportArchive.List(f, files));
            Assert.False(files.DirectoryExists(Path.Combine(f, "archive", "Story_ A_B")));
        }
    }

    // WOR-0261: a link to a report lands on Reports only for a file the section lists; the report flow's flat archive
    // (archive/<file>) and anything deeper isn't, nor a sync conflict's copy or a file outside the folder
    [Theory]
    [InlineData("20261117-1000-WOR-1.md", true)]
    [InlineData("archive/Printing/20261117-1000-WOR-1.md", true)]
    [InlineData("archive/20261117-1000-WOR-1-qa.md", false)]
    [InlineData("archive/Printing/old/20261117-1000-WOR-1.md", false)]
    [InlineData("20261117-1000-WOR-1.mine.md", false)]
    [InlineData("notes.txt", false)]
    [InlineData("../elsewhere.md", false)]
    public void Lists_only_what_the_Reports_section_shows(string rel, bool expected)
    {
        var f = Path.Combine(Path.GetTempPath(), "darg-reports-x", "reports");
        Assert.Equal(expected, ReportArchive.Lists(f, Path.Combine(f, rel)));
        // the folder with a trailing slash and the file in forward slashes, as a link writes it
        Assert.Equal(expected, ReportArchive.Lists(f + Path.DirectorySeparatorChar, Path.Combine(f, rel).Replace(Path.DirectorySeparatorChar, '/')));
    }
}
