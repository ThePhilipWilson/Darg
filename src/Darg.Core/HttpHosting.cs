using System.Collections.Specialized;

namespace Darg.Core.Remote;

public interface IHttpRequestIn
{
    string HttpMethod { get; }
    Uri? Url { get; }
    NameValueCollection QueryString { get; }
    NameValueCollection Headers { get; }
    bool HasEntityBody { get; }
    Stream InputStream { get; }
}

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

public interface IHttpHost : IDisposable
{
    bool IsListening { get; }
    Task<IHttpContextIn> GetContextAsync();
}

public sealed class HttpPortInUseException(string message, Exception inner) : IOException(message, inner);

public interface IHttpHosting
{
    IHttpHost Start(string prefix);
}
