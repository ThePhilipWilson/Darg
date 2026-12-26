using Microsoft.Extensions.Time.Testing;

namespace Darg.Core.Tests;

public sealed class ClockParameterTests
{
    static FakeTimeProvider At(int hour)
    {
        var t = new FakeTimeProvider(new DateTimeOffset(2026, 3, 4, hour, 5, 6, TimeSpan.Zero));
        t.SetLocalTimeZone(TimeZoneInfo.Utc);
        return t;
    }

    [Fact]
    public void A_note_id_takes_the_given_clock()
    {
        Assert.StartsWith("20260304-070506-", NoteStore.NewId(At(7)));
    }

    [Fact]
    public void A_report_stamp_takes_the_given_clock()
    {
        var card = new Card("ABC-0001", "t", "To Do", "", "", [], "", "");
        var text = ReportStore.Rules("/r", card, null, null, null, At(9));
        Assert.Contains("20260304-0905-ABC-0001", text);
        Assert.Contains("date: 2026-03-04", text);
    }

    [Fact]
    public void A_delete_mark_ages_out_by_the_given_clock()
    {
        var clock = At(1);
        var path = Path.Combine(Path.GetTempPath(), "clock-seam-" + Guid.NewGuid().ToString("N"), "x.md");
        DargSync.Deleting([path], clock);
        Assert.True(DargSync.MadeByDarg(path, clock));
        clock.Advance(DargSync.MarkKept + TimeSpan.FromMinutes(1));
        Assert.False(DargSync.MadeByDarg(path, clock));
    }
}

