using System.Diagnostics;
using System.Text.Json;
using System.Text.Json.Nodes;
using Avalonia.Headless.XUnit;
using Avalonia.Threading;
using Darg.Core;
using Darg.Desktop.ViewModels;

namespace Darg.Desktop.Tests;

/// <summary>WOR-0340: on 2026-12-05 an 86 s stall's stack was the API's cards command reading every board on the UI thread
/// (MainViewModel.Cards → CardIndex.Read → BoardStore.Load) while the disk was busy, and Fettle called it 54 times in that
/// log. Now cards, card and boards take only the project and its agents on the UI thread and read the boards on a pool
/// thread. Here every board read is slowed to 600 ms (as a busy disk makes it): the UI thread is never held past 200 ms
/// while each command runs, each still answers with the cards and the agent on them, and no board is read on the UI thread.</summary>
public class CardsOffUiTests
{
    const int SlowMs = 600;

    [AvaloniaFact]
    public async Task Cards_card_and_boards_read_the_boards_off_the_UI_thread()
    {
        Environment.SetEnvironmentVariable("FAKE_SECONDS", "30");
        try
        {
            using var app = DargApp.Make();
            var busy = app.Card("draw the logo", "To Do");
            var other = app.Card("write the footer", "To Do");
            BoardStore.CreateBoard(DiskFileStore.Instance, app.Boards, "Phone", DargApp.Columns, "T");
            await app.Start();
            await app.Api("work-on", new { project = "proj", card = busy.Id });
            var agent = app.Agents.ForCard(busy.Id)!;
            await DargApp.Settle(300);

            using var slow = new SlowBoards(app.Boards);
            var (cards, heldCards) = await Held(app, "cards", new { project = "proj" });
            var rows = JsonNode.Parse(cards)!.AsArray();
            Assert.Equal([busy.Id, other.Id], rows.Select(r => (string)r!["id"]!).Order().ToArray());
            Assert.Equal(agent.Id, (string)rows.Single(r => (string)r!["id"]! == busy.Id)!["agent"]!["id"]!);
            Assert.Null(rows.Single(r => (string)r!["id"]! == other.Id)!["agent"]);

            var (card, heldCard) = await Held(app, "card", new { project = "proj", id = busy.Id });
            Assert.Equal(agent.Id, (string)JsonNode.Parse(card)!["agents"]![0]!["id"]!);

            var (boards, heldBoards) = await Held(app, "boards", new { project = "proj" });
            Assert.Contains(busy.Id, boards);

            Assert.True(heldCards < 200, $"cards held the UI thread {heldCards} ms");
            Assert.True(heldCard < 200, $"card held the UI thread {heldCard} ms");
            Assert.True(heldBoards < 200, $"boards held the UI thread {heldBoards} ms");
            Assert.Equal(0, slow.OnUi);
            Assert.True(slow.OffUi > 0, "the boards were read, off the UI thread");
            Assert.Equal("", app.Crashes());
        }
        finally { Environment.SetEnvironmentVariable("FAKE_SECONDS", Sandbox.FakeSeconds); } // unset, fake claude turns run 60 s (WOR-0396)
    }

    /// <summary>Runs an API command and, while it runs, the UI thread's queued work a batch at a time: the answer, and the
    /// longest a batch held the UI thread.</summary>
    static async Task<(string Body, long HeldMs)> Held(DargApp app, string command, object args)
    {
        var server = ArtifactHost.Server ?? throw new InvalidOperationException("The API didn't start.");
        var call = server.Api.Call(command, ApiArgs.Parse(JsonSerializer.Serialize(args)));
        long held = 0;
        var watch = new Stopwatch();
        var end = DateTime.UtcNow.AddSeconds(60);
        while (!call.IsCompleted && DateTime.UtcNow < end)
        {
            watch.Restart();
            Dispatcher.UIThread.RunJobs();
            held = Math.Max(held, watch.ElapsedMilliseconds);
            await Task.Delay(5);
        }
        var (status, body) = await call;
        Assert.True(status == 200, $"{command}: {status} {body}");
        return (body, held);
    }

    /// <summary>Slows every read of a board under the boards folder, counting those on the UI thread and off it.</summary>
    sealed class SlowBoards : IDisposable
    {
        readonly string _boards;
        int _onUi, _offUi;
        public int OnUi => Volatile.Read(ref _onUi);
        public int OffUi => Volatile.Read(ref _offUi);
        public SlowBoards(string boards) { _boards = Path.GetFullPath(boards).TrimEnd('\\', '/'); FileReads.Reading += Seen; }
        void Seen(string what, string folder)
        {
            if (what != "board") return;
            var parent = Path.GetDirectoryName(Path.GetFullPath(folder).TrimEnd('\\', '/'));
            if (!string.Equals(parent, _boards, StringComparison.OrdinalIgnoreCase)) return;
            if (Dispatcher.UIThread.CheckAccess()) Interlocked.Increment(ref _onUi);
            else Interlocked.Increment(ref _offUi);
            Thread.Sleep(SlowMs);
        }
        public void Dispose() => FileReads.Reading -= Seen;
    }
}
