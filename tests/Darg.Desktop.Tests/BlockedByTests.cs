using System.Text.Json.Nodes;
using Avalonia.Controls;
using Avalonia.Headless.XUnit;
using Avalonia.Media;
using Avalonia.VisualTree;
using Darg.Core;
using Darg.Desktop.ViewModels;

namespace Darg.Desktop.Tests;

public class BlockedByTests
{
    static IReadOnlyList<TextBlock> Chips(DargApp app, string id) => app.Window.GetVisualDescendants().OfType<TextBlock>()
        .Where(t => t.IsEffectivelyVisible && t.DataContext is BlockerState && t.FindAncestorOfType<Border>() is { } b && b.Classes.Contains("blocker")
                    && t.FindAncestorOfType<ItemsControl>()?.DataContext is CardViewModel c && c.Id == id).ToList();

    static IBrush? Theme(string key) => Avalonia.Application.Current!.TryGetResource(key, null, out var b) ? b as IBrush : null;
    static string Colour(IBrush? b) => b is ISolidColorBrush s ? s.Color.ToString() : "?";

    [AvaloniaFact]
    public async Task A_tile_names_its_open_blocker_until_it_reaches_QA()
    {
        using var app = DargApp.Make();
        var blocker = app.Card("remote api", "In Progress");
        var waits = app.Card("pairing in the phone app", "To Do");
        var free = app.Card("icon");
        BoardStore.SetBlockedBy(DiskFileStore.Instance, app.BoardFolder, waits.Id, [blocker.Id, "ZZ-0001"]);
        await app.Start();
        await app.Api("show", new { project = "proj", section = "Board" });

        var chips = Chips(app, waits.Id);
        Assert.Equal([$"waits on {blocker.Id}", "ZZ-0001: no such card"], chips.Select(t => t.Text));
        Assert.All(chips, t => Assert.Equal(Colour(Theme("Warn")), Colour(t.Foreground)));
        Assert.Contains("remote api", ToolTip.GetTip(chips[0].FindAncestorOfType<Border>()!) as string);
        Assert.Empty(Chips(app, free.Id));
        Assert.Empty(Chips(app, blocker.Id));
        app.Shot("blocked");

        var cards = JsonNode.Parse(await app.Api("cards", new { project = "proj" }))!.AsArray();
        var row = cards.Single(c => (string?)c!["id"] == waits.Id)!;
        Assert.True((bool)row["blocked"]!);
        Assert.Equal([blocker.Id, "ZZ-0001"], row["blockedBy"]!.AsArray().Select(b => (string?)b!["id"]));
        Assert.False((bool)row["blockedBy"]![1]!["found"]!);
        Assert.Equal([waits.Id], cards.Single(c => (string?)c!["id"] == blocker.Id)!["blocks"]!.AsArray().Select(b => (string?)b!["id"]));
        var boards = JsonNode.Parse(await app.Api("boards", new { project = "proj" }))!.AsArray();
        var onPhone = boards[0]!["lists"]!.AsArray().SelectMany(l => l!["cards"]!.AsArray()).Single(c => (string?)c!["id"] == waits.Id)!;
        Assert.Equal(blocker.Id, (string?)onPhone["blockedBy"]![0]!["id"]);
        var one = JsonNode.Parse(await app.Api("card", new { project = "proj", id = blocker.Id }))!;
        Assert.Equal(waits.Id, (string?)one["blocks"]![0]!["id"]);

        await app.Api("move-card", new { project = "proj", card = blocker.Id, column = "qa" });
        await app.Until(() => Chips(app, waits.Id).Count == 1, "the cleared blocker's chip to go");
        Assert.Equal("ZZ-0001: no such card", Chips(app, waits.Id).Single().Text);
        app.Shot("cleared");
    }

    [AvaloniaFact]
    public async Task A_blocker_on_another_board_clears_when_it_moves_there()
    {
        using var app = DargApp.Make();
        var phone = BoardStore.CreateBoard(DiskFileStore.Instance, app.Boards, "Phone", DargApp.Columns, "T");
        var scaffold = BoardStore.Create(DiskFileStore.Instance, phone, "scaffold");
        var waits = app.Card("board view", "To Do");
        BoardStore.SetBlockedBy(DiskFileStore.Instance, app.BoardFolder, waits.Id, [scaffold.Id]);
        await app.Start();
        await app.Api("show", new { project = "proj", section = "Board" });
        app.Board.SelectedBoard = "Main";
        await DargApp.Settle();
        Assert.Equal($"waits on {scaffold.Id}", Chips(app, waits.Id).Single().Text);

        BoardStore.Move(DiskFileStore.Instance, phone, scaffold.Id, Board.Completed);
        await app.Until(() => Chips(app, waits.Id).Count == 0, "the chip to go when the blocker on Phone is done");
    }

    [AvaloniaFact]
    public async Task Reloading_one_board_leaves_the_other_boards_card_files_alone()
    {
        using var app = DargApp.Make();
        var phone = BoardStore.CreateBoard(DiskFileStore.Instance, app.Boards, "Phone", DargApp.Columns, "T");
        var scaffold = BoardStore.Create(DiskFileStore.Instance, phone, "scaffold");
        var toDo = BoardStore.Load(DiskFileStore.Instance, phone).Columns.First(c => c.Name == "To Do").Id;
        BoardStore.Move(DiskFileStore.Instance, phone, scaffold.Id, toDo);
        var waits = app.Card("board view", "To Do");
        BoardStore.SetBlockedBy(DiskFileStore.Instance, app.BoardFolder, waits.Id, [scaffold.Id]);
        await app.Start();
        await app.Api("show", new { project = "proj", section = "Board" });
        app.Board.SelectedBoard = "Main";
        await app.Until(() => Chips(app, waits.Id).Select(t => t.Text).SequenceEqual([$"waits on {scaffold.Id}"]), "the chip naming the blocker on Phone");

        BoardStore.Move(DiskFileStore.Instance, phone, scaffold.Id, Board.Completed);
        app.Board.Reload();
        app.Board.Reload();
        Assert.False(app.Board.BlockIndex()[scaffold.Id].Done, "Main's reload read Phone's card files again");
        Assert.Equal([$"waits on {scaffold.Id}"], Chips(app, waits.Id).Select(t => t.Text));

        await app.Until(() => Chips(app, waits.Id).Count == 0, "the chip to go when the blocker on Phone is done");
        Assert.True(app.Board.BlockIndex()[scaffold.Id].Done);

        await app.Until(() => !app.Board.BlockersDirty, "the pass to take in the earlier changes");
        BoardStore.Move(DiskFileStore.Instance, phone, scaffold.Id, toDo);
        await app.Until(() => app.Board.BlockersDirty, "the watcher to see Phone change");
        Assert.True(app.Board.BlockIndex()[scaffold.Id].Done);
        Assert.Single(await app.Board.OpenBlockersFresh(app.Read(waits.Id)));
        Assert.False(app.Board.BlockIndex()[scaffold.Id].Done);
    }

    [AvaloniaFact]
    public async Task Work_ons_check_reads_no_board_folder_unless_the_watcher_saw_a_change()
    {
        using var app = DargApp.Make();
        var phone = BoardStore.CreateBoard(DiskFileStore.Instance, app.Boards, "Phone", DargApp.Columns, "T");
        var scaffold = BoardStore.Create(DiskFileStore.Instance, phone, "scaffold");
        var toDo = BoardStore.Load(DiskFileStore.Instance, phone).Columns.First(c => c.Name == "To Do").Id;
        BoardStore.Move(DiskFileStore.Instance, phone, scaffold.Id, toDo);
        var waits = app.Card("board view", "To Do");
        BoardStore.SetBlockedBy(DiskFileStore.Instance, app.BoardFolder, waits.Id, [scaffold.Id]);
        await app.Start();
        await app.Api("show", new { project = "proj", section = "Board" });
        app.Board.SelectedBoard = "Main";
        await app.Until(() => Chips(app, waits.Id).Count == 1 && !app.Board.BlockersDirty, "the boards read and the watcher quiet");

        var waited = app.Board.FreshWaits;
        for (var i = 0; i < 3; i++)
        {
            var check = app.Board.OpenBlockersFresh(app.Read(waits.Id));
            Assert.True(check.IsCompleted, "the check waited with nothing changed");
            Assert.Single(check.Result);
        }
        Assert.Equal(waited, app.Board.FreshWaits);

        BoardStore.Move(DiskFileStore.Instance, phone, scaffold.Id, Board.Completed);
        using var reads = UiReads(phone);
        await app.Until(() => app.Board.BlockersDirty, "the watcher to see Phone change");
        Assert.Empty(await app.Board.OpenBlockersFresh(app.Read(waits.Id)));
        Assert.True(app.Board.BlockIndex()[scaffold.Id].Done);
        Assert.Equal(waited + 1, app.Board.FreshWaits);
        Assert.Equal(0, reads.OnUi);
        Assert.True(reads.OffUi > 0, "the pass read Phone");
    }

    [AvaloniaFact]
    public async Task Work_All_after_a_change_waits_for_a_pass_read_off_the_UI_thread()
    {
        using var app = DargApp.Make();
        var phone = BoardStore.CreateBoard(DiskFileStore.Instance, app.Boards, "Phone", DargApp.Columns, "T");
        var scaffold = BoardStore.Create(DiskFileStore.Instance, phone, "scaffold");
        BoardStore.Move(DiskFileStore.Instance, phone, scaffold.Id, BoardStore.Load(DiskFileStore.Instance, phone).Columns.First(c => c.Name == "In Progress").Id);
        var waits = app.Card("board view", "To Do");
        var free = app.Card("icon", "To Do");
        BoardStore.SetBlockedBy(DiskFileStore.Instance, app.BoardFolder, waits.Id, [scaffold.Id]);
        await app.Start();
        await app.Api("show", new { project = "proj", section = "Board" });
        app.Board.SelectedBoard = "Main";
        await app.Until(() => Chips(app, waits.Id).Count == 1 && !app.Board.BlockersDirty, "the boards read and the watcher quiet");
        var waited = app.Board.FreshWaits;

        BoardStore.Move(DiskFileStore.Instance, phone, scaffold.Id, Board.Completed);
        using var reads = UiReads(phone);
        await app.Until(() => app.Board.BlockersDirty, "the watcher to see Phone change");
        var said = await app.Api("work-all", new { project = "proj" });

        Assert.Equal(waited + 1, app.Board.FreshWaits);
        Assert.Equal(0, reads.OnUi);
        Assert.True(reads.OffUi > 0, "the pass read Phone");
        Assert.Contains("Started work on 2 cards", said);
        await app.Until(() => app.Agents.Agents.Any(a => a.CardId == waits.Id) && app.Agents.Agents.Any(a => a.CardId == free.Id), "both cards started");
        Assert.Equal("", app.Crashes());
    }

    static BoardReads UiReads(string folder) => new(folder);

    sealed class BoardReads : IDisposable
    {
        readonly string _folder;
        int _onUi, _offUi;
        public int OnUi => Volatile.Read(ref _onUi);
        public int OffUi => Volatile.Read(ref _offUi);
        public BoardReads(string folder) { _folder = Trim(folder); FileReads.Reading += Seen; }
        static string Trim(string f) => Path.GetFullPath(f).TrimEnd('\\', '/');
        void Seen(string what, string folder)
        {
            if (what != "board" || !string.Equals(Trim(folder), _folder, StringComparison.OrdinalIgnoreCase)) return;
            if (Avalonia.Threading.Dispatcher.UIThread.CheckAccess()) Interlocked.Increment(ref _onUi);
            else Interlocked.Increment(ref _offUi);
        }
        public void Dispose() => FileReads.Reading -= Seen;
    }

    [AvaloniaFact]
    public async Task Work_on_sees_a_blocker_moved_straight_before_it_with_no_watcher_event()
    {
        using var app = DargApp.Make();
        var phone = BoardStore.CreateBoard(DiskFileStore.Instance, app.Boards, "Phone", DargApp.Columns, "T");
        var scaffold = BoardStore.Create(DiskFileStore.Instance, phone, "scaffold");
        BoardStore.Move(DiskFileStore.Instance, phone, scaffold.Id, Board.Completed);
        var waits = app.Card("board view", "To Do");
        BoardStore.SetBlockedBy(DiskFileStore.Instance, app.BoardFolder, waits.Id, [scaffold.Id]);
        await app.Start();
        await app.Api("show", new { project = "proj", section = "Board" });
        app.Board.SelectedBoard = "Main";
        await app.Until(() => app.Board.BlockIndex().TryGetValue(scaffold.Id, out var s) && s.Done && !app.Board.BlockersDirty,
            "the boards read and the watcher quiet");
        var waits0 = app.Board.FreshWaits;
        var rechecks = app.Board.FreshRechecks;

        SetStatus(phone, scaffold.Id, "To Do");
        Assert.False(app.Board.BlockersDirty);
        var refused = await Assert.ThrowsAsync<InvalidOperationException>(() => app.Api("work-on", new { project = "proj", card = waits.Id }));
        Assert.Contains(scaffold.Id, refused.Message);
        Assert.Null(app.Agents.ForCard(waits.Id));

        SetStatus(phone, scaffold.Id, "Completed");
        Assert.Contains("Started", await app.Api("work-on", new { project = "proj", card = waits.Id }));

        Assert.Equal(waits0, app.Board.FreshWaits);
        Assert.True(app.Board.FreshRechecks >= rechecks + 2, $"rechecks {app.Board.FreshRechecks - rechecks}");
    }

    static void SetStatus(string board, string id, string status)
    {
        var file = Directory.GetFiles(Path.Combine(board, "items"), id + " - *.md").Single();
        var text = File.ReadAllText(file);
        var now = System.Text.RegularExpressions.Regex.Replace(text, @"^- \*\*Status:\*\*.*$", $"- **Status:** {status}",
            System.Text.RegularExpressions.RegexOptions.Multiline);
        Assert.NotEqual(text, now);
        File.WriteAllText(file, now);
    }

    [AvaloniaFact]
    public async Task The_panel_lists_both_ways_as_links_and_edits_Blocked_by()
    {
        using var app = DargApp.Make();
        var api = app.Card("remote api", "In Progress");
        var scaffold = app.Card("scaffold", "QA Ready");
        var waits = app.Card("pairing", "To Do");
        BoardStore.SetBlockedBy(DiskFileStore.Instance, app.BoardFolder, waits.Id, [api.Id]);
        await app.Start();
        await app.Api("show", new { project = "proj", section = "Board" });

        CardViewModel Vm(string id) => app.Board.Rows.SelectMany(r => r.Lists).SelectMany(l => l.Cards).First(c => c.Id == id);
        app.Board.Open(Vm(waits.Id));
        await DargApp.Settle();
        var editor = app.Board.Editor!;
        Assert.Equal(api.Id, editor.BlockedByText);
        Assert.Contains($"{api.Id}: remote api (In Progress", editor.BlockedByLinks.Single().Text);
        Assert.True(editor.BlockedByLinks.Single().IsOpen);
        Assert.Contains(app.Window.GetVisualDescendants().OfType<TextBlock>(), t => t.IsEffectivelyVisible && t.Text?.StartsWith($"Blocked by {api.Id}: remote api") == true);
        app.Shot("panel");

        editor.BlockedByText = $"{api.Id}, {scaffold.Id.ToLowerInvariant()}";
        editor.SaveCommand.Execute(null);
        Assert.Equal([api.Id, scaffold.Id], app.Read(waits.Id).BlockedBy);
        await app.Until(() => Chips(app, waits.Id).Count == 1, "the tile to show the open blocker (scaffold is in QA, so cleared)");
        Assert.Equal($"waits on {api.Id}", Chips(app, waits.Id).Single().Text);

        app.Board.Open(Vm(waits.Id));
        await DargApp.Settle();
        app.Board.Editor!.BlockedByText = waits.Id;
        app.Board.Editor.SaveCommand.Execute(null);
        Assert.Contains("can't wait on itself", app.Board.Editor!.Error);
        Assert.Equal([api.Id, scaffold.Id], app.Read(waits.Id).BlockedBy);
        app.Board.Editor.CancelCommand.Execute(null);

        app.Board.Open(Vm(api.Id));
        await DargApp.Settle();
        var link = app.Board.Editor!.BlocksLinks.Single();
        Assert.Equal(waits.Id, link.Id);
        Assert.Contains("waiting on this", link.Text);
        link.Open.Execute(null);
        await DargApp.Settle();
        Assert.Equal(waits.Id, app.Board.Editor!.CardId);
    }
}
