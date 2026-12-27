using System.Net;
using Darg.Core.Projects;
using Darg.Core.Projects.Adapters;

namespace Darg.Core.Tests;

public interface IToolServer : IDisposable
{
    string Url { get; }
    void Route(string path, int status, string body);
    IReadOnlyList<(string Method, string Path, string Body)> Requests();
}

public abstract class ToolNetworkContract
{
    protected abstract (IToolNetwork Net, IToolServer Server) Make();

    [Fact]
    public async Task A_get_returns_the_status_and_body_even_for_a_refusal()
    {
        var (net, server) = Make();
        using var _ = server;
        server.Route("/ok", 200, "{\"a\":1}");
        server.Route("/nope", 404, "missing");
        var ok = await net.Get(server.Url + "/ok");
        Assert.True(ok.Ok);
        Assert.Equal("{\"a\":1}", ok.Body);
        var no = await net.Get(server.Url + "/nope");
        Assert.False(no.Ok);
        Assert.Equal(404, no.Status);
    }

    [Fact]
    public async Task A_post_sends_the_json_it_was_given_and_returns_the_answer()
    {
        var (net, server) = Make();
        using var _ = server;
        server.Route("/gen", 200, "{\"response\":\"hi\"}");
        var r = await net.PostJson(server.Url + "/gen", "{\"prompt\":\"x\"}");
        Assert.Equal("{\"response\":\"hi\"}", r.Body);
        var seen = Assert.Single(server.Requests());
        Assert.Equal(("POST", "/gen", "{\"prompt\":\"x\"}"), seen);
    }

    [Fact]
    public async Task Bytes_come_back_whole_and_a_refusal_throws()
    {
        var (net, server) = Make();
        using var _ = server;
        server.Route("/img", 200, "PNGDATA");
        Assert.Equal("PNGDATA", System.Text.Encoding.UTF8.GetString(await net.GetBytes(server.Url + "/img")));
        server.Route("/bad", 500, "x");
        await Assert.ThrowsAnyAsync<HttpRequestException>(() => net.GetBytes(server.Url + "/bad"));
    }

    [Fact]
    public async Task Nothing_listening_is_an_exception_not_a_reply()
    {
        var (net, server) = Make();
        server.Dispose();
        await Assert.ThrowsAnyAsync<Exception>(() => net.Get(server.Url + "/x"));
    }
}

public sealed class HttpToolNetworkContract : ToolNetworkContract
{
    protected override (IToolNetwork, IToolServer) Make() => (HttpToolNetwork.Instance, new ListenerToolServer());

    sealed class ListenerToolServer : IToolServer
    {
        readonly HttpListener _listener = new();
        readonly Dictionary<string, (int Status, string Body)> _routes = [];
        readonly List<(string, string, string)> _seen = [];
        readonly object _gate = new();

        public string Url { get; }

        public ListenerToolServer()
        {
            using var probe = new System.Net.Sockets.TcpListener(IPAddress.Loopback, 0);
            probe.Start();
            var port = ((IPEndPoint)probe.LocalEndpoint).Port;
            probe.Stop();
            Url = $"http://127.0.0.1:{port}";
            _listener.Prefixes.Add(Url + "/");
            _listener.Start();
            _ = Task.Run(Serve);
        }

        async Task Serve()
        {
            while (_listener.IsListening)
            {
                HttpListenerContext c;
                try { c = await _listener.GetContextAsync(); } catch (Exception) { return; }
                var body = new StreamReader(c.Request.InputStream).ReadToEnd();
                (int Status, string Body) route;
                lock (_gate)
                {
                    _seen.Add((c.Request.HttpMethod, c.Request.Url!.AbsolutePath, body));
                    route = _routes.GetValueOrDefault(c.Request.Url.AbsolutePath, (404, ""));
                }
                c.Response.StatusCode = route.Status;
                var bytes = System.Text.Encoding.UTF8.GetBytes(route.Body);
                await c.Response.OutputStream.WriteAsync(bytes);
                c.Response.Close();
            }
        }

        public void Route(string path, int status, string body) { lock (_gate) _routes[path] = (status, body); }

        public IReadOnlyList<(string Method, string Path, string Body)> Requests() { lock (_gate) return [.. _seen]; }

        public void Dispose() { try { _listener.Close(); } catch (ObjectDisposedException) { } }
    }
}

public sealed class FakeToolNetworkContract : ToolNetworkContract
{
    protected override (IToolNetwork, IToolServer) Make() { var s = new FakeServer(); return (s.Net, s); }

    sealed class FakeServer : IToolServer
    {
        public FakeToolNetwork Net { get; } = new();
        bool _down;
        readonly List<(string, string, string)> _seen = [];
        public string Url => "http://fake";
        public void Route(string path, int status, string body) => Net.Answer(Url + path, status, body);
        public IReadOnlyList<(string Method, string Path, string Body)> Requests() => Net.Seen.Select(s => (s.Method, new Uri(s.Url).AbsolutePath, s.Body)).ToList();
        public void Dispose() { if (_down) return; _down = true; }
    }
}