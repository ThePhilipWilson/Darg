using Xunit;

namespace Darg.Core.Tests;

public class SeamUseTests
{
    [Fact]
    public void Draws_canvas_opens_through_the_shell()
    {
        var shell = new FakeShellOpen();
        ClaudeDraw.Open(shell, new FakeEnvironment());
        Assert.Equal([ClaudeDraw.Url(new FakeEnvironment())], shell.Opened);
    }

    [Fact]
    public void A_tools_program_is_started_through_the_starter_with_the_program_as_its_argument_where_explorer_starts_it()
    {
        var starter = new FakeProcessStarter();
        Assert.True(Tools.Launch(starter, @"C:\tools\forge\run.bat"));
        var spec = Assert.Single(starter.Launched);
        if (OperatingSystem.IsWindows()) { Assert.Equal("explorer.exe", spec.Program); Assert.Equal([@"C:\tools\forge\run.bat"], spec.Args); }
        else if (OperatingSystem.IsMacOS()) Assert.Equal("open", spec.Program);
    }

    [Fact]
    public void A_start_that_fails_says_so()
    {
        var starter = new FakeProcessStarter { Succeeds = false };
        Assert.False(Tools.Launch(starter, "nothing"));
        Assert.False(ClaudeDraw.Start(starter, new FakeEnvironment(), new MemoryFileStore()));
    }
}
