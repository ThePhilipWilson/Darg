using Darg.Core;

namespace Darg.Core.Tests;

public sealed class ArtifactTests
{
    static readonly string _home = Path.GetFullPath("/art-mem");
    readonly MemoryFileStore _files = new();

    string Make(string agent, string name, string html, string project = "alpha")
    {
        var f = Path.Combine(ArtifactStore.AgentFolder(project, agent, _home, _files), name);
        _files.WriteAllText(f, html);
        return f;
    }
    [Fact]
    public void Lists_by_title_newest_first_and_knows_the_owner()
    {
        var old = Make("a1", "art-review.html", "<html><head><title>  Art   review &amp; picks </title></head></html>");
        var fresh = Make("b2", "card_compare.html", "<p>no title</p>");
        _files.WriteAllText(Path.Combine(Path.GetDirectoryName(fresh)!, "notes.txt"), "not an artifact");

        var list = ArtifactStore.List("alpha", _home, _files);
        Assert.Equal(["card compare", "Art review & picks"], list.Select(a => a.Title));
        Assert.Equal(["b2", "a1"], list.Select(a => a.Agent));
        Assert.Equal(("alpha", "a1"), ArtifactStore.Owner(old, _home, _files));
        Assert.Null(ArtifactStore.Owner(Path.Combine(_home, "projects", "alpha", "notes", "x.html"), _home, _files));
        Assert.Null(ArtifactStore.Owner(Path.ChangeExtension(old, ".txt"), _home, _files));
    }

    [Theory]
    [InlineData("<html><head><title>x</title></head><body/></html>", "<html><head><script>")]
    [InlineData("<HTML><HEAD lang=en><title>x</title></HEAD></HTML>", "<HEAD lang=en><script>")]
    [InlineData("<div>bare fragment</div>", "<script>")]
    public void The_bridge_goes_in_the_head_or_first(string html, string startsWith)
    {
        var out_ = ArtifactServer.WithBridge(html, "/reply/t/p/a/f.html");
        Assert.Contains(startsWith, out_);
        Assert.Contains("window.darg", out_);
        Assert.Contains("window.workbench", out_);
        Assert.Contains("'/reply/t/p/a/f.html'", out_);
        Assert.Single(System.Text.RegularExpressions.Regex.Matches(out_, "window.darg"));
    }

    [Fact]
    public void An_image_review_is_an_artifact_titled_from_its_json()
    {
        var titled = Make("a1", "round-3.review.json", "{\"title\": \"  Outfit   round 3 \", \"rows\": []}", "example");
        var bare = Make("a1", "hands_fix.review.json", "not json at all", "example");
        Make("a1", "data.json", "{}", "example");

        Assert.Equal(["Outfit round 3", "hands fix"], ArtifactStore.List("example", _home, _files).Select(a => a.Title).Order().Reverse());
        Assert.Equal(("example", "a1"), ArtifactStore.Owner(titled, _home, _files));
        Assert.Equal(("example", "a1"), ArtifactStore.Owner(bare, _home, _files));
        Assert.Null(ArtifactStore.Owner(Path.Combine(Path.GetDirectoryName(titled)!, "data.json"), _home, _files));
    }

    [Fact]
    public void A_review_page_carries_its_rows_and_nothing_in_them_can_end_the_script()
    {
        var page = ArtifactServer.ReviewPage("{\"rows\": [{\"id\": \"cat\", \"note\": \"</script><script>alert(1)</script>\", \"candidates\": [\"D:/x/a.png\"]}]}", "Fish & <chips>");
        Assert.Contains("<title>Fish &amp; &lt;chips&gt;</title>", page);
        Assert.Contains("D:/x/a.png", page);
        Assert.DoesNotContain("alert(1)</script>", page);
        Assert.Contains(@"</script>", page);
        Assert.Contains("const ERROR = null;", page);

        var broken = ArtifactServer.ReviewPage("{\"rows\": [", "x");
        Assert.Contains("const DATA = null;", broken);
        Assert.Contains("JSON doesn", broken);
        Assert.Contains("has no rows", ArtifactServer.ReviewPage("{\"title\": \"x\"}", "x"));
    }

    [Fact]
    public void Api_arguments_come_from_json_or_plain_text()
    {
        var a = ApiArgs.Parse("{\"ids\":[\"a1\",\"b2\"],\"last\":5,\"name\":\"  \"}", [new("project", "p1"), new("last", "9")]);
        Assert.Equal(["a1", "b2"], a.List("ids"));
        Assert.Equal("5", a.Get("last"));
        Assert.Equal("p1", a.Get("project"));
        Assert.Null(a.Get("name"));
        Assert.Throws<ApiError>(() => a.Need("card"));
        var text = ApiArgs.Parse("a1, b2 c3");
        Assert.Equal("a1, b2 c3", text.Get("text"));
        Assert.Equal(["a1", "b2"], ApiArgs.Parse("{\"ids\":\"a1 b2\"}").List("ids"));
    }

    [Fact]
    public void Agent_ids_come_out_of_any_list() =>
        Assert.Equal(["a1", "b2", "c3"], ArtifactServer.Ids("a1, b2\nc3 a1"));

    [Fact]
    public void The_briefing_is_safe_on_a_command_line()
    {
        var b = ArtifactStore.Briefing(@"C:\Users\x\AppData\Roaming\Darg\home\projects\p\artifacts\a1");
        Assert.Contains("darg.send", b);
        Assert.DoesNotContain(b, c => c is '<' or '>' or '"' or '&' or '|' or '^' or '%');
    }
}
