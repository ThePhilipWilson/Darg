using System.Text.Json.Nodes;
using System.Threading.Channels;
using Darg.Core.Remote;

namespace Darg.Core.Tests;

/// <summary>An <see cref="INtfyTransport"/> that is its own ntfy server, in memory (WOR-0507): shaped as <see cref="FakeNtfy"/>
/// answers over HTTP (POST / publishes, DELETE removes, GET /&lt;topic&gt;/json streams an "open" line then every reply),
/// so a test of what the client does needs no socket. <see cref="INtfyTransportContract"/> holds both to the same behaviour.</summary>
public sealed class FakeNtfyTransport : INtfyTransport, INtfyServer
{
    readonly List<JsonObject> _published = [];
    readonly List<string> _deleted = [];
    readonly Channel<string> _replies = Channel.CreateUnbounded<string>();
    readonly TaskCompletionSource<string> _opened = new(TaskCreationOptions.RunContinuationsAsynchronously);
    int _ids;

    public string Url => "http://ntfy.test";
    public int PublishStatus { get; set; } = 200;
    public TimeSpan RequestTimeout { get; set; } = TimeSpan.FromSeconds(15);
    public Task<string> StreamOpened => _opened.Task;
    /// <summary>When set, every call fails as an unreachable server does.</summary>
    public bool Unreachable { get; set; }
    /// <summary>The token each call carried, in order (null when it carried none).</summary>
    public List<string?> Tokens { get; } = [];

    public JsonObject[] Published() { lock (_published) return [.. _published]; }
    public string[] Deleted() { lock (_deleted) return [.. _deleted]; }

    public string Reply(string message)
    {
        var id = "m" + Interlocked.Increment(ref _ids);
        _replies.Writer.TryWrite(new JsonObject { ["id"] = id, ["event"] = "message", ["message"] = message }.ToJsonString());
        return id;
    }

    void Reach(string? token)
    {
        lock (Tokens) Tokens.Add(token);
        if (Unreachable) throw new HttpRequestException("No connection could be made");
    }

    string PathOf(string url) => new Uri(url).AbsolutePath;

    public Task<NtfyResponse> Post(string url, string json, string? token, CancellationToken stop)
    {
        Reach(token);
        stop.ThrowIfCancellationRequested();
        if (PathOf(url) != "/") return Task.FromResult(new NtfyResponse(404, ""));
        lock (_published) _published.Add((JsonObject)JsonNode.Parse(json)!);
        return Task.FromResult(new NtfyResponse(PublishStatus, PublishStatus == 200 ? "{\"event\":\"message\"}" : "{\"error\":\"refused\"}"));
    }

    public Task<NtfyResponse> Delete(string url, string? token, CancellationToken stop)
    {
        Reach(token);
        stop.ThrowIfCancellationRequested();
        lock (_deleted) _deleted.Add(PathOf(url).TrimStart('/'));
        return Task.FromResult(new NtfyResponse(200, ""));
    }

    public async IAsyncEnumerable<string> Stream(string url, string? token, [System.Runtime.CompilerServices.EnumeratorCancellation] CancellationToken stop)
    {
        Reach(token);
        var uri = new Uri(url);
        if (!uri.AbsolutePath.EndsWith("/json", StringComparison.Ordinal)) throw new HttpRequestException("Response status code does not indicate success: 404 (Not Found).");
        yield return "{\"id\":\"open1\",\"event\":\"open\"}";
        _opened.TrySetResult(uri.PathAndQuery);
        while (await _replies.Reader.WaitToReadAsync(stop))
            while (_replies.Reader.TryRead(out var line)) yield return line;
    }

}
