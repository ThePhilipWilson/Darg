using Darg.Core.Remote;
using Darg.Core.Remote.Adapters;

namespace Darg.Core.Tests;

/// <summary>What <see cref="INtfyTransport"/> promises, run on the real adapter against <see cref="FakeNtfy"/>'s socket and on
/// <see cref="FakeNtfyTransport"/> (WOR-0507), so the fake the client's tests use answers as the real one does.</summary>
public abstract class INtfyTransportContract : IDisposable
{
    readonly List<IDisposable> _own = [];
    protected abstract (INtfyTransport Net, INtfyServer Server) Make();

    (INtfyTransport Net, INtfyServer Server) Rig()
    {
        var (net, server) = Make();
        if (server is IDisposable d) _own.Add(d);
        return (net, server);
    }

    public void Dispose() { foreach (var d in _own) d.Dispose(); }

    static readonly TimeSpan Room = TimeSpan.FromSeconds(60);

    [Fact]
    public async Task A_publish_arrives_as_the_json_it_was_given_and_is_ok()
    {
        var (net, server) = Rig();
        var res = await net.Post(server.Url + "/", "{\"topic\":\"t\",\"message\":\"hi\"}", "tok", CancellationToken.None);
        Assert.True(res.Ok);
        Assert.Equal("hi", (string?)Assert.Single(server.Published())["message"]);
    }

    [Fact]
    public async Task A_refused_publish_is_an_answer_with_its_status_and_body_not_an_exception()
    {
        var (net, server) = Rig();
        server.PublishStatus = 400;
        var res = await net.Post(server.Url + "/", "{\"topic\":\"t\"}", null, CancellationToken.None);
        Assert.False(res.Ok);
        Assert.Equal(400, res.Status);
        Assert.Contains("refused", res.Body);
    }

    [Fact]
    public async Task A_delete_names_the_topic_and_the_sequence_id()
    {
        var (net, server) = Rig();
        await net.Delete(server.Url + "/darg-t/proj-c-1", null, CancellationToken.None);
        Assert.Equal(["darg-t/proj-c-1"], server.Deleted());
    }

    [Fact]
    public async Task The_stream_opens_then_gives_each_reply_a_line_and_ends_when_cancelled()
    {
        var (net, server) = Rig();
        using var stop = new CancellationTokenSource(Room);
        var lines = new List<string>();
        var got = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var reading = Task.Run(async () =>
        {
            await foreach (var l in net.Stream(server.Url + "/darg-t-reply/json?since=x", null, stop.Token))
            {
                lines.Add(l);
                if (lines.Count == 2) got.TrySetResult();
            }
        });
        Assert.StartsWith("/darg-t-reply/json?since=x", await server.StreamOpened.WaitAsync(Room));
        server.Reply("darg k 0");
        await got.Task.WaitAsync(Room);
        Assert.Contains("\"open\"", lines[0]);
        Assert.Contains("darg k 0", lines[1]);
        stop.Cancel();
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => reading);
    }

    [Fact]
    public async Task A_stream_the_server_refuses_is_an_http_request_exception_before_any_line()
    {
        var (net, server) = Rig();
        await Assert.ThrowsAsync<HttpRequestException>(async () =>
        {
            await foreach (var _ in net.Stream(server.Url + "/nowhere", null, CancellationToken.None)) { }
        });
    }
}

public class HttpNtfyTransportTests : INtfyTransportContract
{
    protected override (INtfyTransport Net, INtfyServer Server) Make() => (new HttpNtfyTransport(), new FakeNtfy());
}

public class FakeNtfyTransportTests : INtfyTransportContract
{
    protected override (INtfyTransport Net, INtfyServer Server) Make() { var f = new FakeNtfyTransport(); return (f, f); }
}
