using Darg.Core;

namespace Darg.Core.Tests;

public sealed class ProjectHomeTests
{
    [Fact]
    public void A_line_of_pictures_is_a_picture_row()
    {
        var blocks = Markdown.Parse("# Title\n\n![shot](docs/shot.png)\n\nText after.");
        var row = Assert.IsType<MdImages>(blocks[1]);
        Assert.Equal(new MdImage("shot", "docs/shot.png"), Assert.Single(row.Images));
        Assert.IsType<MdParagraph>(blocks[2]);
    }

    [Fact]
    public void Badges_and_html_pictures_keep_their_links_and_order()
    {
        var md = """
            <p align="center">
              <a href="https://example.com"><img src="logo.png" alt="Logo" width="200"></a>
            </p>
            [![CI](https://ci.example/badge.svg)](https://ci.example) ![Stars](stars.svg "title")
            """;
        var blocks = Markdown.Parse(md);
        var row = Assert.IsType<MdImages>(Assert.Single(blocks));
        Assert.True(row.Centred);
        Assert.Equal(
            [new MdImage("Logo", "logo.png", "https://example.com", 200),new MdImage("CI", "https://ci.example/badge.svg", "https://ci.example"), new MdImage("Stars", "stars.svg")],
            row.Images);
    }

    [Theory]
    [InlineData("Look at ![this](a.png) here")]
    [InlineData("<https://example.com>")]
    [InlineData("List<string> is a type")]
    [InlineData("<T>")]
    public void Lines_with_text_stay_paragraphs(string line) =>
        Assert.IsType<MdParagraph>(Assert.Single(Markdown.Parse(line)));

    [Fact]
    public void A_picture_in_a_sentence_is_a_link_named_by_its_alt_text()
    {
        var spans = Markdown.Inline("Look at ![the board](shots/board.png) and [![CI](b.svg)](https://ci) now");
        Assert.Contains(spans, s => s.Text == "the board" && s.Link == "shots/board.png");
        Assert.Contains(spans, s => s.Text == "CI" && s.Link == "https://ci");
        Assert.DoesNotContain(spans, s => s.Text.Contains('!'));
    }

    [Fact]
    public void Readme_is_the_first_repos_then_the_docs_folders()
    {
        var root = Directory.CreateTempSubdirectory("wb-home-").FullName;
        try
        {
            var a = Directory.CreateDirectory(Path.Combine(root, "a")).FullName;
            var b = Directory.CreateDirectory(Path.Combine(root, "b")).FullName;
            var docs = Directory.CreateDirectory(Path.Combine(root, "docs")).FullName;
            var project = new ProjectConfig { Repos = [a, b, Path.Combine(root, "missing")], Docs = docs };
            Assert.Null(ProjectHome.Readme(project, DiskFileStore.Instance));
            File.WriteAllText(Path.Combine(docs, "index.md"), "# Docs");
            Assert.Equal(Path.Combine(docs, "index.md"), ProjectHome.Readme(project, DiskFileStore.Instance));
            File.WriteAllText(Path.Combine(b, "readme.md"), "# B");
            Assert.Equal(Path.Combine(b, "readme.md"), ProjectHome.Readme(project, DiskFileStore.Instance));
            File.WriteAllText(Path.Combine(a, "README.md"), "# A");
            Assert.Equal(Path.Combine(a, "README.md"), ProjectHome.Readme(project, DiskFileStore.Instance));
        }
        finally { Directory.Delete(root, true); }
    }

    [Fact]
    public void Log_is_parsed_and_read_from_a_real_repo()
    {
        var log = Repo.ParseLog("abc1234\u001fFirst line\u001fSomeone\u001f2026-11-16T21:00:00+00:00\u001e\ndef5678\u001fSecond\u001fOther\u001fnot a date\u001e");
        Assert.Equal(new Commit("abc1234", "First line", "Someone", new DateTimeOffset(2026, 11, 16, 21, 0, 0, TimeSpan.Zero)), Assert.Single(log));

        // a repo of four commits made here, not this checkout (WOR-0440): git log over a checkout with every agent's worktree
        // nested in it and the machine paging was what ran out of its time, and the test is about reading the log, not the repo
        var repo = Directory.CreateTempSubdirectory("darg-home-log-").FullName;
        try
        {
            var wait = TimeSpan.FromMinutes(2);
            Assert.Equal(0, GitRunner.Default.Run(repo, wait, "init", "-q", "-b", "main").Code);
            for (var i = 1; i <= 4; i++)
                Assert.Equal(0, GitRunner.Default.Run(repo, wait, "-c", "user.name=t", "-c", "user.email=t@example.com", "commit", "-q", "--allow-empty", "-m", $"commit {i}").Code);
            var read = Repo.Log(repo, GitRunner.Default.Git, 3);
            Assert.Equal(3, read.Count);
            Assert.Equal("commit 4", read[0].Subject);
        }
        finally { try { Directory.Delete(repo, recursive: true); } catch (Exception e) when (e is IOException or UnauthorizedAccessException) { } }
    }

    [Fact]
    public void Ago_reads_as_words()
    {
        var now = new DateTimeOffset(2026, 11, 16, 15, 0, 0, TimeZoneInfo.Local.GetUtcOffset(new DateTime(2026, 11, 16)));
        Assert.Equal("just now", ProjectHome.Ago(now.AddSeconds(-20), now));
        Assert.Equal("5 min ago", ProjectHome.Ago(now.AddMinutes(-5), now));
        Assert.Equal("3 h ago", ProjectHome.Ago(now.AddHours(-3), now));
        Assert.Equal("yesterday", ProjectHome.Ago(now.AddHours(-20), now));
        Assert.Equal("4 days ago", ProjectHome.Ago(now.AddDays(-4), now));
        Assert.Equal("2 Nov", ProjectHome.Ago(now.AddDays(-14), now));
    }
}
