using Darg.Core.Git.Adapters;
using Darg.Core.Remote.Adapters;
using Darg.Core.Platform.Adapters;
using System.Net;
using System.Net.Security;
using System.Net.Sockets;
using System.Text;
using System.Text.Json.Nodes;
using System.Threading.Channels;
using Darg.Core;

namespace Darg.Core.Tests;

/// <summary>A clock a test sets (WOR-0497).</summary>
public sealed class SetClock(DateTimeOffset now) : TimeProvider
{
    public DateTimeOffset Now { get; set; } = now;
    public override DateTimeOffset GetUtcNow() => Now;
    public override TimeZoneInfo LocalTimeZone => TimeZoneInfo.Utc;
}

/// <summary>A connection pair in memory: what one end writes the other reads.</summary>
public sealed class MemoryDuplex
{
    sealed class Pipe
    {
        public readonly Channel<byte[]> Chunks = Channel.CreateUnbounded<byte[]>();
        public byte[] Current = [];
        public int Pos;
    }

    sealed class End(Pipe read, Pipe write) : Stream
    {
        public override bool CanRead => true;
        public override bool CanWrite => true;
        public override bool CanSeek => false;
        public override long Length => throw new NotSupportedException();
        public override long Position { get => throw new NotSupportedException(); set => throw new NotSupportedException(); }
        public override void Flush() { }
        public override Task FlushAsync(CancellationToken ct) => Task.CompletedTask;
        public override int Read(byte[] buffer, int offset, int count) => ReadAsync(buffer.AsMemory(offset, count)).AsTask().GetAwaiter().GetResult();
        public override long Seek(long offset, SeekOrigin origin) => throw new NotSupportedException();
        public override void SetLength(long value) => throw new NotSupportedException();
        public override void Write(byte[] buffer, int offset, int count) => write.Chunks.Writer.TryWrite(buffer.AsSpan(offset, count).ToArray());
        public override ValueTask WriteAsync(ReadOnlyMemory<byte> buffer, CancellationToken ct = default)
        {
            write.Chunks.Writer.TryWrite(buffer.ToArray());
            return ValueTask.CompletedTask;
        }

        public override async ValueTask<int> ReadAsync(Memory<byte> buffer, CancellationToken ct = default)
        {
            while (read.Pos >= read.Current.Length)
            {
                if (!await read.Chunks.Reader.WaitToReadAsync(ct)) return 0;
                if (read.Chunks.Reader.TryRead(out var next)) { read.Current = next; read.Pos = 0; }
            }
            var n = Math.Min(buffer.Length, read.Current.Length - read.Pos);
            read.Current.AsMemory(read.Pos, n).CopyTo(buffer);
            read.Pos += n;
            return n;
        }

        public void Close() => write.Chunks.Writer.TryComplete();
        protected override void Dispose(bool disposing) { Close(); base.Dispose(disposing); }
    }

    public Stream A { get; }
    public Stream B { get; }
    public MemoryDuplex()
    {
        Pipe ab = new(), ba = new();
        A = new End(ba, ab);
        B = new End(ab, ba);
    }
}

/// <summary>An <see cref="IRemoteListening"/> with no socket: <see cref="Connect"/> is a phone dialling in.</summary>
public sealed class FakeRemoteListening : IRemoteListening
{
    readonly Dictionary<int, Listener> _ports = [];
    int _next = 40000;

    public IRemoteListener Listen(IPAddress address, int port, bool dualMode)
    {
        lock (_ports)
        {
            if (port == 0) port = _next++;
            else if (_ports.ContainsKey(port)) throw new SocketException((int)SocketError.AddressAlreadyInUse);
            return _ports[port] = new Listener(this, port);
        }
    }

    /// <summary>The phone's end of a new connection to <paramref name="port"/>.</summary>
    public Stream Connect(int port)
    {
        var d = new MemoryDuplex();
        _ports[port].Incoming.Writer.TryWrite(new Connection(d.B));
        return d.A;
    }

    sealed class Listener(FakeRemoteListening owner, int port) : IRemoteListener
    {
        public readonly Channel<IRemoteConnection> Incoming = Channel.CreateUnbounded<IRemoteConnection>();
        public IPEndPoint LocalEndpoint { get; } = new(IPAddress.Loopback, port);
        public async Task<IRemoteConnection> AcceptAsync(CancellationToken ct) => await Incoming.Reader.ReadAsync(ct);
        public void Stop() { lock (owner._ports) owner._ports.Remove(port); Incoming.Writer.TryComplete(); }
        public void Dispose() => Stop();
    }

    sealed class Connection(Stream stream) : IRemoteConnection
    {
        public Stream Stream => stream;
        public bool ShutdownSend() { stream.Dispose(); return true; }

        public async Task DrainAsync(TimeSpan max, long maxBytes) { }
        public void Dispose() => stream.Dispose();
    }
}

/// <summary>The cases every <see cref="IRemoteListening"/> keeps, against the real sockets and the fake.</summary>
public abstract class RemoteListeningContract
{
    protected abstract IRemoteListening Make();
    protected abstract Task<Stream> Dial(IRemoteListening listening, IRemoteListener on);

    [Fact]
    public void Port_zero_is_any_free_port_and_a_taken_one_is_a_socket_exception()
    {
        var l = Make();
        using var first = l.Listen(IPAddress.Loopback, 0, dualMode: false);
        var port = first.LocalEndpoint.Port;
        Assert.True(port > 0);
        Assert.Throws<SocketException>(() => l.Listen(IPAddress.Loopback, port, dualMode: false));
    }

    [Fact]
    public async Task A_phone_that_dials_in_is_accepted_and_its_bytes_arrive()
    {
        var l = Make();
        using var listener = l.Listen(IPAddress.Loopback, 0, dualMode: false);
        var client = await Dial(l, listener);
        using var conn = await listener.AcceptAsync(CancellationToken.None).WaitAsync(TimeSpan.FromSeconds(10));
        await client.WriteAsync("hello"u8.ToArray());
        var buf = new byte[5];
        var n = 0;
        while (n < 5) n += await conn.Stream.ReadAsync(buf.AsMemory(n)).AsTask().WaitAsync(TimeSpan.FromSeconds(10));
        Assert.Equal("hello", Encoding.ASCII.GetString(buf));
        client.Dispose();
    }

    [Fact]
    public async Task A_listener_that_is_stopped_accepts_no_more()
    {
        var l = Make();
        var listener = l.Listen(IPAddress.Loopback, 0, dualMode: false);
        listener.Stop();
        await Assert.ThrowsAnyAsync<Exception>(() => listener.AcceptAsync(CancellationToken.None).WaitAsync(TimeSpan.FromSeconds(10)));
    }
}

public sealed class TcpRemoteListeningContract : RemoteListeningContract
{
    protected override IRemoteListening Make() => new TcpRemoteListening();
    protected override async Task<Stream> Dial(IRemoteListening listening, IRemoteListener on)
    {
        var c = new TcpClient();
        await c.ConnectAsync(IPAddress.Loopback, on.LocalEndpoint.Port);
        return c.GetStream();
    }
}

public sealed class FakeRemoteListeningContract : RemoteListeningContract
{
    protected override IRemoteListening Make() => new FakeRemoteListening();
    protected override Task<Stream> Dial(IRemoteListening listening, IRemoteListener on) =>
        Task.FromResult(((FakeRemoteListening)listening).Connect(on.LocalEndpoint.Port));
}

/// <summary>RemoteServer's own behaviour, with no socket, no disk and a clock the test holds: over real TLS in memory.</summary>
public sealed class RemoteServerSeamTests
{
    static DargApi Api()
    {
        var api = new DargApi();
        api.Add("projects", "the projects", _ => "[{\"id\":\"proj\"}]");
        return api;
    }

    static async Task<string> Get(FakeRemoteListening net, int port, string path, string? bearer = null)
    {
        await using var ssl = new SslStream(net.Connect(port), false, (_, _, _, _) => true);
        await ssl.AuthenticateAsClientAsync("localhost");
        var auth = bearer is null ? "" : $"Authorization: Bearer {bearer}\r\n";
        await ssl.WriteAsync(Encoding.ASCII.GetBytes($"GET {path} HTTP/1.1\r\nHost: x\r\n{auth}Connection: close\r\n\r\n"));
        using var all = new MemoryStream();
        await ssl.CopyToAsync(all);
        return Encoding.UTF8.GetString(all.ToArray());
    }

    [Fact]
    public async Task Hello_is_answered_and_the_certificate_is_kept_in_the_stores_files_not_the_disk()
    {
        var net = new FakeRemoteListening();
        var files = new MemoryFileStore();
        files.CreateDirectory("C:/inst");
        using var server = RemoteServer.Start(Api(), () => "C:/inst", new FakeEnvironment(), files, port: 0, loopbackOnly: true, listening: net, clock: new SetClock(DateTimeOffset.UtcNow));
        Assert.True(files.Exists(Path.Combine("C:/inst", "remote-cert.pfx")));
        var answer = await Get(net, server.Port, "/hello").WaitAsync(TimeSpan.FromSeconds(30));
        Assert.StartsWith("HTTP/1.1 200", answer);
        Assert.Contains("\"app\":\"darg\"", answer);
    }

    [Fact]
    public async Task A_paired_device_is_kept_in_the_stores_files_and_its_token_reaches_the_api_and_an_unpaired_one_is_a_401()
    {
        var net = new FakeRemoteListening();
        var files = new MemoryFileStore();
        files.CreateDirectory("C:/inst");
        var clock = new SetClock(new DateTimeOffset(2026, 12, 14, 8, 0, 0, TimeSpan.Zero));
        using var server = RemoteServer.Start(Api(), () => "C:/inst", new FakeEnvironment(), files, port: 0, loopbackOnly: true, listening: net, clock: clock);
        var (device, token) = server.Devices.Add("Pixel");
        Assert.Equal(new DateTime(2026, 12, 14, 8, 0, 0), device.Paired);
        Assert.True(files.Exists(server.Devices.FilePath));
        Assert.StartsWith("HTTP/1.1 401", await Get(net, server.Port, "/api/projects").WaitAsync(TimeSpan.FromSeconds(30)));
        var ok = await Get(net, server.Port, "/api/projects", token).WaitAsync(TimeSpan.FromSeconds(30));
        Assert.StartsWith("HTTP/1.1 200", ok);
        Assert.Contains("\"id\":\"proj\"", ok);
    }

    [Fact]
    public void A_pairing_runs_out_on_the_clock_it_was_given()
    {
        var clock = new SetClock(new DateTimeOffset(2026, 12, 14, 8, 0, 0, TimeSpan.Zero));
        var pairing = new RemotePairing(clock);
        var code = pairing.Begin();
        Assert.Equal(code, pairing.Code);
        clock.Now += RemoteAccess.PairingLasts + TimeSpan.FromSeconds(1);
        Assert.Null(pairing.Code);
        Assert.Equal(RemotePairing.Result.NoPairing, pairing.Redeem(code));
    }

    [Fact]
    public void A_port_that_is_taken_falls_back_to_any_free_one()
    {
        var net = new FakeRemoteListening();
        var files = new MemoryFileStore();
        files.CreateDirectory("C:/inst");
        using var held = net.Listen(IPAddress.Loopback, 41000, dualMode: false);
        using var server = RemoteServer.Start(Api(), () => "C:/inst", new FakeEnvironment(), files, port: 41000, loopbackOnly: true, listening: net);
        Assert.NotEqual(41000, server.Port);
    }
}
