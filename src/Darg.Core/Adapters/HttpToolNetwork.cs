using System.Net;
using System.Net.Http.Headers;
using System.Net.Sockets;
using System.Text;

namespace Darg.Core.Projects.Adapters;

public sealed class HttpToolNetwork : IToolNetwork
{
    public static readonly HttpToolNetwork Instance = new();

    static readonly HttpClient Quick = Client(TimeSpan.FromSeconds(3));
    static readonly HttpClient Slow = Client(TimeSpan.FromMinutes(5));

    static HttpClient Client(TimeSpan timeout)
    {
#pragma warning disable CA2000
        var client = new HttpClient(new SocketsHttpHandler { ConnectCallback = FastRefusal.Connect }, disposeHandler: true);
#pragma warning restore CA2000
        client.Timeout = timeout;
        return client;
    }

    public async Task<ToolReply> Get(string url)
    {
        using var r = await Quick.GetAsync(url);
        return new ToolReply((int)r.StatusCode, await r.Content.ReadAsStringAsync());
    }

    public async Task<byte[]> GetBytes(string url) => await Slow.GetByteArrayAsync(url);

    public async Task<ToolReply> PostJson(string url, string json)
    {
        using var content = new StringContent(json, Encoding.UTF8, new MediaTypeHeaderValue("application/json"));
        using var r = await Slow.PostAsync(url, content);
        return new ToolReply((int)r.StatusCode, await r.Content.ReadAsStringAsync());
    }
}

public static class FastRefusal
{
    const int SioTcpInitialRto = unchecked((int)0x98000011);
    static readonly byte[] NoSynRetransmits = [0xFF, 0xFF, 0xFE, 0x00];

    public static async ValueTask<Stream> Connect(SocketsHttpConnectionContext context, CancellationToken token)
    {
        var host = context.DnsEndPoint.Host;
        var addresses = IPAddress.TryParse(host.Trim('[', ']'), out var ip) ? [ip] : await Dns.GetHostAddressesAsync(host, token);
        Exception? last = null;
        foreach (var address in addresses)
        {
#pragma warning disable CA2000
            Socket? socket = new(address.AddressFamily, SocketType.Stream, ProtocolType.Tcp);
#pragma warning restore CA2000
            try
            {
                socket.NoDelay = true;
                if (IPAddress.IsLoopback(address)) NoRetries(socket);
                await socket.ConnectAsync(new IPEndPoint(address, context.DnsEndPoint.Port), token);
                var stream = new NetworkStream(socket, ownsSocket: true);
                socket = null;
                return stream;
            }
            catch (Exception e) when (e is SocketException) { last = e; }
            finally { socket?.Dispose(); }
        }
        throw last ?? new SocketException((int)SocketError.HostNotFound);
    }

    public static void NoRetries(Socket socket)
    {
        if (!OperatingSystem.IsWindows()) return;
        try { socket.IOControl(SioTcpInitialRto, NoSynRetransmits, null); }
        catch (SocketException) { }
    }
}