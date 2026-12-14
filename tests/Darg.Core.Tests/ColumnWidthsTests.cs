using Darg.Core;

namespace Darg.Core.Tests;

/// <summary>WOR-0257: a column's width, kept per list, and what a tile shows at its width.</summary>
public sealed class ColumnWidthsTests
{
    [Theory]
    [InlineData(0, TileDetail.Normal)]      // not laid out yet
    [InlineData(150, TileDetail.Compact)]
    [InlineData(199, TileDetail.Compact)]
    [InlineData(202, TileDetail.Normal)]    // a By state sub-column's tile stays as it was
    [InlineData(250, TileDetail.Normal)]    // a queue lane's
    [InlineData(272, TileDetail.Normal)]    // the usual column's
    [InlineData(379, TileDetail.Normal)]
    [InlineData(380, TileDetail.Full)]
    [InlineData(600, TileDetail.Full)]
    public void A_tiles_width_picks_how_much_it_shows(double width, TileDetail detail) =>
        Assert.Equal(detail, ColumnWidths.DetailFor(width));

    [Fact]
    public void The_narrowest_and_widest_columns_reach_both_ends()
    {
        // a column's tile is its width less its border and the list's margin (18 px)
        Assert.Equal(TileDetail.Compact, ColumnWidths.DetailFor(ColumnWidths.Min - 18));
        Assert.Equal(TileDetail.Normal, ColumnWidths.DetailFor(ColumnWidths.Default - 18));
        Assert.Equal(TileDetail.Full, ColumnWidths.DetailFor(ColumnWidths.Max - 18));
        Assert.Equal(ColumnWidths.Min, ColumnWidths.Clamp(20));
        Assert.Equal(ColumnWidths.Max, ColumnWidths.Clamp(5000));
        Assert.Equal(333, ColumnWidths.Clamp(332.6));
    }

    [Fact]
    public void Widths_are_kept_per_list_and_clamped_as_read()
    {
        var instance = Directory.CreateTempSubdirectory("wb-widths-").FullName;
        try
        {
            Assert.Empty(ColumnWidths.Load("p", DiskFileStore.Instance, instance));
            ColumnWidths.Save("p", new Dictionary<string, double> { ["Main/c1"] = 412.4, ["*/In Progress"] = 200 }, DiskFileStore.Instance, instance);
            var loaded = ColumnWidths.Load("p", DiskFileStore.Instance, instance);
            Assert.Equal(412, loaded["Main/c1"]);
            Assert.Equal(200, loaded["*/In Progress"]);
            Assert.Equal(2, loaded.Count);
            // a hand edit out of range comes back in it
            File.AppendAllLines(ColumnWidths.FileFor("p", instance), ["Main/c2\t9000", "junk line", "Main/c3\tabc"]);
            loaded = ColumnWidths.Load("p", DiskFileStore.Instance, instance);
            Assert.Equal(ColumnWidths.Max, loaded["Main/c2"]);
            Assert.Equal(3, loaded.Count);
            Assert.Equal(Path.GetDirectoryName(ColumnSorts.FileFor("p", instance)), Path.GetDirectoryName(ColumnWidths.FileFor("p", instance)));
        }
        finally { Directory.Delete(instance, true); }
    }

    [Fact]
    public void An_excerpt_is_the_descriptions_prose_without_its_marks()
    {
        var text = "## What\n\n**Philip** wants to `resize` columns.\n\n- see [the plan](docs/PLAN.md)\n- ![shot](C:/x.png)\n1. then this\n> quoted";
        Assert.Equal("What Philip wants to resize columns. see the plan then this quoted", TileText.Excerpt(text));
        Assert.Equal("", TileText.Excerpt("  \n "));
        Assert.Equal("", TileText.Excerpt(null));
        var cut = TileText.Excerpt(string.Join(" ", Enumerable.Repeat("word", 200)), 50);
        Assert.EndsWith("…", cut);
        Assert.True(cut.Length <= 51, cut);
        Assert.DoesNotContain("wor…", cut); // cut on a word
    }

    [Fact]
    public void How_long_a_card_has_sat_in_its_column()
    {
        var now = new DateTime(2026, 12, 1, 9, 0, 0);
        Assert.Equal("", TileText.InColumn(null, now));
        Assert.Equal("in this column since today", TileText.InColumn(now.AddHours(-2), now));
        Assert.Equal("in this column 1 day", TileText.InColumn(new DateTime(2026, 11, 30, 23, 0, 0), now));
        Assert.Equal("in this column 12 days", TileText.InColumn(new DateTime(2026, 11, 19), now));
    }
}
