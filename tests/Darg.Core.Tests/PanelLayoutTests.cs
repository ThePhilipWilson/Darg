using Darg.Core.Platform;

namespace Darg.Core.Tests;

public class PanelLayoutTests
{
    const string Instance = @"C:\instance";

    [Fact]
    public void A_layout_saved_is_read_back_by_the_next_run()
    {
        var files = new MemoryFileStore();
        var first = new PanelLayout(files, Instance);
        first.Set("agents", new PanelState(Size: 360, Flipped: true));
        first.Set("fettle-bubble", new PanelState(X: -40, Y: 12));
        Assert.True(first.Save());

        var second = new PanelLayout(files, Instance);
        Assert.Equal(new PanelState(360, true), second.Get("agents"));
        Assert.Equal(-40, second.Get("fettle-bubble").X);
        Assert.Equal(12, second.Get("fettle-bubble").Y);
    }

    [Fact]
    public void A_page_never_dragged_has_no_layout()
    {
        var layout = new PanelLayout(new MemoryFileStore(), Instance);
        Assert.Equal(new PanelState(), layout.Get("docs"));
    }

    [Theory]
    [InlineData("not json at all")]
    [InlineData("[1, 2, 3]")]
    [InlineData("{\"agents\": 7}")]
    [InlineData("")]
    public void A_damaged_file_gives_every_page_its_own_layout(string text)
    {
        var files = new MemoryFileStore().With(PanelLayout.FilePath(Instance), text);
        Assert.Equal(new PanelState(), new PanelLayout(files, Instance).Get("agents"));
    }

    [Theory]
    [InlineData(0)]
    [InlineData(-300)]
    [InlineData(5)]
    [InlineData(99999)]
    [InlineData(double.NaN)]
    public void A_width_no_pane_could_have_is_dropped_so_it_can_not_hide_a_pane(double size)
    {
        var layout = new PanelLayout(new MemoryFileStore(), Instance);
        layout.Set("agents", new PanelState(Size: size, Flipped: true));
        Assert.Null(layout.Get("agents").Size);
        Assert.True(layout.Get("agents").Flipped);
    }

    [Fact]
    public void Reset_puts_every_page_back_to_its_own_layout_and_writes_that()
    {
        var files = new MemoryFileStore();
        var layout = new PanelLayout(files, Instance);
        layout.Set("agents", new PanelState(400));
        layout.Save();
        Assert.True(layout.Reset());
        Assert.Equal(new PanelState(), new PanelLayout(files, Instance).Get("agents"));
    }

    [Fact]
    public void A_bar_height_keeps_values_a_panel_width_would_lose_and_drops_absurd_ones()
    {
        var layout = new PanelLayout(new MemoryFileStore(), Instance);
        layout.Set("bar-top", new PanelState(Size: 60));
        layout.Set("bar-footer", new PanelState(Size: 5000));
        layout.Set("agents", new PanelState(Size: 60));
        Assert.Equal(60, layout.Get("bar-top").Size);
        Assert.Null(layout.Get("bar-footer").Size);
        Assert.Null(layout.Get("agents").Size);
    }}
