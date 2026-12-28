using System.Net.Security;

namespace Darg.Mobile.Adapters;

public sealed class HttpPhoneNetwork : IPhoneNetwork
{
    public HttpClient Client(TimeSpan timeout, string? pinnedFingerprint = null, Action<string>? mismatch = null) =>
        new(pinnedFingerprint is { Length: > 0 } fp ? PinnedHandler(fp, mismatch) : new HttpClientHandler(), true) { Timeout = timeout };

    public static HttpMessageHandler PinnedHandler(string fingerprint, Action<string>? mismatch = null) => new SocketsHttpHandler
    {
        ConnectTimeout = TimeSpan.FromSeconds(8),
        SslOptions = new SslClientAuthenticationOptions
        {
            RemoteCertificateValidationCallback = (_, cert, _, _) =>
            {
                if (cert is null) return false;
                var seen = PinnedTls.Fingerprint(cert);
                if (string.Equals(seen, fingerprint, StringComparison.OrdinalIgnoreCase)) return true;
                mismatch?.Invoke(seen);
                return false;
            },
        },
    };
}

public sealed class HandlerPhoneNetwork(HttpMessageHandler handler) : IPhoneNetwork
{
    public HttpClient Client(TimeSpan timeout, string? pinnedFingerprint = null, Action<string>? mismatch = null) =>
        new(handler) { Timeout = timeout };
}
