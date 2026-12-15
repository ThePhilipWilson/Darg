using System.Collections.Specialized;

namespace Darg.Core.Remote;

/// <summary>A request the artifact server was sent: just what it reads of it (WOR-0497).</summary>
public interface IHttpRequestIn
{
    string HttpMethod { get; }
    Uri? Url { get; }
    NameValueCollection QueryString { get; }
    bool HasEntityBody { get; }
    Stream InputStream { get; }
}

/// <summary>The answer it writes.</summary>
public interface IHttpResponseOut
{
    int StatusCode { get; set; }
    string? ContentType { get; set; }
    long ContentLength64 { get; set; }
    NameValueCollection Headers { get; }
    Stream OutputStream { get; }
    void Close();
}

public interface IHttpContextIn
{
    IHttpRequestIn Request { get; }
    IHttpResponseOut Response { get; }
}

/// <summary>A prefix being served.</summary>
public interface IHttpHost : IDisposable
{
    bool IsListening { get; }
    /// <summary>The next request; throws when stopped.</summary>
    Task<IHttpContextIn> GetContextAsync();
}

/// <summary>The prefix is taken by another program.</summary>
public sealed class HttpPortInUseException(string message, Exception inner) : IOException(message, inner);

/// <summary>What the artifact server wants of the network: serve a prefix such as <c>http://localhost:47817/</c> (a taken
/// one is <see cref="HttpPortInUseException"/>). The one real adapter is <c>Adapters/ListenerHttpHosting</c>; tests give
/// <c>FakeHttpHosting</c>.</summary>
public interface IHttpHosting
{
    IHttpHost Start(string prefix);
}
