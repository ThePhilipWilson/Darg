using System.Net.Http.Headers;
using System.Runtime.CompilerServices;
using System.Text;

namespace Darg.Core.Remote.Adapters;

/// <summary>The one real <see cref="INtfyTransport"/> (WOR-0507): <see cref="HttpClient"/> against an ntfy server. One client
/// for the whole process, as an HttpClient is meant to be (it is never disposed); a call's time limit is a cancellation, since
/// a shared client's own timeout can't differ per caller.</summary>
public sealed class HttpNtfyTransport : INtfyTransport
{
    static readonly HttpClient Http = new() { Timeout = Timeout.InfiniteTimeSpan };

    public TimeSpan RequestTimeout { get; set; } = TimeSpan.FromSeconds(15);

    static HttpRequestMessage Request(HttpMethod method, string url, string? token, HttpContent? body = null)
    {
        var r = new HttpRequestMessage(method, url) { Content = body };
        if (token is { Length: > 0 } t) r.Headers.Authorization = new AuthenticationHeaderValue("Bearer", t);
        return r;
    }

    public async Task<NtfyResponse> Post(string url, string json, string? token, CancellationToken stop)
    {
        using var limit = CancellationTokenSource.CreateLinkedTokenSource(stop);
        limit.CancelAfter(RequestTimeout);
        using var r = Request(HttpMethod.Post, url, token, new StringContent(json, Encoding.UTF8, "application/json"));
        using var res = await Http.SendAsync(r, limit.Token);
        return new NtfyResponse((int)res.StatusCode, await res.Content.ReadAsStringAsync(limit.Token));
    }

    public async Task<NtfyResponse> Delete(string url, string? token, CancellationToken stop)
    {
        using var limit = CancellationTokenSource.CreateLinkedTokenSource(stop);
        limit.CancelAfter(RequestTimeout);
        using var r = Request(HttpMethod.Delete, url, token);
        using var res = await Http.SendAsync(r, limit.Token);
        return new NtfyResponse((int)res.StatusCode, "");
    }

    public async IAsyncEnumerable<string> Stream(string url, string? token, [EnumeratorCancellation] CancellationToken stop)
    {
        using var r = Request(HttpMethod.Get, url, token);
        using var res = await Http.SendAsync(r, HttpCompletionOption.ResponseHeadersRead, stop);
        res.EnsureSuccessStatusCode();
        using var reader = new StreamReader(await res.Content.ReadAsStreamAsync(stop));
        while (await reader.ReadLineAsync(stop) is { } line) yield return line;
    }
}
