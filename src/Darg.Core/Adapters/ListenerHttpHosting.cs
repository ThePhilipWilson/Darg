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
        var l = new HttpListener();
        l.Prefixes.Add(prefix);
        try { l.Start(); }
        catch (HttpListenerException e) { l.Close(); throw new HttpPortInUseException(e.Message, e); }
        return new Host(l);
    }

    sealed class Host(HttpListener l) : IHttpHost
    {
        public bool IsListening => l.IsListening;
        public async Task<IHttpContextIn> GetContextAsync() => new Context(await l.GetContextAsync());
        public void Dispose() { try { l.Stop(); l.Close(); } catch (Exception) { } }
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
