using System.Runtime.InteropServices;
using Avalonia.Controls;
using Avalonia.Headless.XUnit;
using Avalonia.Interactivity;
using Avalonia.Threading;
using Avalonia.VisualTree;
using Darg.Core;

namespace Darg.Desktop.Tests;

public class BoardSwitchTests
{
    static int Drawn(DargApp app) => app.Window.GetVisualDescendants().OfType<Border>().Count(b => b.Classes.Contains("card"));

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
        Assert.Equal(150, b.Lists.Sum(l => l.Cards.Count));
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
        Assert.True(built.Max() < 60, said);
        var spent = cpu.All(c => c is not null) ? cpu.Skip(1).Max()!.Value : wall.Skip(1).Max();
        Assert.True(spent < 1200, said);
    }
}
