using Darg.Core;
using Darg.Core.Tests;
using Darg.Desktop.ViewModels;

namespace Darg.Desktop.Tests;

public class AgentPicturesSeamTests
{
    sealed class FixedClock(DateTimeOffset now) : TimeProvider
    {
        public override DateTimeOffset GetUtcNow() => now;
        public override TimeZoneInfo LocalTimeZone => TimeZoneInfo.Utc;
    }

    static readonly Func<string, bool> Named = n => System.Text.RegularExpressions.Regex.IsMatch(n, @"^20261227-143005-[0-9a-f]{6}\.png$");

    [Fact]
    public void A_picture_a_tool_sends_back_is_written_through_the_store_named_by_the_clock_in_the_agents_folder()
    {
        var files = new MemoryFileStore();
        var env = new FakeEnvironment();
        var clock = new FixedClock(new DateTimeOffset(2026, 12, 27, 14, 30, 5, TimeSpan.Zero));
        var home = new PictureHome(Path.Combine("agents", "a1"), () => (PathTokens.ForStore("agents", null), false));
        var tool = new ToolItem { Name = "Screenshot", Summary = "" };

        tool.SetResult(new ToolResult("t1", "", false, [[1, 2, 3]]), "cwd", files, env, clock, home);

        var saved = Assert.Single(files.Files(AgentPictures.Folder(home.AgentFolder)));
        Assert.True(Named(Path.GetFileName(saved)), saved);
        Assert.Equal(new byte[] { 1, 2, 3 }, files.ReadAllBytes(saved));
    }

    [Fact]
    public void Without_an_agent_folder_the_picture_goes_to_the_environments_temp_folder()
    {
        var files = new MemoryFileStore();
        var env = new FakeEnvironment { TempFolder = Path.Combine("fake", "tmp") };
        var clock = new FixedClock(new DateTimeOffset(2026, 12, 27, 14, 30, 5, TimeSpan.Zero));

        new ToolItem { Name = "Screenshot", Summary = "" }.SetResult(new ToolResult("t1", "", false, [[9]]), "cwd", files, env, clock);

        var saved = Assert.Single(files.Files(Path.Combine("fake", "tmp", "darg-previews")));
        Assert.True(Named(Path.GetFileName(saved)), saved);
    }
}
