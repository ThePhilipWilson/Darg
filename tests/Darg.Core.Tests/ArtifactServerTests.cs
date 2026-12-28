#pragma warning disable RS0030, SEAM001 // contract test of ArtifactServer on a real socket, serving real files from a real folder, which are the thing under test
using Darg.Core.Platform.Adapters;
using System.Net;
using System.Text;
using Darg.Core;

namespace Darg.Core.Tests;

public sealed class ArtifactServerTests : IDisposable
{
    readonly string _home = Directory.CreateTempSubdirectory("wb-art-").FullName;
    static readonly HttpClient Http = new();

    string Make(string agent, string name, string html, string project = "alpha")
    {
        var f = Path.Combine(ArtifactStore.AgentFolder(project, agent, _home, DiskFileStore.Instance), name);
        File.WriteAllText(f, html);
        return f;
    }

    [Fact]
    public async Task Serves_pages_with_the_bridge_and_takes_replies_only_with_the_token()
    {
        Make("a1", "review.html", "<html><head><title>Review</title></head><body>hi</body></html>");
        var img = Path.Combine(_home, "pic.png");
        File.WriteAllBytes(img, [0x89, 0x50, 0x4e, 0x47]);
        File.WriteAllText(Path.Combine(_home, "secret.txt"), "no");
        using var server = ArtifactServer.Start(_home, DiskFileStore.Instance, FreePort());
        var replies = new List<ArtifactReply>();
        server.Reply += replies.Add;

        var artifact = ArtifactStore.List("alpha", _home, DiskFileStore.Instance).Single();
        var page = await Http.GetStringAsync(server.Url(artifact));
        Assert.Contains("hi", page);
        var path = System.Text.RegularExpressions.Regex.Match(page, @"fetch\('([^']+)'").Groups[1].Value;
        Assert.StartsWith("/reply/", path);

        var ok = await Http.PostAsync(server.Root.TrimEnd('/') + path, new StringContent("{\"pick\":3}", Encoding.UTF8, "text/plain"));
        Assert.Equal(HttpStatusCode.NoContent, ok.StatusCode);
        Assert.Equal(new ArtifactReply("alpha", "a1", "review.html", "{\"pick\":3}"), Assert.Single(replies));

        var forged = await Http.PostAsync($"{server.Root}reply/{new string('0', 32)}/alpha/a1/review.html", new StringContent("x"));
        Assert.Equal(HttpStatusCode.Forbidden, forged.StatusCode);
        Assert.Single(replies);

        Assert.Equal(4, (await Http.GetByteArrayAsync($"{server.Root}file/{img.Replace('\\', '/')}")).Length);
        Assert.Equal(HttpStatusCode.NotFound, (await Http.GetAsync($"{server.Root}file/{Path.Combine(_home, "secret.txt").Replace('\\', '/')}")).StatusCode);
        foreach (var sneaky in new[] { "..%2F..%2F..%2F..%2Fsecret.txt", "..%5C..%5C..%5C..%5Csecret.txt", "%2E%2E/%2E%2E/%2E%2E/%2E%2E/secret.txt" })
            Assert.False((await Http.GetAsync($"{server.Root}a/alpha/a1/{sneaky}")).IsSuccessStatusCode, sneaky);
    }

    [Fact]
    public async Task A_review_is_served_as_the_picker_with_the_bridge_and_its_picks_come_back()
    {
        Make("a1", "round.review.json", "{\"title\": \"Round\", \"folder\": \"D:/run\", \"rows\": [{\"id\": \"cat\", \"candidates\": [\"cat/seed1.png\"]}]}", "example");
        using var server = ArtifactServer.Start(_home, DiskFileStore.Instance, FreePort());
        var replies = new List<ArtifactReply>();
        server.Reply += replies.Add;

        var page = await Http.GetStringAsync(server.Url(ArtifactStore.List("example", _home, DiskFileStore.Instance).Single()));
        Assert.Contains("Send picks", page);
        Assert.Contains("cat/seed1.png", page);
        var path = System.Text.RegularExpressions.Regex.Match(page, @"fetch\('([^']+)'").Groups[1].Value;
        Assert.EndsWith("/example/a1/round.review.json", path);

        await Http.PostAsync(server.Root.TrimEnd('/') + path, new StringContent("cat: seed1.png"));
        Assert.Equal(new ArtifactReply("example", "a1", "round.review.json", "cat: seed1.png"), Assert.Single(replies));
    }

    [Fact]
    public async Task Lists_and_closes_agents_only_with_the_token()
    {
        using var server = ArtifactServer.Start(_home, DiskFileStore.Instance, FreePort());
        var token = File.ReadAllText(Path.Combine(_home, "artifact-token")).Trim();
        List<string>? closed = null;
        server.ListAgents = () => Task.FromResult("[{\"id\":\"a1\"}]");
        server.CloseAgents = ids => { closed = [.. ids]; return Task.FromResult($"Closed {ids.Count}"); };

        Assert.Equal("[{\"id\":\"a1\"}]", await Http.GetStringAsync($"{server.Root}agents/{token}"));
        var r = await Http.PostAsync($"{server.Root}agents/{token}/close", new StringContent("[\"a1\", \"b2\"]"));
        Assert.Equal("Closed 2", await r.Content.ReadAsStringAsync());
        Assert.Equal(["a1", "b2"], closed);

        var bad = new string('0', 32);
        Assert.Equal(HttpStatusCode.Forbidden, (await Http.GetAsync($"{server.Root}agents/{bad}")).StatusCode);
        closed = null;
        Assert.Equal(HttpStatusCode.Forbidden, (await Http.PostAsync($"{server.Root}agents/{bad}/close", new StringContent("a1"))).StatusCode);
        Assert.Null(closed);
        Assert.Equal(HttpStatusCode.NotFound, (await Http.GetAsync($"{server.Root}agents/{token}/close")).StatusCode);
    }

    [Fact]
    public async Task The_api_lists_and_runs_commands_only_with_the_token()
    {
        using var server = ArtifactServer.Start(_home, DiskFileStore.Instance, FreePort());
        var token = File.ReadAllText(Path.Combine(_home, "artifact-token")).Trim();
        ApiArgs? got = null;
        server.Api.Add("show", "bring something up: {project, card?}", a => { got = a; return $"{a.Need("project")} on screen"; });
        server.Api.Add("projects", "the projects", _ => "[{\"id\":\"p1\"}]");

        var help = await Http.GetStringAsync($"{server.Root}api/{token}");
        Assert.Contains("show: bring something up", help);
        Assert.Contains("projects: the projects", help);

        var r = await Http.PostAsync($"{server.Root}api/{token}/show", new StringContent("{\"project\":\"p1\",\"card\":\"WOR-1\"}"));
        Assert.Equal("p1 on screen", await r.Content.ReadAsStringAsync());
        Assert.Equal("WOR-1", got!.Get("card"));
        Assert.Equal("p2 on screen", await Http.GetStringAsync($"{server.Root}api/{token}/show?project=p2"));
        Assert.Equal("application/json", (await Http.GetAsync($"{server.Root}api/{token}/projects")).Content.Headers.ContentType?.MediaType);

        var missing = await Http.PostAsync($"{server.Root}api/{token}/show", new StringContent("{}"));
        Assert.Equal(HttpStatusCode.BadRequest, missing.StatusCode);
        Assert.Contains("project", await missing.Content.ReadAsStringAsync());
        var unknown = await Http.GetAsync($"{server.Root}api/{token}/fly");
        Assert.Equal(HttpStatusCode.NotFound, unknown.StatusCode);
        Assert.Contains("show:", await unknown.Content.ReadAsStringAsync());

        var bad = new string('0', 32);
        got = null;
        Assert.Equal(HttpStatusCode.Forbidden, (await Http.GetAsync($"{server.Root}api/{bad}")).StatusCode);
        Assert.Equal(HttpStatusCode.Forbidden, (await Http.PostAsync($"{server.Root}api/{bad}/show", new StringContent("{\"project\":\"p1\"}"))).StatusCode);
        Assert.Null(got);
    }

    [Fact]
    public void The_token_is_kept_across_restarts()
    {
        using (ArtifactServer.Start(_home, DiskFileStore.Instance, FreePort())) { }
        var first = File.ReadAllText(Path.Combine(_home, "artifact-token"));
        using (ArtifactServer.Start(_home, DiskFileStore.Instance, FreePort())) { }
        Assert.Equal(first, File.ReadAllText(Path.Combine(_home, "artifact-token")));
        Assert.Equal(32, first.Length);
    }

    static int FreePort()
    {
        var l = new System.Net.Sockets.TcpListener(IPAddress.Loopback, 0);
        l.Start();
        var p = ((IPEndPoint)l.LocalEndpoint).Port;
        l.Stop();
        return p;
    }

    public void Dispose() { try { Directory.Delete(_home, true); } catch (IOException) { } }
}
