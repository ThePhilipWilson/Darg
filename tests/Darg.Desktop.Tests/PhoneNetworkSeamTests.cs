using System.Net;
using System.Text;
using System.Text.Json.Nodes;
using Avalonia.Headless.XUnit;
using Darg.Core.Tests;
using Darg.Mobile;
using Darg.Mobile.Adapters;

namespace Darg.Desktop.Tests;

public sealed class FakePhoneNetwork(Func<HttpRequestMessage, HttpResponseMessage> answer) : IPhoneNetwork
{
    public List<(TimeSpan Timeout, string? Fingerprint)> Made { get; } = [];
    public List<(Uri? Url, string Body, string? Auth)> Sent { get; } = [];
    public Action<string>? Mismatch { get; private set; }
    public string? SeenCertificate { get; set; }

    public HttpClient Client(TimeSpan timeout, string? pinnedFingerprint = null, Action<string>? mismatch = null)
    {
        Made.Add((timeout, pinnedFingerprint));
        Mismatch = mismatch;
        return new HttpClient(new Handler(this, answer)) { Timeout = timeout };
    }

    sealed class Handler(FakePhoneNetwork net, Func<HttpRequestMessage, HttpResponseMessage> answer) : HttpMessageHandler
    {
        protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken ct)
        {
            var body = request.Content is null ? "" : await request.Content.ReadAsStringAsync(ct);
            net.Sent.Add((request.RequestUri, body, request.Headers.Authorization?.ToString()));
            if (net.SeenCertificate is { } seen) { net.Mismatch?.Invoke(seen); throw new HttpRequestException("tls", new System.Security.Authentication.AuthenticationException("bad cert")); }
            return answer(request);
        }
    }
}

public class PhoneNetworkSeamTests
{
    static readonly string Fp = new('a', 64);

    static PairingLink Link(params string[] hosts) => new("Desk", hosts, 47818, "ABC123", Fp);

    static HttpResponseMessage Json(HttpStatusCode code, string body) => new(code) { Content = new StringContent(body, Encoding.UTF8, "application/json") };

    [Fact]
    public async Task Pairing_posts_the_code_and_the_fixed_device_name_to_the_pinned_host_and_keeps_the_token()
    {
        var net = new FakePhoneNetwork(_ => Json(HttpStatusCode.OK, """{"token":"tok","pc":"Studio"}"""));
        var c = await Pairer.Pair(Link("10.0.0.5"), "Fixed phone", net);

        Assert.Equal(new Connection("https://10.0.0.5:47818", "tok", Fp, "Studio"), c);
        var sent = Assert.Single(net.Sent);
        Assert.Equal("https://10.0.0.5:47818/pair", sent.Url!.ToString());
        var body = JsonNode.Parse(sent.Body)!;
        Assert.Equal("ABC123", (string?)body["code"]);
        Assert.Equal("Fixed phone", (string?)body["name"]);
        Assert.Equal((TimeSpan.FromSeconds(12), Fp), Assert.Single(net.Made));
    }

    [Fact]
    public async Task Pairing_tries_the_next_host_when_one_does_not_answer()
    {
        var net = new FakePhoneNetwork(r => r.RequestUri!.Host == "10.0.0.5" ? throw new HttpRequestException("down") : Json(HttpStatusCode.OK, """{"token":"t"}"""));
        var c = await Pairer.Pair(Link("10.0.0.5", "10.0.0.6"), "Phone", net);
        Assert.Equal("https://10.0.0.6:47818", c.Address);
        Assert.Equal("Desk", c.Name);
    }

    [Fact]
    public async Task A_refused_code_says_what_darg_said_and_a_wrong_certificate_says_nothing_was_saved()
    {
        var refused = new FakePhoneNetwork(_ => Json(HttpStatusCode.Forbidden, "Code expired."));
        var e = await Assert.ThrowsAsync<DargClientException>(() => Pairer.Pair(Link("10.0.0.5"), "Phone", refused));
        Assert.Equal("Code expired.", e.Message);

        var wrong = new FakePhoneNetwork(_ => Json(HttpStatusCode.OK, "{}")) { SeenCertificate = new string('b', 64) };
        var e2 = await Assert.ThrowsAsync<DargClientException>(() => Pairer.Pair(Link("10.0.0.5"), "Phone", wrong));
        Assert.Contains("certificate", e2.Message);
        Assert.Contains("nothing was saved", e2.Message);
    }

    [Fact]
    public async Task The_client_asks_the_network_for_a_pinned_client_and_sends_its_token()
    {
        var net = new FakePhoneNetwork(_ => Json(HttpStatusCode.OK, "[]"));
        using var client = new DargClient(new Connection("https://10.0.0.5:47818", "tok", Fp), net);
        await client.Call("projects");

        Assert.Equal((TimeSpan.FromSeconds(10), Fp), Assert.Single(net.Made));
        var sent = Assert.Single(net.Sent);
        Assert.Equal("https://10.0.0.5:47818/api/projects", sent.Url!.ToString());
        Assert.Equal("Bearer tok", sent.Auth);
    }

    [AvaloniaFact]
    public async Task The_shell_pairs_through_its_network_with_the_device_name_it_is_given()
    {
        var net = new FakePhoneNetwork(r => r.RequestUri!.AbsolutePath == "/pair" ? Json(HttpStatusCode.OK, """{"token":"tok","pc":"Studio"}""") : Json(HttpStatusCode.OK, "{}"));
        var folder = Path.Combine(Path.GetTempPath(), "phone-seam-" + Guid.NewGuid().ToString("N"));
        try
        {
            var store = new ConnectionStore(Path.Combine(folder, "connection.json"), Darg.Core.Platform.Adapters.DiskFileStore.Instance);
            var shell = new Darg.Mobile.ViewModels.ShellViewModel(store, network: net, deviceName: "Fixed phone");
            await shell.PairWith("darg://pair?v=1&name=Desk&hosts=10.0.0.5&port=47818&code=ABC123&fp=" + Fp);
            var pair = net.Sent.First(s => s.Url!.AbsolutePath == "/pair");
            Assert.Equal("Fixed phone", (string?)JsonNode.Parse(pair.Body)!["name"]);
        }
        finally { Directory.Delete(folder, true); }
    }

    [Fact]
    public void The_connection_file_follows_the_environment()
    {
        var env = new FakeEnvironment { LocalAppDataFolder = Path.Combine(Path.GetTempPath(), "phone-seam-local") };
        Assert.Equal(Path.Combine(env.LocalAppDataFolder, "connection.json"), ConnectionStore.Default(env, Darg.Core.Platform.Adapters.DiskFileStore.Instance).File);
    }

    [Fact]
    public void The_real_and_fake_networks_hand_out_a_client_with_the_asked_timeout()
    {
        var fake = new FakePhoneNetwork(_ => Json(HttpStatusCode.OK, "{}"));
        foreach (IPhoneNetwork net in new IPhoneNetwork[] { fake, new HttpPhoneNetwork(), new HandlerPhoneNetwork(new HttpClientHandler()) })
        {
            using var plain = net.Client(TimeSpan.FromSeconds(7));
            using var pinned = net.Client(TimeSpan.FromSeconds(9), Fp);
            Assert.Equal(TimeSpan.FromSeconds(7), plain.Timeout);
            Assert.Equal(TimeSpan.FromSeconds(9), pinned.Timeout);
        }
    }
}
