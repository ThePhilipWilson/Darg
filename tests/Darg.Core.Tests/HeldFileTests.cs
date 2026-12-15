using Darg.Core.Platform.Adapters;
using Darg.Core;

namespace Darg.Core.Tests;

/// <summary>WOR-0392: a card write meets a file another process holds for a moment; it is tried again until it is free.</summary>
public class HeldFileTests : IDisposable
{
    readonly string _dir = Path.Combine(Path.GetTempPath(), "darg-heldfile-" + Guid.NewGuid().ToString("N"));
    string FilePath => Path.Combine(_dir, "card.md");

    public HeldFileTests() { Directory.CreateDirectory(_dir); File.WriteAllText(FilePath, "# Card\n"); }
    public void Dispose() { try { Directory.Delete(_dir, true); } catch (IOException) { } }

    [Fact]
    public void A_write_to_a_file_held_for_a_moment_lands_once_it_is_let_go()
    {
        // held as a board pass reading it holds it: reads go on, the write is refused
        var held = new FileStream(FilePath, FileMode.Open, FileAccess.Read, FileShare.Read);
        // let go on a thread of its own, not the pool: a full run on a loaded machine starves the pool, so a Task.Run
        // delay may not run inside the wait (WOR-0423); the wait is long because it only matters when the release is late
        var let = new Thread(() => { Thread.Sleep(400); held.Dispose(); }) { IsBackground = true };
        let.Start();

        HeldFile.Retry(() => QaNotes.Add(FilePath, "still fails", new DateTime(2026, 12, 7, 10, 0, 0), DiskFileStore.Instance), TimeSpan.FromSeconds(120));
        let.Join();

        var text = File.ReadAllText(FilePath);
        Assert.Contains("## QA notes", text);
        Assert.Single(System.Text.RegularExpressions.Regex.Matches(text, "still fails")); // written once, not once per try
    }

    [Fact]
    public void A_card_made_while_a_pass_holds_another_card_file_is_not_lost()
    {
        // WOR-0448: Create ranks the list, rewriting its other cards' files; a board pass reading one held it, so the make threw
        var board = Path.Combine(_dir, "board");
        Directory.CreateDirectory(Path.Combine(board, "items"));
        File.WriteAllText(Path.Combine(board, "board.json"), """{"columns":[{"id":"c1","name":"To Do"}],"prefix":"T","order":{}}""");
        // a card with no Rank yet: making another ranks the list as it shows, rewriting this file
        File.WriteAllText(Path.Combine(board, "items", "T-0001 - first card.md"),
            "# T-0001: first card\n\n- **Status:** Backlog\n- **Priority:**\n- **Type:** Task\n- **Labels:**\n- **Created:** 2026-11-16\n- **Done:**\n\n## Description\n\nAbout it.\n");
        var first = BoardStore.Load(DiskFileStore.Instance, board).AllCards.Single();
        var file = Directory.GetFiles(Path.Combine(board, "items"), "*.md").Single();
        var held = new FileStream(file, FileMode.Open, FileAccess.Read, FileShare.Read);
        var let = new Thread(() => { Thread.Sleep(400); held.Dispose(); }) { IsBackground = true };
        let.Start();

        var second = BoardStore.Create(DiskFileStore.Instance, board, "second card");
        let.Join();

        Assert.NotEqual(first.Id, second.Id);
        Assert.Equal(2, BoardStore.Load(DiskFileStore.Instance, board).AllCards.Count());
    }

    [Fact]
    public void A_file_still_held_after_the_wait_throws()
    {
        using var held = new FileStream(FilePath, FileMode.Open, FileAccess.ReadWrite, FileShare.None);
        Assert.ThrowsAny<IOException>(() => HeldFile.Retry(() => QaNotes.Add(FilePath, "x", DateTime.Now, DiskFileStore.Instance), TimeSpan.FromMilliseconds(300)));
    }

    [Fact]
    public void No_wait_tries_once()
    {
        var tries = 0;
        Assert.Throws<IOException>(() => HeldFile.Retry(() => { tries++; throw new IOException("in use"); }, TimeSpan.Zero));
        Assert.Equal(1, tries);
    }

    [Fact]
    public void A_missing_file_is_not_waited_on()
    {
        var tries = 0;
        Assert.Throws<FileNotFoundException>(() => HeldFile.Retry(() => { tries++; throw new FileNotFoundException("gone"); }, TimeSpan.FromSeconds(10)));
        Assert.Equal(1, tries);
    }
}
