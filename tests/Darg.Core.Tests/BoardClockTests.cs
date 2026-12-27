using Darg.Core;
using Microsoft.Extensions.Time.Testing;

namespace Darg.Core.Tests;

public sealed class BoardClockTests
{
    readonly MemoryFileStore _files = new();
    readonly FakeTimeProvider _time = new(new DateTimeOffset(2026, 12, 9, 10, 0, 0, TimeSpan.Zero));
    readonly string _folder;

    public BoardClockTests() =>
        _folder = BoardStore.CreateBoard(_files, Path.Combine(Path.GetTempPath(), "darg-mem-clock", "boards"), "Main", ["To Do", "In Progress", "Done"], "CLK");

    string TextOf(string id) => _files.ReadAllText(_files.Files(Path.Combine(_folder, "items")).Single(f => Path.GetFileName(f).StartsWith(id, StringComparison.Ordinal)));

    [Fact]
    public void A_card_made_and_moved_takes_its_dates_from_the_given_clock()
    {
        var card = BoardStore.Create(_files, _folder, "paint the sky", time: _time);
        Assert.Contains("- **Created:** " + _time.GetLocalNow().ToString("yyyy-MM-dd"), TextOf(card.Id));

        _time.Advance(TimeSpan.FromDays(3));
        var done = BoardStore.MoveToDone(_files, _folder, card.Id, _time);
        Assert.NotEqual(Board.Completed, done);
        var text = TextOf(card.Id);
        Assert.Contains("- **Done:** " + _time.GetLocalNow().ToString("yyyy-MM-dd"), text);
        Assert.Contains("- **Moved:** " + _time.GetLocalNow().ToString("yyyy-MM-dd"), text);
    }
}