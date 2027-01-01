using System.Text.Json.Nodes;
using Avalonia.Controls;
using Avalonia.VisualTree;
using Darg.Mobile;
using Darg.Mobile.ViewModels;
using Darg.Mobile.Views;
using Avalonia.Headless.XUnit;
using Darg.Core;
using Darg.Desktop.ViewModels;

namespace Darg.Desktop.Tests;

public class SinceLookedTests
{
    static IFileStore Disk => Darg.Core.Platform.Adapters.DiskFileStore.Instance;

    const string Decision =
        "Dictate into the box.\n\n## Decision\n\n**Question:** Does dictation work for you?\n**Asked by:** agent x, 2026-11-23 00:00\n\n" +
        "- **Still fails** → back: say what the box showed.\n- **Works** (recommended) → done: words land in the box.\n\n" +
        "**Context:** a real microphone can't be tried from an agent.\n";

    static void WriteDoneReport(DargApp app, string card, string title)
    {
        var folder = app.Project.Reports!.Folder;
        Disk.CreateDirectory(folder);
        var now = app.Clock.GetLocalNow().DateTime;
        Disk.WriteAllText(Path.Combine(folder, $"{now:yyyyMMdd-HHmm}-{card}.md"),
            $"---\ncard: {card}\ntitle: {title}\nagent: 0000000000\ncommits: \nrepo: {app.Repo}\ndate: {now:yyyy-MM-dd HH:mm}\nread: false\n---\n\n" +
            "## Asked\n\nThe logo was cut off.\n\n## Done\n\nFixed the logo crop so it shows whole. Checked it in the app.\n\n## Left\n\nNone\n");
    }

    [AvaloniaFact]
    public async Task Catch_up_answers_what_landed_what_is_stuck_and_what_waits_from_the_reply_alone()
    {
        using var app = DargApp.Make();
        app.Card("voice mode", BoardStore.AttentionName, Decision);
        await app.Start();
        var claude = new MemoryClaude(app);
        WriteDoneReport(app, "PRO-0042", "Crop the logo");
        await app.Api("start-agent", new { project = "proj", prompt = "FAKE_ERROR break" });
        var failed = Assert.Single(app.Agents.Agents);
        await app.Until(() => failed.IsFailed, "the agent's turn to fail");

        var answer = (JsonObject)JsonNode.Parse(await app.Api("catch-up", new { project = "proj", since = app.Clock.GetLocalNow().DateTime.AddHours(-1).ToString("yyyy-MM-dd HH:mm") }))!;

        var landed = Assert.Single(answer["landed"]!.AsArray());
        Assert.Equal("PRO-0042", (string?)landed!["card"]);
        Assert.Equal("Fixed the logo crop so it shows whole.", (string?)landed["outcome"]);
        var stuck = Assert.Single(answer["stuck"]!.AsArray());
        Assert.Equal(failed.Id, (string?)stuck!["id"]);
        var need = Assert.Single(answer["needsYou"]!.AsArray());
        Assert.Equal("Does dictation work for you?", (string?)need!["title"]);
        Assert.Equal(["Works", "Still fails"], need["questions"]![0]!["options"]!.AsArray().Select(o => (string?)o!["label"]));
        Assert.StartsWith("Decide ", (string?)answer["next"]);
        var text = (string)answer["text"]!;
        Assert.Contains("Landed: PRO-0042", text);
        Assert.Contains("Stuck: ", text);
        Assert.Contains("Needs you: Proj: Does dictation work for you? [Works / Still fails]", text);
        Assert.Equal("", app.Crashes());
    }

    [AvaloniaFact]
    public async Task Catch_up_leaves_out_a_report_older_than_since_and_defaults_since()
    {
        using var app = DargApp.Make();
        await app.Start();
        WriteDoneReport(app, "PRO-0042", "Crop the logo");

        var later = (JsonObject)JsonNode.Parse(await app.Api("catch-up", new { project = "proj", since = app.Clock.GetLocalNow().DateTime.AddHours(1).ToString("yyyy-MM-dd HH:mm") }))!;
        Assert.Empty(later["landed"]!.AsArray());
        Assert.Equal("Nothing is waiting on you: pick the next card to work.", (string?)later["next"]);

        var defaulted = (JsonObject)JsonNode.Parse(await app.Api("catch-up", new { project = "proj" }))!;
        Assert.Single(defaulted["landed"]!.AsArray());
        await Assert.ThrowsAsync<InvalidOperationException>(() => app.Api("catch-up", new { since = "whenever" }));
    }

    [AvaloniaFact]
    public async Task The_phones_first_screen_shows_the_catch_up_and_keeps_when_it_was_opened()
    {
        using var app = DargApp.Make();
        await app.Start();
        WriteDoneReport(app, "PRO-0042", "Crop the logo");
        var parsed = Connection.ParseAddress(ArtifactHost.Server!.ApiUrl)!.Value;
        var store = new ConnectionStore(Path.Combine(app.Folder, "phone", "connection.json"), Disk);
        store.Save(new Connection(parsed.Address, parsed.Token!));

        var shell = new ShellViewModel(store);
        var window = new Window { Width = 412, Height = 1400, Content = new ShellView { DataContext = shell } };
        window.Show();
        var needs = Assert.IsType<NeedsYouViewModel>(shell.Page);
        await DargApp.Wait(() => needs.HasCatchUp, "the catch-up to show");

        Assert.Contains("Landed: PRO-0042", needs.CatchUp);
        await DargApp.Wait(() => window.GetVisualDescendants().OfType<SelectableTextBlock>().Any(t => t.IsEffectivelyVisible && t.Text!.Contains("Landed: PRO-0042")), "the catch-up to be drawn");
        Assert.NotNull(shell.Data.LoadSeen());
    }}
