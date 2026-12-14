namespace Darg.Core.Remote;

/// <summary>What an ntfy server answered to a publish or a delete: the HTTP status and the body (WOR-0507).</summary>
public sealed record NtfyResponse(int Status, string Body)
{
    public bool Ok => Status is >= 200 and < 300;
}

/// <summary>The network half of phone notifications (WOR-0507): the three calls <see cref="PushClient"/> makes to an ntfy
/// server, in its own terms, so a test plays a server without a socket. Failures to reach the server are an
/// <see cref="HttpRequestException"/>, an <see cref="IOException"/> or a cancellation, as the real adapter raises them;
/// a refusal (a 4xx or 5xx) is an answer, not an exception, except on <see cref="Stream"/>.</summary>
public interface INtfyTransport
{
    /// <summary>How long a <see cref="Post"/> or <see cref="Delete"/> may take; the stream is never timed out.</summary>
    TimeSpan RequestTimeout { get; set; }

    /// <summary>POSTs a JSON body to <paramref name="url"/>, signed in with <paramref name="token"/> when there is one.</summary>
    Task<NtfyResponse> Post(string url, string json, string? token, CancellationToken stop);

    Task<NtfyResponse> Delete(string url, string? token, CancellationToken stop);

    /// <summary>The lines of the JSON stream at <paramref name="url"/> as they arrive, until it ends or <paramref name="stop"/>.
    /// A server that answers with anything but success is an <see cref="HttpRequestException"/> before the first line.</summary>
    IAsyncEnumerable<string> Stream(string url, string? token, CancellationToken stop);
}
