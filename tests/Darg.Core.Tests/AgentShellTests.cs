using Darg.Core;

namespace Darg.Core.Tests;

/// <summary>WOR-0313: the shell an agent gets, and the briefing line that goes with it.</summary>
public class AgentShellTests
{
    [Fact]
    public void Windows_denies_Bash_and_turns_PowerShell_on_elsewhere_keeps_Bash()
    {
        if (OperatingSystem.IsWindows())
        {
            Assert.Equal(["--disallowedTools", "Bash"], AgentShell.Args);
            Assert.Equal("1", AgentShell.Env["CLAUDE_CODE_USE_POWERSHELL_TOOL"]);
            Assert.Contains(AgentShell.PowerShell, AgentShell.Briefing);
        }
        else
        {
            Assert.Empty(AgentShell.Args);
            Assert.Empty(AgentShell.Env);
            Assert.DoesNotContain("PowerShell tool", AgentShell.Briefing);
        }
        Assert.Contains(AgentShell.Tools, AgentShell.Briefing);
    }

    /// <summary>The briefing goes on a command line (--append-system-prompt), so none of the characters a shell or
    /// claude.cmd might take as syntax.</summary>
    [Fact]
    public void The_briefing_is_safe_on_a_command_line()
    {
        foreach (var text in new[] { AgentShell.Tools, AgentShell.PowerShell })
            Assert.True(text.IndexOfAny(['<', '>', '"', '&', '|']) < 0, text);
    }
}
