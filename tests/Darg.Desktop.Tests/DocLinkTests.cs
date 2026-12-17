using Avalonia;
using Avalonia.Controls;
using Avalonia.Headless.XUnit;
using Avalonia.VisualTree;
using Darg.Core;
using Darg.Desktop.ViewModels;

namespace Darg.Desktop.Tests;

/// <summary>WOR-0192: a link to a .md file in a reply (agent transcripts and Fettle have no link handler of their own)
/// opens in the Docs viewer, relative to the project's repo or docs folder or absolute, instead of Windows' default app.</summary>
public class DocLinkTests
{
    static void Seed(DargApp app, string reply) =>
        AgentStore.Save(AgentStore.ChatsFolder("proj", app.Home, app.UserHomeFolder), new AgentRecord
        {
            Id = "chat-docs", Name = "Doc chat", Cwd = app.Home, Project = "proj", Created = DateTime.Now, Updated = DateTime.Now,
            Items = [new ItemRecord { Kind = "user", Text = "where is the proposal" }, new ItemRecord { Kind = "text", Text = reply }],
        });

    static async Task Show(DargApp app, string reply)
    {
        Seed(app, reply);
        await app.Start();
        await app.Api("show", new { project = "proj", section = "Agents" });
        var fettle = app.Main.Mascot;
        fettle.ShowProject(null);
        fettle.SelectedChat = fettle.Chats.Single(c => c.Id == "chat-docs");
        fettle.Open = true;
        await DargApp.Settle(200);
    }

    static void Click(DargApp app, string target)
    {
        var link = app.Window.GetVisualDescendants().OfType<TextBlock>().Single(t => ToolTip.GetTip(t) as string == target && t.IsEffectivelyVisible);
        var top = TopLevel.GetTopLevel(link)!;
        var at = link.TranslatePoint(new Point(link.Bounds.Width / 2, link.Bounds.Height / 2), top)!.Value;
        Avalonia.Headless.HeadlessWindowExtensions.MouseMove(top, at);
        Avalonia.Headless.HeadlessWindowExtensions.MouseDown(top, at, Avalonia.Input.MouseButton.Left);
        Avalonia.Headless.HeadlessWindowExtensions.MouseUp(top, at, Avalonia.Input.MouseButton.Left);
    }

    [AvaloniaFact]
    public async Task A_relative_md_link_in_a_reply_opens_the_file_in_Docs_from_the_repo()
    {
        using var app = DargApp.Make();
        Directory.CreateDirectory(Path.Combine(app.Repo, "docs", "Work"));
        File.WriteAllText(Path.Combine(app.Repo, "docs", "Work", "PROPOSAL.md"), "# The proposal\n\nSplit the backlog.\n");
        await Show(app, "See [the proposal](docs/Work/PROPOSAL.md) for it.");
        Click(app, "docs/Work/PROPOSAL.md");
        await DargApp.Settle();

        Assert.Equal(Section.Docs, app.Project.Section);
        var docs = app.Project.Docs!;
        Assert.EndsWith("docs/Work/PROPOSAL.md", docs.Selected!.Path.Replace('\\', '/'));
        Assert.StartsWith("Outside the docs folder", docs.Status);
        app.Shot("doc-open");
        Assert.Equal("", app.Crashes());
    }

    [AvaloniaFact]
    public async Task An_absolute_md_link_and_one_in_the_docs_folder_open_in_Docs()
    {
        using var app = DargApp.Make();
        var abs = Path.Combine(app.Repo, "README.md").Replace('\\', '/');
        await Show(app, $"The [readme]({abs}) and [the plan](PLAN.md).");
        Click(app, abs);
        await DargApp.Settle();
        Assert.Equal(Section.Docs, app.Project.Section);
        Assert.Equal(abs, app.Project.Docs!.Selected!.Path, ignoreCase: true);

        await app.Api("show", new { project = "proj", section = "Agents" });
        Click(app, "PLAN.md");
        await DargApp.Settle();
        Assert.Equal(Section.Docs, app.Project.Section);
        Assert.Equal("PLAN.md", app.Project.Docs!.Selected!.Path);
    }

    [AvaloniaFact]
    public async Task A_missing_md_file_says_so_in_the_Docs_status_line()
    {
        using var app = DargApp.Make();
        await Show(app, "Gone: [x](docs/Nope.md).");
        Click(app, "docs/Nope.md");
        await DargApp.Settle();
        Assert.Equal(Section.Docs, app.Project.Section);
        Assert.StartsWith("No doc at", app.Project.Docs!.Status);
        Assert.Contains("Nope.md", app.Project.Docs.Status);
    }

    /// <summary>A report the agent wrote, as a test agent writes one (no card properties, only read:).</summary>
    static string SeedReport(DargApp app, string name = "blood-angels-bits-survey.md")
    {
        var folder = Directory.CreateDirectory(ReportStore.FolderFor("proj", app.Home)).FullName;
        var file = Path.Combine(folder, name);
        File.WriteAllText(file, "---\nread: false\n---\n\n# Blood Angels _Bits survey\n\nUnits with a _Builder.\n");
        return Path.GetFullPath(file);
    }

    static async Task ReportShows(DargApp app, string file)
    {
        await app.Until(() => app.Project.Section == Section.Reports
            && app.Project.Reports?.Selected?.Report.File is { } f && string.Equals(Path.GetFullPath(f), file, StringComparison.OrdinalIgnoreCase),
            "the survey picked in Reports");
        app.Shot("report-open");
        Assert.Equal("", app.Crashes());
    }

    // WOR-0261: the agent's own words, a path relative to the project's working files in backticks with a backslash
    [AvaloniaFact]
    public async Task A_backticked_report_path_in_a_reply_opens_the_report_in_Reports()
    {
        using var app = DargApp.Make();
        var file = SeedReport(app);
        await Show(app, @"The survey is written to `reports\blood-angels-bits-survey.md`. It lists the units that have a `_Builder`.");
        Click(app, file);
        await ReportShows(app, file);
    }

    // as the Home project the card came from: no repo and no docs folder, so its reports are in <instance>/projects/<id>
    [AvaloniaFact]
    public async Task A_report_path_opens_in_a_project_with_no_repo_or_docs()
    {
        using var app = DargApp.Make();
        var config = Path.Combine(app.Home, "instance.json");
        var json = System.Text.Json.Nodes.JsonNode.Parse(File.ReadAllText(config))!;
        var project = json["projects"]![0]!.AsObject();
        project.Remove("repos"); project.Remove("docs");
        File.WriteAllText(config, json.ToJsonString());
        var file = SeedReport(app);
        Assert.StartsWith(Path.Combine(app.Home, "projects"), file, StringComparison.OrdinalIgnoreCase);
        await Show(app, @"The survey is written to `reports\blood-angels-bits-survey.md`.");
        Click(app, file);
        await ReportShows(app, file);
    }

    [AvaloniaFact]
    public async Task A_markdown_link_to_a_report_opens_it_in_Reports_not_Docs()
    {
        using var app = DargApp.Make();
        var file = SeedReport(app);
        await Show(app, "See [the survey](.darg/reports/blood-angels-bits-survey.md).");
        Click(app, ".darg/reports/blood-angels-bits-survey.md");
        await ReportShows(app, file);
    }

    // QA on WOR-0261: the report flow archives a done card's QA reports flat in reports/archive/, which Reports doesn't
    // list; a link to one opened an empty Reports page. It opens in Docs, as a .md link did before this card.
    [AvaloniaFact]
    public async Task A_link_to_a_report_archived_flat_opens_in_Docs_not_an_empty_Reports()
    {
        using var app = DargApp.Make();
        Directory.CreateDirectory(Path.Combine(ReportStore.FolderFor("proj", app.Home), ReportArchive.FolderName));
        var file = SeedReport(app, Path.Combine(ReportArchive.FolderName, "20261201-1000-WOR-0001-qa.md"));
        await Show(app, "The old QA report: `.darg/reports/archive/20261201-1000-WOR-0001-qa.md`.");
        Click(app, file);
        await DargApp.Settle();
        Assert.Equal(Section.Docs, app.Project.Section);
        Assert.EndsWith(".darg/reports/archive/20261201-1000-WOR-0001-qa.md", app.Project.Docs!.Selected!.Path.Replace('\\', '/'), StringComparison.OrdinalIgnoreCase);
        app.Shot("flat-archive-in-docs");
        Assert.Equal("", app.Crashes());
    }

    [AvaloniaFact]
    public async Task A_link_to_a_report_in_a_story_archive_opens_it_in_Reports()
    {
        using var app = DargApp.Make();
        // short names: a path that wraps in Fettle's narrow box puts the middle of its box between the lines, where a click lands on nothing
        Directory.CreateDirectory(Path.Combine(ReportStore.FolderFor("proj", app.Home), ReportArchive.FolderName, "Print"));
        var file = SeedReport(app, Path.Combine(ReportArchive.FolderName, "Print", "survey.md"));
        await Show(app, @"`reports\archive\Print\survey.md`");
        Click(app, file);
        await ReportShows(app, file);
        Assert.True(app.Project.Reports!.ShowArchived);
    }

    [AvaloniaFact]
    public async Task Backticked_code_that_names_no_file_here_stays_code()
    {
        using var app = DargApp.Make();
        SeedReport(app);
        await Show(app, "Not written yet: `reports/nope.md`, and `git status`.");
        var tips = app.Window.GetVisualDescendants().OfType<TextBlock>().Select(t => ToolTip.GetTip(t) as string).OfType<string>().ToList();
        Assert.DoesNotContain(tips, t => t.Contains("nope.md"));
        Assert.Equal(Section.Agents, app.Project.Section);
    }

    [Theory]
    [InlineData("docs/Work/X.md", true)]
    [InlineData("D:/repo/X.md#part", true)]
    [InlineData("file:///D:/repo/X.md", true)]
    [InlineData("https://example.com/X.md", false)]
    [InlineData("mailto:a@b.c", false)]
    [InlineData("src/Program.cs", false)]
    [InlineData("card:WOR-0001", false)]
    [InlineData("wiki:Note", false)]
    public void Only_markdown_files_are_doc_links(string link, bool expected) =>
        Assert.Equal(expected, Views.MarkdownView.IsDocLink(link));
}
