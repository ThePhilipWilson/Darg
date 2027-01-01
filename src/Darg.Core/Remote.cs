using System.Globalization;
using Darg.Core.Remote.Adapters;
using System.Net;
using System.Net.NetworkInformation;
using System.Net.Security;
using System.Net.Sockets;
using System.Security.Authentication;
using System.Security.Cryptography;
using System.Security.Cryptography.X509Certificates;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
using System.Text.Json.Serialization;

namespace Darg.Core.Remote;

public static class NetworkDefaults
{
    public static readonly IRemoteListening Listening = TcpRemoteListening.Real;
    public static readonly IHttpHosting Hosting = ListenerHttpHosting.Real;
}

public static class RemoteAccess
{
    public const int PreferredPort = 47818;
    public static readonly TimeSpan PairingLasts = TimeSpan.FromMinutes(10);
    public const int WrongTries = 5;

    public static readonly IReadOnlySet<string> Commands = new HashSet<string>(StringComparer.OrdinalIgnoreCase)
    {
        "projects", "overview", "agents", "agent", "cards", "card", "flows",
        "notes", "docs", "doc", "reports", "report",
        "boards", "move-card",
        "fettle-say", "fettle", "fettle-answer", "fettle-chats",
        "say", "decide", "send-back", "new-card", "work-on", "close-agents",
        "plan",
        "needs-you", "answer", "catch-up",
        "sync-now",
        "sync", "sync-keep",
    };

    public static string NewToken() => Convert.ToBase64String(RandomNumberGenerator.GetBytes(32)).TrimEnd('=').Replace('+', '-').Replace('/', '_');

    public static string Hash(string token) => Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(token))).ToLowerInvariant();

    const string CodeChars = "ABCDEFGHJKLMNPQRSTUVWXYZ23456789";

    public static string NewCode() => new(Enumerable.Range(0, 8).Select(_ => CodeChars[RandomNumberGenerator.GetInt32(CodeChars.Length)]).ToArray());

    public static string NormalCode(string? code) => new((code ?? "").ToUpperInvariant().Where(char.IsLetterOrDigit).ToArray());

    public static string PairUri(string name, IEnumerable<string> hosts, int port, string code, string fingerprint) =>
        $"darg://pair?v=1&name={Uri.EscapeDataString(name)}&hosts={Uri.EscapeDataString(string.Join(',', hosts))}&port={port}&code={code}&fp={fingerprint}";

    public static IReadOnlyList<string> Hosts()
    {
        var found = new List<IPAddress>();
        try
        {
            foreach (var nic in NetworkInterface.GetAllNetworkInterfaces())
            {
                if (nic.OperationalStatus != OperationalStatus.Up || nic.NetworkInterfaceType == NetworkInterfaceType.Loopback) continue;
                var props = nic.GetIPProperties();
                var gateway = props.GatewayAddresses.Any(g => g.Address.AddressFamily == AddressFamily.InterNetwork && !g.Address.Equals(IPAddress.Any));
                foreach (var a in props.UnicastAddresses)
                    if (a.Address.AddressFamily == AddressFamily.InterNetwork && !IPAddress.IsLoopback(a.Address) && (gateway || IsTailscale(a.Address)))
                        found.Add(a.Address);
            }
        }
        catch (NetworkInformationException) { }
        return found.Distinct().OrderBy(a => IsTailscale(a) ? 1 : 0).Select(a => a.ToString()).ToList();
    }

    public static bool IsTailscale(IPAddress a) { var b = a.GetAddressBytes(); return b.Length == 4 && b[0] == 100 && (b[1] & 0xC0) == 64; }
}

public sealed class RemoteDevice
{
    [JsonPropertyName("id")] public string Id { get; set; } = "";
    [JsonPropertyName("name")] public string Name { get; set; } = "";
    [JsonPropertyName("hash")] public string Hash { get; set; } = "";
    [JsonPropertyName("paired")] public DateTime Paired { get; set; }
    [JsonPropertyName("lastSeen")] public DateTime? LastSeen { get; set; }
}

public sealed class RemoteDevices(string instanceFolder, IFileStore files, TimeProvider? clock = null)
{
    readonly IFileStore _files = files;
    readonly TimeProvider _clock = clock ?? TimeProvider.System;

    static readonly JsonSerializerOptions Json = new() { WriteIndented = true };
    static readonly Lock Gate = new();

    public string FilePath { get; } = Path.Combine(instanceFolder, "remote-devices.json");

    public IReadOnlyList<RemoteDevice> All()
    {
        lock (Gate) return Read();
    }

    List<RemoteDevice> Read()
    {
        try { return _files.Exists(FilePath) ? JsonSerializer.Deserialize<List<RemoteDevice>>(_files.ReadAllText(FilePath), Json) ?? [] : []; }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException or JsonException) { return []; }
    }

    void Write(List<RemoteDevice> list)
    {
        _files.CreateDirectory(Path.GetDirectoryName(FilePath)!);
        _files.WriteAllText(FilePath, JsonSerializer.Serialize(list, Json));
    }

    public (RemoteDevice Device, string Token) Add(string? name, DateTime? now = null)
    {
        var token = RemoteAccess.NewToken();
        var device = new RemoteDevice
        {
            Id = Convert.ToHexString(RandomNumberGenerator.GetBytes(4)).ToLowerInvariant(),
            Name = string.IsNullOrWhiteSpace(name) ? "Phone" : name.Trim()[..Math.Min(name.Trim().Length, 60)],
            Hash = RemoteAccess.Hash(token), Paired = now ?? _clock.GetLocalNow().DateTime,
        };
        lock (Gate) { var list = Read(); list.Add(device); Write(list); }
        return (device, token);
    }

    public IReadOnlyList<RemoteDevice> Revoke(string idOrName)
    {
        lock (Gate)
        {
            var list = Read();
            var gone = list.Where(d => d.Id.Equals(idOrName, StringComparison.OrdinalIgnoreCase) || d.Name.Equals(idOrName, StringComparison.OrdinalIgnoreCase)).ToList();
            if (gone.Count > 0) { list.RemoveAll(gone.Contains); Write(list); }
            return gone;
        }
    }

    public RemoteDevice? Check(string? token, DateTime? now = null)
    {
        if (string.IsNullOrEmpty(token)) return null;
        var hash = Encoding.ASCII.GetBytes(RemoteAccess.Hash(token));
        lock (Gate)
        {
            var list = Read();
            var device = list.FirstOrDefault(d => CryptographicOperations.FixedTimeEquals(Encoding.ASCII.GetBytes(d.Hash), hash));
            if (device is null) return null;
            var t = now ?? _clock.GetLocalNow().DateTime;
            if (device.LastSeen is not { } seen || t - seen > TimeSpan.FromMinutes(1))
            {
                device.LastSeen = t;
                try { Write(list); } catch (Exception e) when (e is IOException or UnauthorizedAccessException) { }
            }
            return device;
        }
    }
}

public sealed class RemotePairing
{
    readonly Lock _gate = new();
    readonly TimeProvider _clock;
    string? _code;
    DateTime _expires;
    int _wrong;

    public RemotePairing(TimeProvider? clock = null) => _clock = clock ?? TimeProvider.System;

    DateTime Now => _clock.GetLocalNow().DateTime;

    public enum Result { Paired, Wrong, NoPairing }

    public event Action? Changed;

    public string? Code { get { lock (_gate) return Live(Now) ? _code : null; } }
    public DateTime Expires { get { lock (_gate) return _expires; } }

    bool Live(DateTime now) => _code is not null && now < _expires;

    public string Begin(DateTime? now = null)
    {
        var code = RemoteAccess.NewCode();
        lock (_gate) { _code = code; _expires = (now ?? Now) + RemoteAccess.PairingLasts; _wrong = 0; }
        Changed?.Invoke();
        return code;
    }

    public void Cancel()
    {
        lock (_gate) _code = null;
        Changed?.Invoke();
    }

    public Result Redeem(string? code, DateTime? now = null)
    {
        Result r;
        bool ended;
        lock (_gate)
        {
            if (!Live(now ?? Now)) { _code = null; return Result.NoPairing; }
            var given = Encoding.ASCII.GetBytes(RemoteAccess.NormalCode(code));
            if (CryptographicOperations.FixedTimeEquals(given, Encoding.ASCII.GetBytes(_code!))) { _code = null; r = Result.Paired; }
            else { if (++_wrong >= RemoteAccess.WrongTries) _code = null; r = Result.Wrong; }
            ended = _code is null;
        }
        if (ended) Changed?.Invoke();
        return r;
    }
}

public static class RemoteCert
{
    public static X509Certificate2 LoadOrCreate(string instanceFolder, IEnvironment env, IFileStore files, TimeProvider? clock = null)
    {
        clock ??= TimeProvider.System;
        var file = Path.Combine(instanceFolder, "remote-cert.pfx");
        if (files.Exists(file))
            try { return X509CertificateLoader.LoadPkcs12(files.ReadAllBytes(file), null); }
            catch (CryptographicException) { }
        using var rsa = RSA.Create(2048);
        var req = new CertificateRequest($"CN=Darg on {env.MachineName}", rsa, HashAlgorithmName.SHA256, RSASignaturePadding.Pkcs1);
        req.CertificateExtensions.Add(new X509BasicConstraintsExtension(false, false, 0, false));
        req.CertificateExtensions.Add(new X509EnhancedKeyUsageExtension([new Oid("1.3.6.1.5.5.7.3.1")], false));
        using var made = req.CreateSelfSigned(clock.GetUtcNow().AddDays(-1), clock.GetUtcNow().AddYears(20));
        var pfx = made.Export(X509ContentType.Pfx);
        files.CreateDirectory(instanceFolder);
        files.WriteAllBytes(file, pfx);
        return X509CertificateLoader.LoadPkcs12(pfx, null);
    }

    public static string Fingerprint(X509Certificate2 cert) => cert.GetCertHashString(HashAlgorithmName.SHA256).ToLowerInvariant();
}

public sealed class RemoteServer : IDisposable
{
    const int MaxHead = 16 * 1024;
    const int MaxBody = 1 << 20;
    static readonly TimeSpan RequestTimeout = TimeSpan.FromSeconds(30);

    readonly IRemoteListener _listener;
    readonly IFileStore _files;
    readonly TimeProvider _clock;
    readonly X509Certificate2 _cert;
    readonly DargApi _api;
    readonly Func<string> _instance;
    readonly IEnvironment _env;
    readonly CancellationTokenSource _stop = new();

    public int Port { get; }
    public IPEndPoint LocalEndpoint => _listener.LocalEndpoint;
    public string Fingerprint { get; }
    public TimeProvider Clock => _clock;
    public RemotePairing Pairing { get; }
    public RemoteDevices Devices => new(_instance(), _files, _clock);
    public event Action<RemoteDevice>? Paired;

    RemoteServer(DargApi api, Func<string> instance, IEnvironment env, int port, bool loopbackOnly, IRemoteListening listening, IFileStore files, TimeProvider clock)
    {
        _api = api; _instance = instance; _env = env; _files = files; _clock = clock;
        Pairing = new RemotePairing(clock);
        _cert = RemoteCert.LoadOrCreate(instance(), env, files, clock);
        try
        {
            Fingerprint = RemoteCert.Fingerprint(_cert);
            _listener = listening.Listen(BindAddress(loopbackOnly), port, dualMode: !loopbackOnly);
        }
        catch { _cert.Dispose(); _stop.Dispose(); throw; }
        Port = _listener.LocalEndpoint.Port;
        _ = Task.Run(Loop);
    }

    public static IPAddress BindAddress(bool loopbackOnly) => loopbackOnly ? IPAddress.Loopback : IPAddress.IPv6Any;

    public static RemoteServer Start(DargApi api, Func<string> instance, IEnvironment env, IFileStore files, int port = RemoteAccess.PreferredPort, bool loopbackOnly = false,
        IRemoteListening? listening = null, TimeProvider? clock = null)
    {
        listening ??= NetworkDefaults.Listening;
        clock ??= TimeProvider.System;
        try { return new RemoteServer(api, instance, env, port, loopbackOnly, listening, files, clock); }
        catch (SocketException) when (port != 0) { return new RemoteServer(api, instance, env, 0, loopbackOnly, listening, files, clock); }
    }

    public string? PairUri(string? name = null) =>
        Pairing.Code is { } code ? RemoteAccess.PairUri(name ?? _env.MachineName, RemoteAccess.Hosts(), Port, code, Fingerprint) : null;

    async Task Loop()
    {
        while (!_stop.IsCancellationRequested)
        {
            IRemoteConnection client;
            try { client = await _listener.AcceptAsync(_stop.Token); }
            catch (Exception) { if (_stop.IsCancellationRequested) return; continue; }
            _ = Task.Run(() => Serve(client));
        }
    }

    async Task Serve(IRemoteConnection client)
    {
#pragma warning disable IDISP007
        using var _ = client;
#pragma warning restore IDISP007
        CancellationToken stop;
        try { stop = _stop.Token; }
        catch (ObjectDisposedException) { return; }
        using var cts = CancellationTokenSource.CreateLinkedTokenSource(stop);
        cts.CancelAfter(RequestTimeout);
        try
        {
            await using var ssl = new SslStream(client.Stream, false);
            await ssl.AuthenticateAsServerAsync(new SslServerAuthenticationOptions
            {
                ServerCertificate = _cert, ClientCertificateRequired = false,
                EnabledSslProtocols = SslProtocols.Tls12 | SslProtocols.Tls13,
            }, cts.Token);
            var (status, type, body) = await ReadAndHandle(ssl, cts.Token);
            await Respond(ssl, status, type, body, cts.Token);
            await CloseGently(ssl, client);
        }
        catch (Exception swallowed) when (swallowed is System.IO.IOException or System.ObjectDisposedException or System.InvalidOperationException or System.Net.Sockets.SocketException or System.Net.HttpListenerException or System.OperationCanceledException or System.Security.Authentication.AuthenticationException or System.TimeoutException) { }
    }

    static readonly TimeSpan LingerFor = TimeSpan.FromSeconds(5);
    const int LingerBytes = 4 << 20;

    static async Task CloseGently(SslStream ssl, IRemoteConnection connection)
    {
        try { await ssl.ShutdownAsync(); } catch (Exception swallowed) when (swallowed is System.IO.IOException or System.ObjectDisposedException or System.InvalidOperationException or System.Net.Sockets.SocketException or System.Net.HttpListenerException or System.OperationCanceledException or System.Security.Authentication.AuthenticationException or System.TimeoutException) { }
        if (!connection.ShutdownSend()) return;
        await connection.DrainAsync(LingerFor, LingerBytes);
    }

    async Task<(int, string, string)> ReadAndHandle(Stream s, CancellationToken ct)
    {
        var req = await HttpRequest.Read(s, MaxHead, MaxBody, ct);
        if (req is null) return (400, Text, "Bad request.");
        if (req.Status is { } refused) return (refused, Text, "Request refused.");
        return await Handle(req);
    }

    const string Text = "text/plain; charset=utf-8";
    const string JsonType = "application/json";

    internal async Task<(int Status, string Type, string Body)> Handle(HttpRequest req)
    {
        var parts = req.Path.Split('/', StringSplitOptions.RemoveEmptyEntries).Select(Uri.UnescapeDataString).ToArray();
        if (parts is ["hello"] && req.Method == "GET")
            return (200, JsonType, new JsonObject { ["app"] = "darg", ["pairing"] = Pairing.Code is not null }.ToJsonString());
        if (parts is ["pair"] && req.Method == "POST") return Pair(req);

        var device = req.Headers.TryGetValue("authorization", out var auth) && auth.StartsWith("Bearer ", StringComparison.OrdinalIgnoreCase)
            ? Devices.Check(auth["Bearer ".Length..].Trim()) : null;
        if (device is null) return (401, Text, "Not paired: pair this device from Darg's Settings first.");

        if (parts is ["api"] && req.Method == "GET")
        {
            var help = string.Join('\n', _api.Help().Split('\n').Where(l => l.IndexOf(':') is > 0 and var i && RemoteAccess.Commands.Contains(l[..i])));
            return (200, Text, help + "\n");
        }
        if (parts is ["api", var name] && req.Method is "GET" or "POST")
        {
            if (!RemoteAccess.Commands.Contains(name)) return (403, Text, $"\"{name}\" can't be called from a phone. GET /api lists what can.");
            var (status, text) = await _api.Call(name, ApiArgs.Parse(req.Body, req.Query));
            var t = text.TrimStart();
            return (status, t.StartsWith('[') || t.StartsWith('{') ? JsonType : Text, text);
        }
        return (404, Text, "Nothing here.");
    }

    (int, string, string) Pair(HttpRequest req)
    {
        var args = ApiArgs.Parse(req.Body, req.Query);
        switch (Pairing.Redeem(args.Get("code")))
        {
            case RemotePairing.Result.NoPairing: return (403, Text, "No pairing is open: start one in Darg's Settings.");
            case RemotePairing.Result.Wrong: return (403, Text, "Wrong code.");
        }
        var (device, token) = Devices.Add(args.Get("name"));
        Paired?.Invoke(device);
        var o = new JsonObject
        {
            ["token"] = token, ["device"] = device.Id, ["pc"] = _env.MachineName,
            ["commands"] = new JsonArray(RemoteAccess.Commands.Order(StringComparer.Ordinal).Select(c => (JsonNode?)c).ToArray()),
        };
        return (200, JsonType, o.ToJsonString());
    }

    static async Task Respond(Stream s, int status, string type, string body, CancellationToken ct)
    {
        var bytes = Encoding.UTF8.GetBytes(body);
        var reason = status switch { 200 => "OK", 400 => "Bad Request", 401 => "Unauthorized", 403 => "Forbidden", 404 => "Not Found", 411 => "Length Required", 413 => "Payload Too Large", 431 => "Request Header Fields Too Large", _ => "Error" };
        var head = $"HTTP/1.1 {status} {reason}\r\nContent-Type: {type}\r\nContent-Length: {bytes.Length}\r\nCache-Control: no-store\r\nConnection: close\r\n" +
                   (status == 401 ? "WWW-Authenticate: Bearer\r\n" : "") + "\r\n";
        await s.WriteAsync(Encoding.ASCII.GetBytes(head), ct);
        await s.WriteAsync(bytes, ct);
        await s.FlushAsync(ct);
    }

    public void Dispose()
    {
        _stop.Cancel();
        try { _listener.Dispose(); } catch (Exception swallowed) when (swallowed is System.IO.IOException or System.ObjectDisposedException or System.InvalidOperationException or System.Net.Sockets.SocketException or System.Net.HttpListenerException or System.OperationCanceledException or System.Security.Authentication.AuthenticationException or System.TimeoutException) { }
        _cert.Dispose();
        _stop.Dispose();
    }
}

internal sealed class HttpRequest
{
    public string Method { get; init; } = "";
    public string Path { get; init; } = "";
    public List<KeyValuePair<string, string>> Query { get; init; } = [];
    public Dictionary<string, string> Headers { get; init; } = new(StringComparer.OrdinalIgnoreCase);
    public string Body { get; init; } = "";
    public int? Status { get; init; }

    public static async Task<HttpRequest?> Read(Stream s, int maxHead, int maxBody, CancellationToken ct)
    {
        var buf = new byte[maxHead];
        int n = 0, end = -1;
        while (end < 0)
        {
            if (n == buf.Length) return new HttpRequest { Status = 431 };
            var r = await s.ReadAsync(buf.AsMemory(n), ct);
            if (r == 0) return null;
            n += r;
            end = IndexOf(buf, n, "\r\n\r\n"u8);
        }
        var lines = Encoding.ASCII.GetString(buf, 0, end).Split("\r\n");
        var first = lines[0].Split(' ');
        if (first.Length != 3 || !first[2].StartsWith("HTTP/1.", StringComparison.Ordinal)) return null;
        var headers = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        foreach (var line in lines.Skip(1))
            if (line.IndexOf(':') is > 0 and var i) headers[line[..i].Trim()] = line[(i + 1)..].Trim();
        if (headers.ContainsKey("transfer-encoding")) return new HttpRequest { Status = 411 };
        var length = headers.TryGetValue("content-length", out var cl) && int.TryParse(cl, out var len) ? len : 0;
        if (length < 0 || length > maxBody) return new HttpRequest { Status = 413 };
        var body = new byte[length];
        var have = Math.Min(n - (end + 4), length);
        Array.Copy(buf, end + 4, body, 0, have);
        while (have < length)
        {
            var r = await s.ReadAsync(body.AsMemory(have), ct);
            if (r == 0) return null;
            have += r;
        }
        var target = first[1];
        var q = target.IndexOf('?');
        var query = new List<KeyValuePair<string, string>>();
        if (q >= 0)
            foreach (var pair in target[(q + 1)..].Split('&', StringSplitOptions.RemoveEmptyEntries))
            {
                var eq = pair.IndexOf('=');
                string Dec(string x) => Uri.UnescapeDataString(x.Replace('+', ' '));
                query.Add(eq < 0 ? new(Dec(pair), "") : new(Dec(pair[..eq]), Dec(pair[(eq + 1)..])));
            }
        return new HttpRequest
        {
            Method = first[0].ToUpperInvariant(), Path = q >= 0 ? target[..q] : target, Query = query, Headers = headers,
            Body = Encoding.UTF8.GetString(body),
        };
    }

    static int IndexOf(byte[] buf, int n, ReadOnlySpan<byte> what) => buf.AsSpan(0, n).IndexOf(what);
}
