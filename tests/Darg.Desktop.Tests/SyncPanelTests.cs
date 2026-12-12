using Avalonia;
using Avalonia.Controls;
using Avalonia.Headless.XUnit;
using Avalonia.Input;
using Avalonia.VisualTree;
using Darg.Core;
using Darg.Desktop.ViewModels;

namespace Darg.Desktop.Tests;

/// <summary>AUT-0007: the Sync panel lists a conflict as the thing it is, shows both versions side by side with the
/// differing lines marked, settles it from there (keep one machine's, or edit by hand and Done), each settling starting a
/// round that leaves both clones with one file and no <c>.mine</c>, and lists the last syncs on this machine. Built on
/// <see cref="AutoSyncTests"/>' setup, with <see cref="Core.Tests.TwoMachines"/> playing the Mac.</summary>
public class SyncPanelTests
{
    /// <summary>A focus always syncs, and no round of the app's own runs (quiet time, timer) but those asked for (WOR-0368):
    /// the Mac's round runs on the test's thread, the app's UI thread, so a quiet timer from what the app wrote at start is
    /// overdue when it ends and fires at once, and its round, not the test's, is the one running.</summary>
    static readonly (string, string)[] FocusSyncs = [("DARG_SYNC_GAP_MS", "0"), ("DARG_SYNC_QUIET_MS", "3600000"), ("DARG_SYNC_SECONDS", "3600")];

    /// <summary>Both machines change the setup's card, the Mac first; a focus round here meets the conflict.</summary>
    static async Task<(string Mac, string Pc)> Conflict(AutoSyncTests.Setup s)
    {
        await s.Opened();
        await s.App.Until(() => !s.Target.Running, "any round to end", DargApp.GitWorkSeconds);
        var card = s.CardFile;
        var mac = s.Machines.Mac.Read(card)! + "\nChanged on the Mac.\n";
        s.Machines.Mac.Write(card, mac);
        AutoSyncTests.MacSyncs(s.Machines);
        var pc = s.Machines.Pc.Read(card)! + "\nChanged on the PC.\n";
        s.Machines.Pc.Write(card, pc);

        // a round asked for, as settling asks: a focus is dropped while a round runs, and a change round the watcher started
        // before the write above can end having found nothing to commit, so the focus round never came under load
        Assert.NotNull(s.Proj.SyncRoundNow);
        s.Proj.SyncRoundNow!();
        await s.App.Until(() => s.Proj.LastSync?.Kind == SyncKind.Conflict && !s.Target.Running, "a round to meet the conflict", DargApp.GitWorkSeconds);
        return (mac, pc);
    }

    static void Click(DargApp app, Control c)
    {
        var centre = c.TranslatePoint(new Avalonia.Point(c.Bounds.Width / 2, c.Bounds.Height / 2), app.Window)!.Value;
        Avalonia.Headless.HeadlessWindowExtensions.MouseDown(app.Window, centre, MouseButton.Left);
        Avalonia.Headless.HeadlessWindowExtensions.MouseUp(app.Window, centre, MouseButton.Left);
    }

    static T Named<T>(DargApp app, string name) where T : Control =>
        app.Window.GetVisualDescendants().OfType<T>().Single(c => c.Name == name && c.IsEffectivelyVisible);

    /// <summary>The texts drawn in the side-by-side versions, by column (0 left, 2 right).</summary>
    static List<string> Column(DargApp app, int column) =>
        Named<ItemsControl>(app, "Versions").GetVisualDescendants().OfType<Border>()
            .Where(b => b.Classes.Contains("diffcell") && Grid.GetColumn(b) == column)
            .Select(b => b.GetVisualDescendants().OfType<SelectableTextBlock>().Single().Text ?? "").ToList();

    static List<Border> Marked(DargApp app) =>
        Named<ItemsControl>(app, "Versions").GetVisualDescendants().OfType<Border>().Where(b => b.Classes.Contains("marked")).ToList();

    static List<string> MineFiles(string darg) =>
        Directory.EnumerateFiles(darg, "*", SearchOption.AllDirectories).Where(f => !f.Contains($"{Path.DirectorySeparatorChar}.git")).Where(f => MineCopy.Is(f)).ToList();

    [AvaloniaFact]
    public async Task A_card_conflict_shows_side_by_side_and_keeping_the_Macs_settles_it_on_both_machines()
    {
        using var app = DargApp.Make();
        using var s = await AutoSyncTests.Make(app, FocusSyncs);
        var (mac, pc) = await Conflict(s);

        s.Proj.OpenCommand.Execute(nameof(Section.Sync));
        var panel = s.Proj.SyncPanel;
        await app.Until(() => panel.Conflicts.Count == 1, "the conflict listed", DargApp.GitWorkSeconds);
        var row = panel.Conflicts[0];
        Assert.Equal($"card {s.Card.Id} {s.Card.Title}", row.Thing);
        Assert.Equal("Keep the Mac's", row.KeepLeftText);
        Assert.Equal("Keep the PC's", row.KeepRightText);
        Assert.Contains("the Mac", row.What);
        Assert.Contains("the PC", row.What);
        await DargApp.Settle();

        // listed by what it is: the row's button names the card
        var listed = app.Window.GetVisualDescendants().OfType<Button>().Single(b => b.IsEffectivelyVisible && ReferenceEquals(b.DataContext, row));
        Assert.Contains(listed.GetVisualDescendants().OfType<TextBlock>(), t => t.Text == $"card {s.Card.Id} {s.Card.Title}");
        Click(app, listed);
        await app.Until(() => panel.Opened == row, "the conflict opened", DargApp.GitWorkSeconds);
        await DargApp.Settle();

        // both versions side by side, the differing line marked on each side
        var left = Column(app, 0);
        var right = Column(app, 2);
        Assert.Contains("Changed on the Mac.", left);
        Assert.DoesNotContain("Changed on the PC.", left);
        Assert.Contains("Changed on the PC.", right);
        Assert.DoesNotContain("Changed on the Mac.", right);
        Assert.Contains($"# {s.Card.Id}: {s.Card.Title}", left); // the lines both share are there too, unmarked
        Assert.NotEmpty(Marked(app));
        Assert.All(Marked(app), b => Assert.Contains(b.GetVisualDescendants().OfType<SelectableTextBlock>().Single().Text ?? "",
            new[] { "Changed on the Mac.", "Changed on the PC." }));
        app.Shot("sync-panel-side-by-side");

        // Keep the Mac's: one card file with the Mac's text, no .mine, and a round that takes it to the remote
        var keep = Named<Button>(app, "KeepLeft");
        Assert.Equal("Keep the Mac's", keep.Content);
        var rounds = s.Target.Rounds;
        Click(app, keep);
        await app.Until(() => s.Target.Rounds > rounds && !s.Target.Running && s.Proj.LastSync?.Kind == SyncKind.Synced, "the round after settling to end synced", DargApp.GitWorkSeconds);
        await DargApp.Settle();
        Assert.Equal("synced just now", SyncLineTests.Drawn(app));
        await app.Until(() => panel.Said.Contains("Pushed"), "the panel to say the settling was pushed", DargApp.GitWorkSeconds);
        Assert.StartsWith($"Kept the Mac's version of card {s.Card.Id} {s.Card.Title}.", panel.Said);
        Assert.Empty(panel.Conflicts);
        Assert.False(s.Proj.HasSyncConflict);

        AutoSyncTests.MacSyncs(s.Machines);
        foreach (var side in new[] { s.Machines.Pc, s.Machines.Mac })
        {
            Assert.Equal(mac.Replace("\r\n", "\n"), side.Read(s.CardFile)!.Replace("\r\n", "\n"));
            Assert.Empty(MineFiles(side.Darg));
            Assert.Single(Directory.GetFiles(Path.GetDirectoryName(side.PathOf(s.CardFile))!), f => Path.GetFileName(f).StartsWith(s.Card.Id, StringComparison.Ordinal));
            Assert.Empty(SyncConflicts.List(side.Darg));
        }
        Assert.Null(s.Machines.OnRemote(SyncConflicts.MineName(s.CardFile)));

        // the last syncs on this machine: the one that met the conflict, and the one after settling
        await app.Until(() => panel.History.Any(h => h.Entry.Met == 1) && panel.History[0].Entry is { Met: 0, Pushed: true }, "the last syncs listed", DargApp.GitWorkSeconds);
        Assert.Contains("1 conflict met", panel.History.Single(h => h.Entry.Met == 1).Line);
        Assert.StartsWith("in: 1 card · ", panel.History.Single(h => h.Entry.Met == 1).Line); // not the record and copy written here
        Assert.StartsWith("out: ", panel.History[0].Line);
        Assert.True(File.Exists(SyncHistory.FileFor("proj", app.Home)));
        await DargApp.Settle();
        app.Shot("sync-panel-settled");
        Assert.Equal("", app.Crashes());
    }

    [AvaloniaFact]
    public async Task Edit_then_Done_keeps_what_was_typed_and_settles_it()
    {
        using var app = DargApp.Make();
        using var s = await AutoSyncTests.Make(app, FocusSyncs);
        var (mac, _) = await Conflict(s);

        s.Proj.OpenCommand.Execute(nameof(Section.Sync));
        var panel = s.Proj.SyncPanel;
        await app.Until(() => panel.Conflicts.Count == 1, "the conflict listed", DargApp.GitWorkSeconds);
        panel.OpenCommand.Execute(panel.Conflicts[0]);
        await DargApp.Settle();
        Click(app, app.Window.GetVisualDescendants().OfType<Button>().Single(b => b.IsEffectivelyVisible && Equals(b.Content, "✎ Edit")));
        await app.Until(() => panel.Editing, "the hand merge open", DargApp.GitWorkSeconds);
        await DargApp.Settle();

        // the file in a box, the Mac's version in it; the PC's beside it
        var box = Named<TextBox>(app, "EditBox");
        Assert.Contains("Changed on the Mac.", box.Text);
        Assert.Contains(app.Window.GetVisualDescendants().OfType<SelectableTextBlock>(), t => t.IsEffectivelyVisible && (t.Text ?? "").Contains("Changed on the PC."));
        var merged = mac.Replace("\r\n", "\n").Replace("Changed on the Mac.", "Changed on the Mac.\nChanged on the PC.");
        box.Text = merged;
        app.Shot("sync-panel-edit");

        var rounds = s.Target.Rounds;
        Click(app, app.Window.GetVisualDescendants().OfType<Button>().Single(b => b.IsEffectivelyVisible && Equals(b.Content, "✓ Done")));
        await app.Until(() => s.Target.Rounds > rounds && !s.Target.Running && s.Proj.LastSync?.Kind == SyncKind.Synced, "the round after Done to end synced", DargApp.GitWorkSeconds);

        AutoSyncTests.MacSyncs(s.Machines);
        foreach (var side in new[] { s.Machines.Pc, s.Machines.Mac })
        {
            Assert.Equal(merged, side.Read(s.CardFile)!.Replace("\r\n", "\n"));
            Assert.Empty(MineFiles(side.Darg));
            Assert.Empty(SyncConflicts.List(side.Darg));
        }
        Assert.Equal("", app.Crashes());
    }
}
