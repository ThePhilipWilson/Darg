using Darg.Core;
using Xunit;

namespace Darg.Core.Tests;

/// <summary>AGE-0001: a saved agent's paths as tokens that read on both machines.</summary>
[Collection(AgentStoreHooks.Name)] // WOR-0431: saves and flushes through AgentStore's one static writer, which a hook test can hold
public class PathTokensTests : IDisposable
{
    const string WinRepo = @"D:\GitHub\ThePhilipWilson\Darg";
    const string MacRepo = "/Users/philip/Code/Darg";

    static readonly PathTokens Win = new(
        darg: @"D:\GitHub\ThePhilipWilson\Darg\.darg",
        instance: @"C:\Users\Philip\AppData\Roaming\Darg\home",
        home: @"C:\Users\Philip",
        repos: [WinRepo, @"D:\GitHub\ThePhilipWilson\Website\Workspace"]);

    static readonly PathTokens Mac = new(
        darg: "/Users/philip/Code/Darg/.darg",
        instance: "/Users/philip/Library/Application Support/Darg/home",
        home: "/Users/philip",
        repos: [MacRepo, "/Users/philip/Code/Workspace"]);

    readonly string _dir = Path.Combine(Path.GetTempPath(), "darg-pathtokens-" + Guid.NewGuid().ToString("N"));

    public void Dispose()
    {
        try { Directory.Delete(_dir, true); } catch (IOException) { }
    }

    // Every spelling the plan lists, of one file in the repo
    public static TheoryData<string> WindowsSpellings => new()
    {
        @"D:\GitHub\ThePhilipWilson\Darg\docs\design\plan.md",        // back slashes
        "D:/GitHub/ThePhilipWilson/Darg/docs/design/plan.md",          // forward slashes
        @"D:/GitHub/ThePhilipWilson/Darg/docs\design\plan.md",         // mixed, as a saved planner had it
        @"D:\\GitHub\\ThePhilipWilson\\Darg\\docs\\design\\plan.md",   // JSON-doubled back slashes
        @"d:\github\thephilipwilson\darg\docs\design\plan.md",         // drive and folder case
        @"D:\GitHub\ThePhilipWilson\Darg\\docs/design\\plan.md",       // every separator at once
    };

    [Theory]
    [MemberData(nameof(WindowsSpellings))]
    public void Every_Windows_spelling_becomes_one_token_and_reads_on_the_Mac(string path)
    {
        var token = Win.Tokenise(path);
        Assert.Equal("{repo:Darg}/docs/design/plan.md", token);
        Assert.Equal("/Users/philip/Code/Darg/docs/design/plan.md", Mac.Expand(token));
        Assert.Equal(@"D:\GitHub\ThePhilipWilson\Darg\docs\design\plan.md", Win.Expand(token));
    }

    [Theory]
    [InlineData(@"D:\GitHub\ThePhilipWilson\Darg\", "{repo:Darg}/", "/Users/philip/Code/Darg/")]
    [InlineData("D:/GitHub/ThePhilipWilson/Darg/", "{repo:Darg}/", "/Users/philip/Code/Darg/")]
    [InlineData(@"D:\GitHub\ThePhilipWilson\Darg", "{repo:Darg}", "/Users/philip/Code/Darg")]
    public void A_trailing_slash_or_none_is_kept(string path, string token, string onMac)
    {
        Assert.Equal(token, Win.Tokenise(path));
        Assert.Equal(onMac, Mac.Expand(token));
    }

    [Theory]
    [InlineData("/Users/philip/Code/Darg/docs/design/plan.md", "{repo:Darg}/docs/design/plan.md", @"D:\GitHub\ThePhilipWilson\Darg\docs\design\plan.md")]
    [InlineData("/Users/philip/Code/Darg/.darg/reports", "{darg}/reports", @"D:\GitHub\ThePhilipWilson\Darg\.darg\reports")]
    [InlineData("/Users/philip/Library/Application Support/Darg/home/previews/a b.png", "{instance}/previews/a b.png", @"C:\Users\Philip\AppData\Roaming\Darg\home\previews\a b.png")]
    [InlineData("/Users/philip/.claude/x.png", "{home}/.claude/x.png", @"C:\Users\Philip\.claude\x.png")]
    [InlineData("/Users/philip/Code/Workspace/", "{repo:Workspace}/", @"D:\GitHub\ThePhilipWilson\Website\Workspace\")]
    public void Mac_paths_read_on_Windows(string path, string token, string onWindows)
    {
        Assert.Equal(token, Mac.Tokenise(path));
        Assert.Equal(onWindows, Win.Expand(token));
    }

    [Theory]
    [InlineData(@"D:\GitHub\ThePhilipWilson\Darg\.darg\artifacts\abc", "{darg}/artifacts/abc")] // .darg wins over its repo
    [InlineData(@"C:\Users\Philip\AppData\Roaming\Darg\home\previews\p.png", "{instance}/previews/p.png")] // the instance over home
    [InlineData(@"C:\Users\Philip\Pictures\x.png", "{home}/Pictures/x.png")]
    [InlineData(@"D:\GitHub\ThePhilipWilson\Darg\.claude\worktrees\age-0001", "{repo:Darg}/.claude/worktrees/age-0001")]
    public void The_deepest_root_wins(string path, string token) => Assert.Equal(token, Win.Tokenise(path));

    [Theory]
    [InlineData(@"E:\Elsewhere\pic.png")]
    [InlineData("/opt/tools/x")]
    [InlineData(@"D:\GitHub\ThePhilipWilson\Darg-old\docs")] // a sibling whose name starts the same isn't under the repo
    [InlineData(@"D:\GitHub\ThePhilipWilson\Darg.old")]
    [InlineData(@"X:\D:\GitHub\ThePhilipWilson\Darg")] // the root inside another path
    [InlineData("--add-dir")]
    [InlineData("")]
    public void A_path_under_no_root_stays_as_it_is(string path)
    {
        Assert.Equal(path, Win.Tokenise(path));
        Assert.Equal(path, Mac.Expand(Win.Tokenise(path)));
    }

    [Theory]
    [InlineData(@"\\nas\share\Site\src\a.cs")]
    [InlineData("//nas/share/Site/src/a.cs")]
    [InlineData(@"\/nas\share/Site\src\a.cs")]
    [InlineData(@"\\\\nas\\share\\Site\\src\\a.cs")]
    public void A_UNC_root_keeps_its_two_leading_slashes(string path)
    {
        var unc = new PathTokens(null, null, null, [@"\\nas\share\Site"]);
        Assert.Equal("{repo:Site}/src/a.cs", unc.Tokenise(path));
        Assert.Equal(@"\\nas\share\Site\src\a.cs", unc.Expand("{repo:Site}/src/a.cs"));
        Assert.Equal(@"\nas\share\Site\src\a.cs", unc.Tokenise(@"\nas\share\Site\src\a.cs")); // one slash is another place
        Assert.Equal("/nas/share/Site/src/a.cs", unc.Tokenise("/nas/share/Site/src/a.cs"));
    }

    // ProjectDetect writes every repo with forward slashes, so a share found at \\nas\share\Site is listed in instance.json
    // as //nas/share/Site. On Windows that's the same share; on the Mac POSIX reads //x as /x, so it stays a plain path there.
    [Theory]
    [InlineData(@"\\nas\share\Site\src\a.cs")]
    [InlineData("//nas/share/Site/src/a.cs")]
    [InlineData(@"\/nas\share/Site\src\a.cs")]
    [InlineData(@"\\\\nas\\share\\Site\\src\\a.cs")]
    public void A_UNC_root_written_with_forward_slashes_is_the_same_share_on_Windows(string path)
    {
        if (!OperatingSystem.IsWindows()) return;
        var unc = new PathTokens(null, null, null, ["//nas/share/Site"]);
        Assert.Equal("{repo:Site}/src/a.cs", unc.Tokenise(path));
        Assert.Equal(@"\\nas\share\Site\src\a.cs", unc.Expand("{repo:Site}/src/a.cs"));
        Assert.Equal("/nas/share/Site/src/a.cs", unc.Tokenise("/nas/share/Site/src/a.cs")); // one slash is another place
        Assert.Equal(@"\nas\share\Site\src\a.cs", unc.Tokenise(@"\nas\share\Site\src\a.cs"));
    }

    [Fact]
    public void A_root_ending_a_sentence_is_still_under_a_root()
    {
        Assert.Equal("look in {repo:Darg}. Or in {repo:Darg}/docs.", Win.Tokenise(@"look in D:\GitHub\ThePhilipWilson\Darg. Or in D:\GitHub\ThePhilipWilson\Darg\docs."));
        Assert.Equal(@"D:\GitHub\ThePhilipWilson\Darg.old", Win.Tokenise(@"D:\GitHub\ThePhilipWilson\Darg.old"));
    }

    [Fact]
    public void A_token_with_no_root_here_is_kept_for_a_machine_that_has_it()
    {
        Assert.Equal("{repo:Gamma}/src", Mac.Expand("{repo:Gamma}/src"));
        Assert.Equal("{repo:Gamma}/src", Mac.Tokenise("{repo:Gamma}/src")); // and saved again as it was
        Assert.Equal("{repo:Gamma}/src", PathTokens.None.Expand("{repo:Gamma}/src"));
    }

    [Fact]
    public void Paths_inside_text_are_tokenised_too()
    {
        var briefing = @"write a self-contained HTML file into C:\Users\Philip\AppData\Roaming\Darg\home\artifacts\545a, one file per artifact; see D:/GitHub/ThePhilipWilson/Darg/docs\design.";
        var token = Win.Tokenise(briefing);
        Assert.Equal("write a self-contained HTML file into {instance}/artifacts/545a, one file per artifact; see {repo:Darg}/docs/design.", token);
        Assert.Equal("write a self-contained HTML file into /Users/philip/Library/Application Support/Darg/home/artifacts/545a, one file per artifact; see /Users/philip/Code/Darg/docs/design.", Mac.Expand(token));
        Assert.DoesNotContain(@"\", Win.Expand(token)); // forward slashes inside text on Windows too
    }

    [Fact]
    public void JSON_inside_an_argument_stays_valid_JSON()
    {
        var arg = @"{""dirs"":[""D:\\GitHub\\ThePhilipWilson\\Darg\\docs"",""E:\\x""]}";
        var token = Win.Tokenise(arg);
        Assert.Equal(@"{""dirs"":[""{repo:Darg}/docs"",""E:\\x""]}", token);
        var back = Win.Expand(token);
        Assert.Equal(@"{""dirs"":[""D:/GitHub/ThePhilipWilson/Darg/docs"",""E:\\x""]}", back);
        System.Text.Json.JsonDocument.Parse(back).Dispose();
    }

    [Fact]
    public void A_record_saved_with_Windows_roots_loads_with_Mac_roots()
    {
        var record = new AgentRecord
        {
            Id = "a1", Name = "card agent", Cwd = @"D:\GitHub\ThePhilipWilson\Darg\.claude\worktrees\age-0001",
            Plan = @"D:/GitHub/ThePhilipWilson/Darg/docs\design\agents.md",
            Args = ["--add-dir", @"D:\GitHub\ThePhilipWilson\Darg\.darg\reports", "--add-dir", @"C:\Users\Philip\AppData\Roaming\Darg\home\artifacts\a1",
                "--add-dir", "D:/GitHub/ThePhilipWilson/Website/Workspace/", "--add-dir", @"E:\Elsewhere"],
            Items =
            [
                new() { Kind = "user", Text = @"look at D:\GitHub\ThePhilipWilson\Darg\x" }, // text isn't a path field: left alone
                new() { Kind = "tool", ImagePath = @"c:\users\philip\AppData\Roaming\Darg\home\previews\p1.png", Images = [@"D:\\GitHub\\ThePhilipWilson\\Darg\\shot.png", "/opt/elsewhere.png"] },
            ],
        };
        AgentStore.Save(_dir, record, Win);

        var raw = File.ReadAllText(AgentStore.PathOf(_dir, "a1"));
        Assert.DoesNotContain(@"C:\\Users", raw, StringComparison.OrdinalIgnoreCase);
        Assert.DoesNotContain("ThePhilipWilson/Darg", raw);
        Assert.Contains("{darg}/reports", raw);
        // the agent's own record is untouched by the save
        Assert.Equal(@"D:\GitHub\ThePhilipWilson\Darg\.claude\worktrees\age-0001", record.Cwd);
        Assert.Equal(@"c:\users\philip\AppData\Roaming\Darg\home\previews\p1.png", record.Items[1].ImagePath);

        var mac = Assert.Single(AgentStore.List(_dir, Mac));
        Assert.Equal("/Users/philip/Code/Darg/.claude/worktrees/age-0001", mac.Cwd);
        Assert.Equal("/Users/philip/Code/Darg/docs/design/agents.md", mac.Plan);
        Assert.Equal(["--add-dir", "/Users/philip/Code/Darg/.darg/reports", "--add-dir", "/Users/philip/Library/Application Support/Darg/home/artifacts/a1",
            "--add-dir", "/Users/philip/Code/Workspace/", "--add-dir", @"E:\Elsewhere"], mac.Args);
        Assert.Equal(@"look at D:\GitHub\ThePhilipWilson\Darg\x", mac.Items[0].Text);
        Assert.Equal("/Users/philip/Library/Application Support/Darg/home/previews/p1.png", mac.Items[1].ImagePath);
        Assert.Equal(["/Users/philip/Code/Darg/shot.png", "/opt/elsewhere.png"], mac.Items[1].Images);

        // and back on Windows, every path where it was
        var win = Assert.Single(AgentStore.List(_dir, Win));
        Assert.Equal(record.Cwd, win.Cwd);
        Assert.Equal(@"D:\GitHub\ThePhilipWilson\Darg\docs\design\agents.md", win.Plan);
        Assert.Equal(@"C:\Users\Philip\AppData\Roaming\Darg\home\previews\p1.png", win.Items[1].ImagePath);
        Assert.Equal(@"E:\Elsewhere", win.Args[^1]);
    }

    [Fact]
    public void A_record_saved_in_the_background_is_tokenised_too()
    {
        AgentStore.SaveLater(_dir, new AgentRecord { Id = "b", Cwd = WinRepo + @"\src" }, Win);
        AgentStore.Flush(TimeSpan.FromSeconds(120)); // WOR-0407: until the save is written, not a time a loaded machine can outlast
        Assert.Contains("{repo:Darg}/src", File.ReadAllText(AgentStore.PathOf(_dir, "b")));
        Assert.Equal(MacRepo + "/src", Assert.Single(AgentStore.List(_dir, Mac)).Cwd);
    }

    [Fact]
    public void A_store_folder_finds_its_project_roots()
    {
        var instance = Path.Combine(_dir, "inst");
        var repo = Path.Combine(_dir, "code", "Alpha");
        Directory.CreateDirectory(repo);
        Directory.CreateDirectory(instance);
        File.WriteAllText(Path.Combine(instance, "instance.json"),
            System.Text.Json.JsonSerializer.Serialize(new { projects = new[] { new { id = "alpha", name = "Alpha", repos = new[] { repo } } } }));
        var store = AgentStore.Folder("alpha", instance);
        var cwd = Path.Combine(repo, "src", "Thing");
        var artifacts = Path.Combine(instance, "projects", "alpha", "artifacts", "x");
        AgentStore.Save(store, new AgentRecord { Id = "c", Cwd = cwd, Args = ["--add-dir", artifacts, "--add-dir", Path.Combine(repo, ".darg", "reports")] });

        var raw = File.ReadAllText(AgentStore.PathOf(store, "c"));
        Assert.Contains("\"{repo:Alpha}/src/Thing\"", raw);
        Assert.Contains("\"{instance}/projects/alpha/artifacts/x\"", raw);
        Assert.Contains("\"{darg}/reports\"", raw);
        var back = Assert.Single(AgentStore.List(store));
        Assert.Equal(cwd, back.Cwd);
        Assert.Equal(artifacts, back.Args[1]);
        Assert.Equal(Path.Combine(repo, ".darg", "reports"), back.Args[3]);
    }
}
