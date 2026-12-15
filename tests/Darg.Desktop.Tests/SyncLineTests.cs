using System.Text.Json.Nodes;
using Avalonia.Controls;
using Avalonia;
using Ellipse = Avalonia.Controls.Shapes.Ellipse;
using Avalonia.Headless.XUnit;
using Avalonia.Input;
using Avalonia.VisualTree;
using Darg.Core;
using Darg.Desktop.ViewModels;
using Microsoft.Extensions.Time.Testing;

namespace Darg.Desktop.Tests;

/// <summary>AUT-0006: the footer's sync line says the project on screen's state after each kind of round, a project with a
/// conflict carries a <c>Warn</c> dot on its tab, and a click on the line opens the Sync section. Built on
/// <see cref="AutoSyncTests"/>' setup: the project's boards in a <c>.darg</c> on its <c>darg</c> branch, its GitHub origin
/// pointed by insteadOf at <see cref="Core.Tests.TwoMachines"/>' bare remote.</summary>
public class SyncLineTests
{
    /// <summary>A focus always syncs, and no round of the app's own runs (quiet time, timer) but those asked for (WOR-0368, as
    /// SyncPanelTests'): a quiet timer overdue after the Mac's round held the UI thread fires at once, its round in the
    /// focus round's way.</summary>
    static readonly (string, string)[] FocusSyncs = [("DARG_SYNC_GAP_MS", "0"), ("DARG_SYNC_QUIET_MS", "3600000"), ("DARG_SYNC_SECONDS", "3600")];

    static void AddOther(JsonObject json) =>
        json["projects"]!.AsArray().Add(new JsonObject { ["id"] = "other", ["name"] = "Other", ["color"] = "#7ab8e0" });

    internal static Button LineButton(DargApp app) => app.Window.GetVisualDescendants().OfType<Button>().Single(b => b.Name == "SyncLineButton");

    /// <summary>What the footer shows: the line's visible text block, as drawn (it changes only when the view model says so).</summary>
    internal static string Drawn(DargApp app)
    {
        var button = LineButton(app);
        if (!button.IsVisible) return "";
        return button.GetVisualDescendants().OfType<TextBlock>().Where(t => t.IsVisible).Select(t => t.Text ?? "").SingleOrDefault() ?? "";
    }

    static bool DrawnWarn(DargApp app) =>
        LineButton(app).GetVisualDescendants().OfType<TextBlock>().Single(t => t.IsVisible).Foreground is Avalonia.Media.ISolidColorBrush b
        && b.Color == ((Avalonia.Media.ISolidColorBrush)app.Window.FindResource("Warn")!).Color;

    /// <summary>A round for the project on screen, started as the window getting focus starts one, and waited for as long as
    /// git-bound work may take (WOR-0368: beside other suites a round took 45 s, and the 30 s wait ran out on it).</summary>
    static async Task Focus(AutoSyncTests.Setup s)
    {
        var rounds = s.Target.Rounds;
        var wasRunning = s.Target.Running;
        var at = DateTimeOffset.Now;
        s.App.Main.WindowActive = false;
        s.App.Main.WindowActive = true;
        var started = !wasRunning && s.Target.Running;
        await s.App.Until(() => s.Target.Rounds > rounds && !s.Target.Running, "the focus round to end", () =>
            $"focused at {at:HH:mm:ss.fff} with a round {(wasRunning ? "already running" : "not running")}, the focus {(started ? "started one" : "started none")}; " +
            $"now {s.Target.Rounds} rounds (was {rounds}), running {s.Target.Running}, the last ended {s.Target.LastEnded:HH:mm:ss.fff}: {s.Target.State?.Text}", DargApp.GitWorkSeconds);
        await DargApp.Settle();
    }

    [AvaloniaFact]
    public async Task Synced_says_how_long_ago_and_ticks()
    {
        using var app = DargApp.Make();
        var clock = new FakeTimeProvider(DateTimeOffset.Now);
        var timers = new FakeUiTimers();
        app.Services = app.Services with { Clock = clock, Timers = timers };
        using var s = await AutoSyncTests.Make(app, FocusSyncs);
        await s.Opened();
        await DargApp.Settle();

        Assert.Equal(SyncKind.Synced, s.Proj.LastSync?.Kind);
        Assert.Equal("synced just now", Drawn(app));
        Assert.False(DrawnWarn(app));
        app.Shot("sync-line-synced");

        // two minutes on: the line says so by itself, with nothing else changing
        // from when the round ended (stamped by the real clock, possibly long after the fake one was made), not from when the fake began
        clock.SetUtcNow(s.Proj.LastSync!.When + TimeSpan.FromMinutes(2) + TimeSpan.FromSeconds(5));
        timers.Fire();
        await app.Until(() => Drawn(app) == "synced 2 min ago", "the line to tick on to 2 min ago");
        app.Shot("sync-line-synced-2-min");
        Assert.Equal("", app.Crashes());
    }

    [AvaloniaFact]
    public async Task Offline_says_so_with_the_changes_waiting()
    {
        using var app = DargApp.Make();
        using var s = await AutoSyncTests.Make(app, FocusSyncs);
        await s.Opened();

        // the remote goes away, and a card moves here
        AutoSyncTests.Git(app.Repo, "config", "--unset-all", $"url.{s.Machines.Remote.Replace('\\', '/')}.insteadOf");
        AutoSyncTests.Git(app.Repo, "config", $"url.{System.IO.Path.Combine(app.Folder, "gone", "remote.git").Replace('\\', '/')}.insteadOf", AutoSyncTests.Origin);
        BoardStore.Move(DiskFileStore.Instance, s.PcBoard, s.Card.Id, s.Column("In Progress"));
        await Focus(s);

        Assert.Equal(SyncKind.Offline, s.Proj.LastSync?.Kind);
        Assert.Equal("offline · 1 change to push", Drawn(app));
        app.Shot("sync-line-offline");
        Assert.Equal("", app.Crashes());
    }

    [AvaloniaFact]
    public async Task A_refused_push_says_cant_push_and_why()
    {
        using var app = DargApp.Make();
        using var s = await AutoSyncTests.Make(app, FocusSyncs);
        await s.Opened();

        // the remote refuses every push from now on
        File.WriteAllText(System.IO.Path.Combine(s.Machines.Remote, "hooks", "pre-receive"), "#!/bin/sh\necho 'pushes are closed today' >&2\nexit 1\n");
        BoardStore.Move(DiskFileStore.Instance, s.PcBoard, s.Card.Id, s.Column("In Progress"));
        await Focus(s);

        Assert.Equal(SyncKind.CantPush, s.Proj.LastSync?.Kind);
        Assert.StartsWith("can't push: ", Drawn(app));
        app.Shot("sync-line-cant-push");
        Assert.Equal("", app.Crashes());
    }

    [AvaloniaFact]
    public async Task Changes_to_push_are_counted()
    {
        using var app = DargApp.Make();
        using var s = await AutoSyncTests.Make(app, FocusSyncs);
        await s.Opened();

        // no round in Core ends "to push" today (a pushed round is synced, a failed one offline or can't push), so a round of
        // the project's own folder that ends there stands in for one: what the line says is the point
        var folder = s.Target.Folder;
        app.Main.Sync.Add(new AutoSync.Target("proj", folder, DargRemote.Branch,
            () => (new SyncResult(new SyncState(SyncKind.ToPush, DateTimeOffset.Now, Ahead: 3), null, [], [], false), "")));
        app.Main.Sync.Poke("proj", AutoSync.Trigger.Asked);
        await app.Until(() => s.Proj.LastSync?.Kind == SyncKind.ToPush && !s.Proj.SyncRunning, "the round to end with changes to push");
        await DargApp.Settle();

        Assert.Equal("3 changes to push", Drawn(app));
        app.Shot("sync-line-to-push");
        Assert.Equal("", app.Crashes());
    }

    [AvaloniaFact]
    public async Task Syncing_shows_while_a_round_runs()
    {
        using var app = DargApp.Make();
        using var s = await AutoSyncTests.Make(app, FocusSyncs);
        await s.Opened();

        using var go = new ManualResetEventSlim();
        app.Main.Sync.Add(new AutoSync.Target("proj", s.Target.Folder, DargRemote.Branch, () =>
        {
            go.Wait(TimeSpan.FromSeconds(30));
            return (new SyncResult(new SyncState(SyncKind.Synced, DateTimeOffset.Now), null, [], [], false), "");
        }));
        app.Main.Sync.Poke("proj", AutoSync.Trigger.Asked);
        await app.Until(() => Drawn(app) == "syncing…", "the line to say syncing");
        app.Shot("sync-line-syncing");

        go.Set();
        await app.Until(() => Drawn(app) == "synced just now", "the line to say synced once the round ends");
        Assert.Equal("", app.Crashes());
    }

    [AvaloniaFact]
    public async Task A_conflict_is_in_the_warn_colour_dots_its_tab_and_a_click_opens_the_Sync_section()
    {
        using var app = DargApp.Make();
        using var s = await AutoSyncTests.Make(app, FocusSyncs, AddOther);
        app.Main.Selected = s.Proj;
        await s.Opened();
        await app.Until(() => !s.Target.Running, "any round to end", DargApp.GitWorkSeconds);

        // both machines change the same card: the Mac's goes first
        var card = s.CardFile;
        s.Machines.Mac.Write(card, s.Machines.Mac.Read(card)! + "\nChanged on the Mac.\n");
        AutoSyncTests.MacSyncs(s.Machines);
        s.Machines.Pc.Write(card, s.Machines.Pc.Read(card)! + "\nChanged on the PC.\n");
        await Focus(s);

        Assert.Equal(SyncKind.Conflict, s.Proj.LastSync?.Kind);
        Assert.Equal("1 conflict", Drawn(app));
        Assert.True(DrawnWarn(app), "the line in the Warn colour");
        app.Shot("sync-line-conflict");

        // another project on screen: the line says that one's sync (none), and the conflicted project's tab has the dot
        app.Main.Selected = app.Main.Projects.Single(p => p.Config.Id == "other");
        await DargApp.Settle();
        Assert.Equal("", Drawn(app));
        var tabs = app.Window.GetVisualDescendants().OfType<ListBoxItem>().Where(i => i.DataContext is ProjectViewModel).ToList();
        Ellipse Dot(string id) => tabs.Single(i => ((ProjectViewModel)i.DataContext!).Config.Id == id)
            .GetVisualDescendants().OfType<Ellipse>().Single(e => Avalonia.Automation.AutomationProperties.GetName(e) == "Sync conflict");
        Assert.True(Dot("proj").IsEffectivelyVisible, "the dot on the conflicted project's tab");
        Assert.False(Dot("other").IsEffectivelyVisible, "no dot on a project with no conflict");
        app.Shot("sync-line-tab-dot");

        // back to it, and a click on the line opens the Sync section, listing the conflict
        app.Main.Selected = s.Proj;
        await DargApp.Settle();
        Assert.NotEqual(Section.Sync, s.Proj.Section);
        var button = LineButton(app);
        var centre = button.TranslatePoint(new Avalonia.Point(button.Bounds.Width / 2, button.Bounds.Height / 2), app.Window)!.Value;
        Avalonia.Headless.HeadlessWindowExtensions.MouseDown(app.Window, centre, MouseButton.Left);
        Avalonia.Headless.HeadlessWindowExtensions.MouseUp(app.Window, centre, MouseButton.Left);
        await app.Until(() => s.Proj.Section == Section.Sync, "the Sync section to open");
        await app.Until(() => s.Proj.SyncPanel.Conflicts.Count == 1, "the conflict listed");
        Assert.Equal(card, s.Proj.SyncPanel.Conflicts[0].Path);
        Assert.True(s.Proj.ShowsSyncRail, "the Sync section's rail button while there's a conflict");
        await DargApp.Settle();
        app.Shot("sync-panel-from-the-footer");
        Assert.Equal("", app.Crashes());
    }

    [Theory]
    [InlineData(SyncKind.Synced, 0, 0, "", 0, "synced just now")]
    [InlineData(SyncKind.Synced, 0, 0, "", 2, "synced 2 min ago")]
    [InlineData(SyncKind.ToPush, 3, 0, "", 0, "3 changes to push")]
    [InlineData(SyncKind.Offline, 3, 0, "Could not resolve host", 0, "offline · 3 changes to push")]
    [InlineData(SyncKind.CantPush, 1, 0, "Authentication failed", 0, "can't push: Authentication failed")]
    [InlineData(SyncKind.Conflict, 0, 1, "", 0, "1 conflict")]
    [InlineData(SyncKind.Conflict, 0, 2, "", 0, "2 conflicts")]
    [InlineData(SyncKind.Off, 0, 0, "sync is switched off for this project", 0, "sync off")]
    [InlineData(SyncKind.NoRemote, 0, 0, "it pushes nowhere: GitHub didn't say whether it is public", 0, "not pushed: it pushes nowhere: GitHub didn't say whether it is public")]
    [InlineData(SyncKind.NoRemote, 0, 0, "", 0, "no remote")]
    public void The_line_says_each_state(SyncKind kind, int ahead, int conflicts, string reason, int minutesAgo, string text)
    {
        var now = DateTimeOffset.Now;
        var state = new SyncState(kind, now - TimeSpan.FromMinutes(minutesAgo) - TimeSpan.FromSeconds(minutesAgo > 0 ? 5 : 0), ahead, conflicts, reason);
        Assert.Equal(text, SyncLineViewModel.Words(state, false, now));
        Assert.Equal("syncing…", SyncLineViewModel.Words(state, true, now));
    }

    [Fact]
    public void Nothing_is_said_before_a_round()
    {
        Assert.Equal("", SyncLineViewModel.Words(null, false, DateTimeOffset.Now));
        Assert.Equal("synced just now · put back 2 deleted files",
            SyncLineViewModel.Words(new SyncState(SyncKind.Synced, DateTimeOffset.Now) { Restored = 2 }, false, DateTimeOffset.Now));
    }
}
