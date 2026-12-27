using Darg.Core;

namespace Darg.Core.Tests;

public class IdleCloseSettingTests
{
    [Theory]
    [InlineData("10", 10)]
    [InlineData(" 0 ", 0)]
    [InlineData("never", 0)]
    [InlineData("Off", 0)]
    [InlineData("15 minutes", 15)]
    [InlineData("5 min", 5)]
    [InlineData("abc", null)]
    [InlineData("-3", null)]
    [InlineData("2.5", null)]
    [InlineData("", null)]
    public void Minutes_as_typed(string text, int? expected) => Assert.Equal(expected, IdleClose.Parse(text));

    [Fact]
    public void Set_saves_the_minutes_and_holds_them_for_this_run()
    {
        var before = IdleClose.Limit;
        var folder = Path.Combine(Path.GetTempPath(), "darg-idle-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(folder);
        try
        {
            Assert.Null(IdleClose.Set(25, folder, Darg.Core.Platform.Adapters.DiskFileStore.Instance));
            Assert.Equal(TimeSpan.FromMinutes(25), IdleClose.Limit);
            Assert.Equal(25, IdleClose.Minutes);
            Assert.Equal(25, AppSettings.Load(folder, Darg.Core.Platform.Adapters.DiskFileStore.Instance).IdleCloseMinutes);

            Assert.Null(IdleClose.Set(0, folder, Darg.Core.Platform.Adapters.DiskFileStore.Instance));
            Assert.Equal(TimeSpan.Zero, IdleClose.Limit);
            Assert.Equal(0, AppSettings.Load(folder, Darg.Core.Platform.Adapters.DiskFileStore.Instance).IdleCloseMinutes);

            IdleClose.Set(99999, folder, Darg.Core.Platform.Adapters.DiskFileStore.Instance);
            Assert.Equal(IdleClose.MaxMinutes, AppSettings.Load(folder, Darg.Core.Platform.Adapters.DiskFileStore.Instance).IdleCloseMinutes);
        }
        finally
        {
            IdleClose.Limit = before;
            try { Directory.Delete(folder, true); } catch (IOException) { }
        }
    }

    [Fact]
    public void Words_say_the_limit()
    {
        Assert.Equal("never", IdleClose.Words(0));
        Assert.Equal("after 1 minute", IdleClose.Words(1));
        Assert.Equal("after 10 minutes", IdleClose.Words(10));
    }
}
