using System.Net;
using System.Net.Sockets;

namespace Darg.Core.Remote.Adapters;

/// <summary>The real <see cref="IRemoteListening"/>: a TcpListener.</summary>
public sealed class TcpRemoteListening : IRemoteListening
{
    /// <summary>The one the app uses.</summary>
    public static readonly TcpRemoteListening Real = new();

    public IRemoteListener Listen(IPAddress address, int port, bool dualMode)
    {
        TcpListener? l = new(address, port);
        try
        {
            if (dualMode) l.Server.DualMode = true;
            l.Start();
            var listener = new Listener(l);
            l = null; // the listener owns it now
            return listener;
        }
        finally { l?.Dispose(); }
    }

    sealed class Listener(TcpListener tcp) : IRemoteListener
    {
        public IPEndPoint LocalEndpoint => (IPEndPoint)tcp.LocalEndpoint;
        public async Task<IRemoteConnection> AcceptAsync(CancellationToken ct) => new Connection(await tcp.AcceptTcpClientAsync(ct));
        public void Stop() { try { tcp.Stop(); } catch (Exception swallowed) when (swallowed is System.IO.IOException or System.ObjectDisposedException or System.InvalidOperationException or System.Net.Sockets.SocketException or System.Net.HttpListenerException or System.OperationCanceledException or System.Security.Authentication.AuthenticationException or System.TimeoutException) { } }
        public void Dispose() => Stop();
    }

    sealed class Connection(TcpClient client) : IRemoteConnection
    {
        public Stream Stream => client.GetStream();

        public bool ShutdownSend()
        {
            try { client.Client.Shutdown(SocketShutdown.Send); return true; } catch (Exception) { return false; }
        }

        public async Task DrainAsync(TimeSpan max, long maxBytes)
        {
            using var linger = new CancellationTokenSource(max);
            var buf = new byte[16 * 1024];
            long total = 0;
            try
            {
                while (total < maxBytes)
                {
                    var r = await client.Client.ReceiveAsync(buf, SocketFlags.None, linger.Token);
                    if (r == 0) return;
                    total += r;
                }
            }
            catch (Exception swallowed) when (swallowed is System.IO.IOException or System.ObjectDisposedException or System.InvalidOperationException or System.Net.Sockets.SocketException or System.Net.HttpListenerException or System.OperationCanceledException or System.Security.Authentication.AuthenticationException or System.TimeoutException) { }
        }

#pragma warning disable IDISP007 // the accepted client is handed to its connection, which is the one that closes it
        public void Dispose() => client.Dispose();
#pragma warning restore IDISP007
    }
}
