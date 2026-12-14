using Darg.Core.Platform.Adapters;
using Darg.Core;
using Xunit;

namespace Darg.Core.Tests;

public class ReportArchiveTests
{
    static string Folder()
    {
        var d = Path.Combine(Path.GetTempPath(), "darg-reports-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(d);
        return d;
    }

    static void Write(string folder, string name, string status, string card) =>
        File.WriteAllText(Path.Combine(folder, name + ".md"), $"---\nstatus: {status}\ncard: {card}\ntitle: t\ndate: 2026-11-17 10:00\nread: true\n---\n\n## Done\nx\n");

    [Fact]
    public void ArchivesDoneReportsOutOfTheMainListAndRestoresThem()
    {
        var f = Folder();
        try
        {
            Write(f, "20261117-1000-WOR-1", "done", "WOR-1");
            Write(f, "20261117-1001-WOR-2", "qa", "WOR-2");
            var all = ReportStore.List(f, DiskFileStore.Instance);
            Assert.Equal(1, ReportArchive.Archive(f, "Story: A/B", all, DiskFileStore.Instance)); // the QA one stays; odd characters are made safe
            Assert.Single(ReportStore.List(f, DiskFileStore.Instance));
            var archived = ReportArchive.List(f, DiskFileStore.Instance);
            Assert.Single(archived);
            Assert.Equal("Story_ A_B", archived[0].Story);
            Assert.Equal(1, ReportArchive.Restore(f, archived, DiskFileStore.Instance));
            Assert.Equal(2, ReportStore.List(f, DiskFileStore.Instance).Count);
            Assert.Empty(ReportArchive.List(f, DiskFileStore.Instance));
            Assert.False(Directory.Exists(Path.Combine(f, "archive", "Story_ A_B")));
        }
        finally { Directory.Delete(f, true); }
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
