using Darg.Core.Git.Adapters;
using Darg.Core.Remote.Adapters;
using Darg.Core.Platform.Adapters;
using System.Collections.Specialized;
using System.Net.Http;
using System.Text;
using System.Threading.Channels;
using Darg.Core;

namespace Darg.Core.Tests;

public sealed class FakeHttpHosting : IHttpHosting
{
    readonly Dictionary<string, Host> _hosts = [];

    public IHttpHost Start(string prefix)
    {
        lock (_hosts)
        {
            if (_hosts.ContainsKey(prefix)) throw new HttpPortInUseException("in use", new InvalidOperationException());
            return _hosts[prefix] = new Host(this, prefix);
        }
    }

    public sealed class Answer
    {
        public int Status { get; internal set; } = 200;
        public string? ContentType { get; internal set; }
        public NameValueCollection Headers { get; } = [];
        public byte[] Body { get; internal set; } = [];
        public string Text => Encoding.UTF8.GetString(Body);
    }

    public async Task<Answer> Send(string prefix, string method, string path, string body = "", string query = "", NameValueCollection? headers = null)
    {
        var ctx = new Context(method, new Uri(prefix.TrimEnd('/') + path + (query.Length > 0 ? "?" + query : "")), body, headers);
        _hosts[prefix].Incoming.Writer.TryWrite(ctx);
        await ctx.Done.Task.WaitAsync(TimeSpan.FromSeconds(30));
        return new Answer { Status = ctx.Res.StatusCode, ContentType = ctx.Res.ContentType, Body = ctx.Res.Output.ToArray() }.With(ctx.Res.Headers);
    }

    sealed class Host(FakeHttpHosting owner, string prefix) : IHttpHost
    {
        public readonly Channel<Context> Incoming = Channel.CreateUnbounded<Context>();
        public bool IsListening { get; private set; } = true;
        public async Task<IHttpContextIn> GetContextAsync() => await Incoming.Reader.ReadAsync();
        public void Dispose() { IsListening = false; lock (owner._hosts) owner._hosts.Remove(prefix); Incoming.Writer.TryComplete(); }
    }

    sealed class Context : IHttpContextIn
    {
        public readonly Res Res = new();
        public readonly TaskCompletionSource Done = new(TaskCreationOptions.RunContinuationsAsynchronously);
        public IHttpRequestIn Request { get; }
        public IHttpResponseOut Response => Res;
        public Context(string method, Uri url, string body, NameValueCollection? headers)
        {
            Request = new Req(method, url, body, headers);
            Res.Closed = () => Done.TrySetResult();
        }
    }

    sealed class Req(string method, Uri url, string body, NameValueCollection? headers) : IHttpRequestIn
    {
        public string HttpMethod => method;
        public Uri? Url => url;
        public NameValueCollection QueryString { get; } = System.Web.HttpUtility.ParseQueryString(url.Query);
        public NameValueCollection Headers { get; } = headers ?? [];
        public bool HasEntityBody => body.Length > 0;
        public Stream InputStream { get; } = new MemoryStream(Encoding.UTF8.GetBytes(body));
    }

    sealed class Res : IHttpResponseOut
    {
        public int StatusCode { get; set; } = 200;
        public string? ContentType { get; set; }
        public long ContentLength64 { get; set; }
        public NameValueCollection Headers { get; } = [];
        public MemoryStream Output { get; } = new();
        public Stream OutputStream => Output;
        public Action? Closed;
        public void Close() => Closed?.Invoke();
    }
}

static class AnswerExt
{
    public static FakeHttpHosting.Answer With(this FakeHttpHosting.Answer a, NameValueCollection headers)
    {
        foreach (string k in headers) a.Headers[k] = headers[k];
        return a;
    }
}

public abstract class HttpHostingContract
{
    protected abstract IHttpHosting Make();
    protected static string FreePrefix()
    {
        var l = new System.Net.Sockets.TcpListener(System.Net.IPAddress.Loopback, 0);
        l.Start();
        var port = ((System.Net.IPEndPoint)l.LocalEndpoint).Port;
        l.Stop();
        return $"http://localhost:{port}/";
    }
    protected abstract Task<(int Status, string Body)> Request(IHttpHosting hosting, string prefix, string path);

    [Fact]
    public async Task A_request_reaches_the_host_and_the_answer_written_comes_back()
    {
        var hosting = Make();
        var prefix = FreePrefix();
        using var host = hosting.Start(prefix);
        Assert.True(host.IsListening);
        var asked = Request(hosting, prefix, "/x/y");
        var ctx = await host.GetContextAsync().WaitAsync(TimeSpan.FromSeconds(30));
        Assert.Equal("GET", ctx.Request.HttpMethod);
        Assert.Equal("/x/y", ctx.Request.Url!.AbsolutePath);
        ctx.Response.StatusCode = 201;
        var body = Encoding.UTF8.GetBytes("hi");
        ctx.Response.ContentType = "text/plain";
        ctx.Response.ContentLength64 = body.Length;
        await ctx.Response.OutputStream.WriteAsync(body);
        ctx.Response.Close();
        Assert.Equal((201, "hi"), await asked.WaitAsync(TimeSpan.FromSeconds(30)));
    }

    [Fact]
    public void A_prefix_that_is_taken_is_a_port_in_use_exception()
    {
        var hosting = Make();
        var prefix = FreePrefix();
        using var first = hosting.Start(prefix);
        Assert.Throws<HttpPortInUseException>(() => hosting.Start(prefix));
    }
}

public sealed class ListenerHttpHostingContract : HttpHostingContract
{
    protected override IHttpHosting Make() => new ListenerHttpHosting();
    protected override async Task<(int, string)> Request(IHttpHosting hosting, string prefix, string path)
    {
        using var http = new HttpClient();
        using var r = await http.GetAsync(prefix.TrimEnd('/') + path);
        return ((int)r.StatusCode, await r.Content.ReadAsStringAsync());
    }
}

public sealed class FakeHttpHostingContract : HttpHostingContract
{
    protected override IHttpHosting Make() => new FakeHttpHosting();
    protected override async Task<(int, string)> Request(IHttpHosting hosting, string prefix, string path)
    {
        var a = await ((FakeHttpHosting)hosting).Send(prefix, "GET", path);
        return (a.Status, a.Text);
    }
}

public sealed class ArtifactServerSeamTests
{
    const string Instance = "C:\\inst";

    static (ArtifactServer Server, FakeHttpHosting Net, MemoryFileStore Files, string Root) Start()
    {
        var net = new FakeHttpHosting();
        var files = new MemoryFileStore();
        files.CreateDirectory(Instance);
        var server = ArtifactServer.Start(Instance, files, 47999, hosting: net);
        return (server, net, files, server.Root);
    }

    [Fact]
    public async Task An_agents_page_is_served_from_the_stores_files_with_the_send_bridge()
    {
        var (server, net, files, root) = Start();
        using var _ = server;
        var folder = Path.Combine(ArtifactStore.Folder("proj", Instance), "agent1");
        files.CreateDirectory(folder);
        files.WriteAllText(Path.Combine(folder, "page.html"), "<html><body>hello</body></html>");
        var a = await net.Send(root, "GET", "/a/proj/agent1/page.html");
        Assert.Equal(200, a.Status);
        Assert.Contains("hello", a.Text);
        Assert.Contains("darg", a.Text);
        Assert.Equal("no-store", a.Headers["Cache-Control"]);
    }

    [Fact]
    public async Task A_path_outside_the_agents_folder_and_a_missing_page_are_404()
    {
        var (server, net, files, root) = Start();
        using var _ = server;
        files.CreateDirectory(ArtifactStore.Folder("proj", Instance));
        Assert.Equal(404, (await net.Send(root, "GET", "/a/proj/agent1/missing.html")).Status);
        Assert.Equal(404, (await net.Send(root, "GET", "/a/proj/agent1/..%2F..%2Fsecret.html")).Status);
        Assert.Equal(404, (await net.Send(root, "GET", "/nothing/here")).Status);
    }

    [Fact]
    public async Task A_call_with_a_wrong_token_is_403_and_one_with_the_instances_token_runs_the_command()
    {
        var (server, net, _, root) = Start();
        using var _ = server;
        server.Api.Add("ping", "answers pong", _ => "pong");
        Assert.Equal(403, (await net.Send(root, "POST", "/api/not-the-token/ping")).Status);
        var ok = await net.Send(root, "POST", $"/api/{server.ApiUrl.Split('/').Last()}/ping");
        Assert.Equal(200, ok.Status);
        Assert.Contains("pong", ok.Text);
    }

    [Fact]
    public void The_token_is_kept_in_the_stores_files_and_a_second_start_reads_it_back()
    {
        var (server, _, files, _) = Start();
        var url = server.ApiUrl;
        server.Dispose();
        Assert.True(files.Exists(Path.Combine(Instance, "artifact-token")));
        using var again = ArtifactServer.Start(Instance, files, 47999, hosting: new FakeHttpHosting());
        Assert.Equal(url.Split('/').Last(), again.ApiUrl.Split('/').Last());
    }

    [Fact]
    public void A_taken_port_falls_back_to_a_free_one()
    {
        var net = new FakeHttpHosting();
        var files = new MemoryFileStore();
        files.CreateDirectory(Instance);
        using var held = net.Start("http://localhost:47998/");
        using var server = ArtifactServer.Start(Instance, files, 47998, new FakeRemoteListening(), net);
        Assert.NotEqual(47998, server.Port);
    }

    static async Task<System.Text.Json.Nodes.JsonNode?> Rpc(FakeHttpHosting net, string root, string path, string json, NameValueCollection? headers = null)
    {
        var a = await net.Send(root, "POST", path, json, headers: headers);
        return a.Text.Length == 0 ? null : System.Text.Json.Nodes.JsonNode.Parse(a.Text);
    }

    [Fact]
    public async Task The_mcp_endpoint_lists_one_darg_tool_whose_description_is_the_api_usage()
    {
        var (server, net, _, root) = Start();
        using var _ = server;
        server.Api.Add("ping", "answers pong", _ => "pong");
        var path = new Uri(server.McpUrl).AbsolutePath;
        var init = await Rpc(net, root, path, """{"jsonrpc":"2.0","id":1,"method":"initialize","params":{"protocolVersion":"2025-06-18"}}""");
        Assert.Equal("2025-06-18", (string?)init!["result"]!["protocolVersion"]);
        Assert.Null(await Rpc(net, root, path, """{"jsonrpc":"2.0","method":"notifications/initialized"}"""));
        var list = await Rpc(net, root, path, """{"jsonrpc":"2.0","id":2,"method":"tools/list"}""");
        var tools = list!["result"]!["tools"]!.AsArray();
        var tool = Assert.Single(tools)!;
        Assert.Equal("darg", (string?)tool["name"]);
        Assert.Contains("ping: answers pong", (string?)tool["description"]);
        Assert.Equal("command", (string?)tool["inputSchema"]!["required"]![0]);
    }

    [Fact]
    public async Task The_mcp_tool_runs_a_command_and_an_api_error_is_a_tool_error_with_its_message()
    {
        var (server, net, _, root) = Start();
        using var _ = server;
        server.Api.Add("echo", "echoes args.say", a => "said " + a.Need("say"));
        var path = new Uri(server.McpUrl).AbsolutePath;
        var ok = await Rpc(net, root, path, """{"jsonrpc":"2.0","id":3,"method":"tools/call","params":{"name":"darg","arguments":{"command":"echo","args":{"say":"hi"}}}}""");
        Assert.False((bool)ok!["result"]!["isError"]!);
        Assert.Equal("said hi", (string?)ok["result"]!["content"]![0]!["text"]);
        var bad = await Rpc(net, root, path, """{"jsonrpc":"2.0","id":4,"method":"tools/call","params":{"name":"darg","arguments":{"command":"echo","args":{}}}}""");
        Assert.True((bool)bad!["result"]!["isError"]!);
        Assert.Equal("Missing \"say\".", (string?)bad["result"]!["content"]![0]!["text"]);
        var unknown = await Rpc(net, root, path, """{"jsonrpc":"2.0","id":5,"method":"tools/call","params":{"name":"darg","arguments":{"command":"nope"}}}""");
        Assert.True((bool)unknown!["result"]!["isError"]!);
        Assert.Contains("echo:", (string?)unknown["result"]!["content"]![0]!["text"]);
    }

    [Fact]
    public async Task The_mcp_endpoint_wants_the_token_in_the_path_or_as_a_bearer_and_only_posts()
    {
        var (server, net, _, root) = Start();
        using var _ = server;
        const string list = """{"jsonrpc":"2.0","id":1,"method":"tools/list"}""";
        Assert.Equal(401, (await net.Send(root, "POST", "/mcp/not-the-token", list)).Status);
        Assert.Equal(401, (await net.Send(root, "POST", "/mcp", list)).Status);
        var token = server.McpUrl.Split('/').Last();
        Assert.Equal(200, (await net.Send(root, "POST", "/mcp", list, headers: new NameValueCollection { ["Authorization"] = "Bearer " + token })).Status);
        Assert.Equal(405, (await net.Send(root, "GET", "/mcp/" + token)).Status);
    }
}