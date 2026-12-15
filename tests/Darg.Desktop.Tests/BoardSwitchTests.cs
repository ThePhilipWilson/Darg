using System.Runtime.InteropServices;
using Avalonia.Controls;
using Avalonia.Headless.XUnit;
using Avalonia.Interactivity;
using Avalonia.Threading;
using Avalonia.VisualTree;
using Darg.Core;

namespace Darg.Desktop.Tests;

/// <summary>WOR-0195: switching between boards was really laggy. Every card of a column was a control, so a board of
/// 150 cards cost 1.5 to 2.5 s to take down and build up again (headless, Debug); the lists now virtualize, so only
/// the cards in view are drawn.
/// WOR-0355: the switch's bound was on wall-clock time, which a loaded suite can't meet (a test process waiting for a
/// core counts as switching), so it failed once in a full suite with nothing wrong. It now bounds what a switch means:
/// the cards it builds (counted as each loads) and the UI thread's own CPU time, which time spent waiting for a core
/// doesn't add to. Wall-clock is still written down, for reading.</summary>
public class BoardSwitchTests
{
    static int Drawn(DargApp app) => app.Window.GetVisualDescendants().OfType<Border>().Count(b => b.Classes.Contains("card"));

    /// <summary>Card tiles loaded since the test began: one built (or put back in the tree) by a switch counts once more.</summary>
    static int _built;
    static bool _hooked;

    static void CountBuilt()
    {
        if (_hooked) return;
        _hooked = true;
        Control.LoadedEvent.AddClassHandler<Border>((b, _) => { if (b.Classes.Contains("card")) _built++; }, RoutingStrategies.Direct);
    }

    [DllImport("kernel32.dll")] static extern IntPtr GetCurrentThread();
    [DllImport("kernel32.dll")] static extern bool GetThreadTimes(IntPtr thread, out long created, out long exited, out long kernel, out long user);

    /// <summary>The CPU time this thread (the UI thread, in the headless tests) has run, in ms; elsewhere than Windows,
    /// null, and the test bounds wall-clock instead.</summary>
    internal static double? ThreadCpuMs()
    {
        if (!OperatingSystem.IsWindows() || !GetThreadTimes(GetCurrentThread(), out _, out _, out var kernel, out var user)) return null;
        return (kernel + user) / 10_000.0;
    }

    [AvaloniaFact]
    public async Task A_big_board_draws_only_the_cards_in_view_and_switching_stays_quick()
    {
        using var app = DargApp.Make();
        var other = BoardStore.CreateBoard(DiskFileStore.Instance, app.Boards, "Other", DargApp.Columns, "O");
        foreach (var folder in new[] { app.BoardFolder, other })
        {
            var board = BoardStore.Load(DiskFileStore.Instance, folder);
            for (var i = 0; i < 150; i++)
            {
                var c = BoardStore.Create(DiskFileStore.Instance, folder, $"Card {i} on {Path.GetFileName(folder)}", "Some description text\n\n- **Where:** here\n- **Done when:** done");
                BoardStore.Move(DiskFileStore.Instance, folder, c.Id, i % 3 == 0 ? board.Columns.Last().Id : board.Columns.First().Id);
            }
        }
        CountBuilt();
        await app.Start();
        await app.Api("show", new { project = "proj", section = "Board" });
        var b = app.Board;
        Assert.Equal(150, b.Lists.Sum(l => l.Cards.Count)); // every card is still in the lists, for picking and counting
        Assert.True(Drawn(app) < 60, $"{Drawn(app)} cards were drawn out of 150");

        Assert.True(Dispatcher.UIThread.CheckAccess(), "the test runs on the UI thread, whose CPU time it reads");
        var wall = new List<long>();
        var cpu = new List<double?>();
        var built = new List<int>();
        for (var i = 0; i < 4; i++)
        {
            var sw = System.Diagnostics.Stopwatch.StartNew();
            var cpuBefore = ThreadCpuMs();
            var builtBefore = _built;
            b.PickBoard(b.SelectedBoard == "Main" ? "Other" : "Main", false);
            await DargApp.Settle(0);
            cpu.Add(ThreadCpuMs() - cpuBefore);
            built.Add(_built - builtBefore);
            wall.Add(sw.ElapsedMilliseconds);
        }
        var said = "switching: wall ms " + string.Join(", ", wall) + "; UI thread CPU ms " + string.Join(", ", cpu.Select(c => c?.ToString("0") ?? "?"))
            + "; cards built " + string.Join(", ", built);
        File.WriteAllText(Path.Combine(app.Folder, "switch.txt"), said);
        Assert.True(Drawn(app) < 60, $"{Drawn(app)} cards were drawn after switching");
        app.Shot("big-board");
        // A switch builds only the cards in view of the board it shows: unvirtualized lists build all 150 (100 in the first
        // list) every time, whatever the machine's load
        Assert.True(built.Max() < 60, said);
        // 1.6 to 2.5 s each before, nearly all of it the UI thread building cards; 0.16 to 0.5 s since. The first switch
        // builds the other board for the first time, so the bound is on the switches after it. CPU time, not wall-clock:
        // a loaded machine makes the thread wait for a core (1.9 s once, in a full suite), which isn't switching
        var spent = cpu.All(c => c is not null) ? cpu.Skip(1).Max()!.Value : wall.Skip(1).Max();
        Assert.True(spent < 1200, said);
    }
}
