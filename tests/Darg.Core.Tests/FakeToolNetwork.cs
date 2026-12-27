using Darg.Core.Projects;

namespace Darg.Core.Tests;

public sealed class FakeToolNetwork : IToolNetwork
{
    readonly Dictionary<string, ToolReply> _routes = new(StringComparer.Ordinal);
    public List<(string Method, string Url, string Body)> Seen { get; } = [];

    public FakeToolNetwork Answer(string url, int status, string body) { _routes[url] = new ToolReply(status, body); return this; }

    ToolReply Reply(string method, string url, string body)
    {
        Seen.Add((method, url, body));
        return _routes.TryGetValue(url, out var r) ? r : throw new HttpRequestException("connection refused");
    }

    public Task<ToolReply> Get(string url) => Task.FromResult(Reply("GET", url, ""));

    public Task<byte[]> GetBytes(string url)
    {
        var r = Reply("GET", url, "");
        return r.Ok ? Task.FromResult(System.Text.Encoding.UTF8.GetBytes(r.Body)) : throw new HttpRequestException($"HTTP {r.Status}");
    }

    public Task<ToolReply> PostJson(string url, string json) => Task.FromResult(Reply("POST", url, json));
}