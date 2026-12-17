namespace Darg.Core.Remote;

public sealed record NtfyResponse(int Status, string Body)
{
    public bool Ok => Status is >= 200 and < 300;
}

public interface INtfyTransport
{
    TimeSpan RequestTimeout { get; set; }

    Task<NtfyResponse> Post(string url, string json, string? token, CancellationToken stop);

    Task<NtfyResponse> Delete(string url, string? token, CancellationToken stop);

    IAsyncEnumerable<string> Stream(string url, string? token, CancellationToken stop);
}
