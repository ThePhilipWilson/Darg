using System.Net;

namespace Darg.Core.Remote;

public interface IRemoteConnection : IDisposable
{
    Stream Stream { get; }

    bool ShutdownSend();

    Task DrainAsync(TimeSpan max, long maxBytes);
}

public interface IRemoteListener : IDisposable
{
    IPEndPoint LocalEndpoint { get; }

    Task<IRemoteConnection> AcceptAsync(CancellationToken ct);

    void Stop();
}

public interface IRemoteListening
{
    IRemoteListener Listen(IPAddress address, int port, bool dualMode);
}
