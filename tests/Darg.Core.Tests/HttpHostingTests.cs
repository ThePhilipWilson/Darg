using Darg.Core.Git.Adapters;
using Darg.Core.Remote.Adapters;
using Darg.Core.Platform.Adapters;
using System.Collections.Specialized;
using System.Net.Http;
using System.Text;
using System.Threading.Channels;
using Darg.Core;

namespace Darg.Core.Tests;

/// <summary>An <see cref="IHttpHosting"/> with no listener: <see cref="Send"/> is a browser's request (WOR-0497).</summary>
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

    /// <summary>Sends a request to the server on <paramref name="prefix"/> and waits for its answer.</summary>
    public async Task<Answer> Send(string prefix, string method, string path, string body = "", string query = "")
    {
        var ctx = new Context(method, new Uri(prefix.TrimEnd('/') + path + (query.Length > 0 ? "?" + query : "")), body);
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
        public Context(string method, Uri url, string body)
        {
            Request = new Req(method, url, body);
            Res.Closed = () => Done.TrySetResult();
        }
    }

    sealed class Req(string method, Uri url, string body) : IHttpRequestIn
    {
        public string HttpMethod => method;
        public Uri? Url => url;
        public NameValueCollection QueryString { get; } = System.Web.HttpUtility.ParseQueryString(url.Query);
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

/// <summary>The cases every <see cref="IHttpHosting"/> keeps, against HttpListener and the fake.</summary>
public abstract class HttpHostingContract
{
    protected abstract IHttpHosting Make();
    /// <summary>The prefix for a port nobody uses yet.</summary>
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

/// <summary>ArtifactServer's routing and file serving with no listener and no disk.</summary>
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
        Assert.Contains("darg", a.Text); // the bridge put into the page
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
}
