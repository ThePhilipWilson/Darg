using System.Text.Json.Nodes;
using Avalonia.Headless.XUnit;
using Darg.Core;
using Darg.Desktop.ViewModels;
using Darg.Mobile;
using Darg.Mobile.ViewModels;

namespace Darg.Desktop.Tests;

public class PhonePairingTests
{
    static async Task<string> Link(DargApp app, string hosts = "127.0.0.1", string? fingerprint = null)
    {
        var pair = JsonNode.Parse(await app.Api("phone-pair"))!;
        var uri = new Uri(pair["uri"]!.GetValue<string>());
        var q = System.Web.HttpUtility.ParseQueryString(uri.Query);
        return $"darg://pair?v=1&name=Desk&hosts={hosts}&port={q["port"]}&code={q["code"]}&fp={fingerprint ?? q["fp"]}";
    }

    static async Task PairWithRetry(DargApp app, ConnectViewModel connect, ConnectionStore store, string hosts = "127.0.0.1")
    {
        var said = new List<string>();
        for (var attempt = 0; attempt < 3; attempt++)
        {
            connect.PairText = await Link(app, hosts);
            await connect.Pair();
            if (store.Load() is not null) return;
            said.Add(connect.Status);
        }
        Assert.Fail("Pairing saved nothing in 3 tries: " + string.Join(" | ", said));
    }

    static ShellViewModel NewShell(DargApp app, out ConnectionStore store)
    {
        store = new ConnectionStore(Path.Combine(app.Folder, "phone", "connection.json"), Darg.Core.Platform.Adapters.DiskFileStore.Instance);
        return new ShellViewModel(store);
    }

    [AvaloniaFact]
    public async Task A_phone_pairs_from_the_link_pins_the_certificate_keeps_its_token_and_a_revoke_cuts_it_off()
    {
        using var app = DargApp.Make();
        await app.Start();
        var shell = NewShell(app, out var store);
        var connect = Assert.IsType<ConnectViewModel>(shell.Page);

        await PairWithRetry(app, connect, store, hosts: "127.0.0.2,127.0.0.1");
        var projects = shell.OpenProjects();
        Assert.Equal("proj", Assert.Single(projects.Projects).Id);

        var saved = store.Load()!;
        Assert.True(saved.IsPinned);
        Assert.StartsWith("https://127.0.0.1:", saved.Address);
        Assert.Equal(RemoteHost.Server!.Fingerprint, saved.Fingerprint);
        Assert.Equal(RemoteHost.Server.Port, new Uri(saved.Address).Port);
        Assert.DoesNotContain(saved.Token, saved.Address);
        Assert.NotEqual(ArtifactHost.Server!.ApiUrl[(ArtifactHost.Server.ApiUrl.LastIndexOf('/') + 1)..], saved.Token);
        Assert.Contains("Paired with", projects.Where);
        Assert.Contains(saved.Fingerprint[..8], projects.Where);

        var phone = app.Main.SettingsPage?.Phone ?? throw new InvalidOperationException("Settings didn't open.");
        await app.Until(() => phone.Devices.Count == 1, "Settings to list the phone");

        var again = new ShellViewModel(store);
        var list = again.OpenProjects();
        await app.Until(() => list.Projects.Count == 1, "the saved pairing to list the projects");

        await Pairer.Pair(PairingLink.Parse(await Link(app))!, "Tablet", new Darg.Mobile.Adapters.HttpPhoneNetwork());
        phone = app.Main.SettingsPage!.Phone!;
        await app.Until(() => phone.Devices.Count == 2, "Settings to list both phones");

        phone.Devices.Single(d => d.Name == Darg.Mobile.App.DeviceName).RevokeCommand.Execute(null);
        await app.Until(() => phone.Devices.Count == 1, "Settings to drop the phone");
        await list.Refresh();
        Assert.True(list.Bad);
        Assert.True(list.Unpaired);
        Assert.Contains("Pair again", list.Status);

        phone.Devices.Single().RevokeCommand.Execute(null);
        await app.Until(() => phone.Devices.Count == 0, "Settings to drop the last phone");
        await list.Refresh();
        await app.Until(() => again.Offline, "the phone to say the PC isn't answering");
        Assert.Equal("proj", Assert.Single(list.Projects).Id);
        Assert.Equal("", app.Crashes());
    }

    [AvaloniaFact]
    public async Task A_phone_refuses_a_certificate_other_than_the_one_in_the_QR_and_sends_nothing()
    {
        using var app = DargApp.Make();
        await app.Start();
        var shell = NewShell(app, out var store);
        var connect = Assert.IsType<ConnectViewModel>(shell.Page);

        connect.PairText = await Link(app, fingerprint: new string('0', 64));
        await connect.Pair();
        Assert.True(connect.Bad);
        Assert.Contains("isn't the PC in the QR", connect.Status);
        Assert.Null(store.Load());
        Assert.IsType<ConnectViewModel>(shell.Page);
        Assert.Empty(RemoteHost.Devices.All());

        await PairWithRetry(app, connect, store);
        shell.OpenProjects();
        Assert.Single(RemoteHost.Devices.All());
    }

    [AvaloniaFact]
    public async Task A_paired_phone_refuses_a_server_whose_certificate_changed()
    {
        using var app = DargApp.Make();
        await app.Start();
        var shell = NewShell(app, out var store);
        var connect = (ConnectViewModel)shell.Page!;
        Connection? saved = null;
        var said = new List<string>();
        for (var attempt = 0; attempt < 3 && saved is null; attempt++)
        {
            connect.PairText = await Link(app);
            await connect.Pair();
            saved = store.Load();
            if (saved is null) said.Add(connect.Status);
        }
        Assert.True(saved is not null, "Pairing saved nothing in 3 tries: " + string.Join(" | ", said));

        using var client = new DargClient(saved with { Fingerprint = new string('a', 64) });
        var e = await Assert.ThrowsAsync<DargClientException>(() => client.Projects());
        Assert.Contains("different certificate", e.Message);
    }

    [AvaloniaFact]
    public async Task A_wrong_code_a_closed_pairing_and_a_bad_link_each_say_what_is_wrong()
    {
        using var app = DargApp.Make();
        await app.Start();
        var shell = NewShell(app, out var store);
        var connect = (ConnectViewModel)shell.Page!;

        connect.PairText = "https://example.com/not-a-pairing";
        await connect.Pair();
        Assert.Contains("isn't a Darg pairing link", connect.Status);

        var link = await Link(app);
        connect.PairText = link.Replace("code=", "code=ZZZZ");
        await connect.Pair();
        Assert.True(connect.Bad);
        Assert.True(connect.Status.Contains("Wrong code"), connect.Status);

        connect.PairText = "darg://pair?hosts=127.0.0.1&port=1&code=ABCD2345";
        await connect.Pair();
        Assert.Contains("isn't a Darg pairing link", connect.Status);
        Assert.Null(store.Load());
    }

    [Fact]
    public void The_pairing_link_reads_what_the_QR_holds_and_nothing_less()
    {
        var fp = new string('a', 32) + new string('B', 32);
        var link = PairingLink.Parse($" darg://pair?v=1&name=My%20PC&hosts=192.168.1.5,100.64.0.9&port=47818&code=abcd-efgh&fp={fp} ")!;
        Assert.Equal("My PC", link.Name);
        Assert.Equal(["192.168.1.5", "100.64.0.9"], link.Hosts);
        Assert.Equal(47818, link.Port);
        Assert.Equal("ABCDEFGH", link.Code);
        Assert.Equal(fp.ToLowerInvariant(), link.Fingerprint);

        Assert.Null(PairingLink.Parse(null));
        Assert.Null(PairingLink.Parse("http://x/pair?hosts=a&port=1&code=A&fp=" + fp));
        Assert.Null(PairingLink.Parse($"darg://pair?hosts=a&port=1&code=A&fp={fp[..60]}"));
        Assert.Null(PairingLink.Parse($"darg://pair?port=1&code=A&fp={fp}"));
        Assert.Null(PairingLink.Parse($"darg://pair?hosts=a&port=1&fp={fp}"));
        Assert.Null(PairingLink.Parse($"darg://pair?hosts=a&port=0&code=A&fp={fp}"));
    }

    [Fact]
    public void A_connection_keeps_its_pin_and_the_old_usb_file_still_reads()
    {
        var dir = Directory.CreateTempSubdirectory("darg-conn-").FullName;
        try
        {
            var store = new ConnectionStore(Path.Combine(dir, "c.json"), Darg.Core.Platform.Adapters.DiskFileStore.Instance);
            var fp = new string('c', 64);
            store.Save(new Connection("https://10.0.0.2:47818", "tok", fp, "Desk"));
            var back = store.Load()!;
            Assert.Equal(new Connection("https://10.0.0.2:47818", "tok", fp, "Desk"), back);
            Assert.Equal("https://10.0.0.2:47818/api", back.ApiBase);

            File.WriteAllText(store.File, """{"address":"http://localhost:47817","token":"abc"}""");
            var usb = store.Load()!;
            Assert.False(usb.IsPinned);
            Assert.Equal("http://localhost:47817/api/abc", usb.ApiBase);

            store.Clear();
            Assert.Null(store.Load());
        }
        finally { Directory.Delete(dir, true); }
    }
}
