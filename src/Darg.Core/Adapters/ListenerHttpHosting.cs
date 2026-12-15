using System.Collections.Specialized;
using System.Net;

namespace Darg.Core.Remote.Adapters;

/// <summary>The real <see cref="IHttpHosting"/>: an HttpListener.</summary>
public sealed class ListenerHttpHosting : IHttpHosting
{
    /// <summary>The one the app uses.</summary>
    public static readonly ListenerHttpHosting Real = new();

    public IHttpHost Start(string prefix)
    {
        HttpListener? l = new();
        try
        {
            l.Prefixes.Add(prefix);
            try { l.Start(); }
            catch (HttpListenerException e) { throw new HttpPortInUseException(e.Message, e); }
            var host = new Host(l);
            l = null; // the host owns it now
            return host;
        }
        finally { (l as IDisposable)?.Dispose(); }
    }

    sealed class Host(HttpListener listener) : IHttpHost
    {
        public bool IsListening => listener.IsListening;
        public async Task<IHttpContextIn> GetContextAsync() => new Context(await listener.GetContextAsync());
#pragma warning disable IDISP007 // the listener is handed to its host, which is the one that closes it
        public void Dispose() { try { listener.Stop(); } catch (Exception swallowed) when (swallowed is System.IO.IOException or System.ObjectDisposedException or System.InvalidOperationException or System.Net.Sockets.SocketException or System.Net.HttpListenerException or System.OperationCanceledException or System.Security.Authentication.AuthenticationException or System.TimeoutException) { } ((IDisposable)listener).Dispose(); }
#pragma warning restore IDISP007
    }

    sealed class Context(HttpListenerContext c) : IHttpContextIn
    {
        public IHttpRequestIn Request { get; } = new In(c.Request);
        public IHttpResponseOut Response { get; } = new Out(c.Response);
    }

    sealed class In(HttpListenerRequest r) : IHttpRequestIn
    {
        public string HttpMethod => r.HttpMethod;
        public Uri? Url => r.Url;
        public NameValueCollection QueryString => r.QueryString;
        public bool HasEntityBody => r.HasEntityBody;
        public Stream InputStream => r.InputStream;
    }

    sealed class Out(HttpListenerResponse r) : IHttpResponseOut
    {
        public int StatusCode { get => r.StatusCode; set => r.StatusCode = value; }
        public string? ContentType { get => r.ContentType; set => r.ContentType = value; }
        public long ContentLength64 { get => r.ContentLength64; set => r.ContentLength64 = value; }
        public NameValueCollection Headers => r.Headers;
        public Stream OutputStream => r.OutputStream;
        public void Close() => r.Close();
    }
}
