using System.Net;

namespace Darg.Core.Remote;

/// <summary>A connection a phone made to <see cref="RemoteServer"/>: its stream, and the two steps of closing it gently
/// (WOR-0399) that need the socket under it.</summary>
public interface IRemoteConnection : IDisposable
{
    Stream Stream { get; }

    /// <summary>Says "done sending" (a FIN). False when the connection is already gone.</summary>
    bool ShutdownSend();

    /// <summary>Reads and drops what the client still sends, until it closes, <paramref name="max"/> passes or
    /// <paramref name="maxBytes"/> have come, so closing doesn't send a reset that throws the answer away.</summary>
    Task DrainAsync(TimeSpan max, long maxBytes);
}

/// <summary>A listening port (WOR-0497).</summary>
public interface IRemoteListener : IDisposable
{
    IPEndPoint LocalEndpoint { get; }

    /// <summary>The next connection; throws when stopped or <paramref name="ct"/> is cancelled.</summary>
    Task<IRemoteConnection> AcceptAsync(CancellationToken ct);

    void Stop();
}

/// <summary>What the phone-access server wants of the network: listen on an address and port (0: any free one). The one
/// real adapter is <c>Adapters/TcpRemoteListening</c>; tests give <c>FakeRemoteListening</c>, which runs the server with
/// no socket.</summary>
public interface IRemoteListening
{
    /// <summary>Starts listening. <paramref name="dualMode"/> takes IPv4 on an IPv6 address too. A port that is taken is a
    /// <see cref="System.Net.Sockets.SocketException"/>.</summary>
    IRemoteListener Listen(IPAddress address, int port, bool dualMode);
}
