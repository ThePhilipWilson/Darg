using Darg.Core;

namespace Darg.Core.Tests;

public sealed class AgentWorktreesNamesTests
{
    [Theory]
    [InlineData("wor-0275", "WOR-0275")]
    [InlineData("qa-wor0253-mut", "WOR-0253")]
    [InlineData("dar-0006-s", "DAR-0006")]
    [InlineData("qa-age-0003b", "AGE-0003")]
    [InlineData("lea-0005-qa", "LEA-0005")]
    [InlineData("t-0001", "T-0001")]
    [InlineData("live", null)]
    [InlineData("b201", null)]
    public void A_worktrees_name_says_its_card(string name, string? card) => Assert.Equal(card, AgentWorktrees.CardOf(name));

    [Fact]
    public void The_folders_size_is_warned_about_past_the_limit()
    {
        Assert.Null(AgentWorktrees.Warning(new WorktreeSize(107L << 30, 149), 0));
        Assert.Equal("agent worktrees take 107 GB in 149 folders, over the 20 GB warning",
            AgentWorktrees.Warning(new WorktreeSize(107L << 30, 149), 20));
        Assert.Equal("1.5 GB", AgentWorktrees.Bytes(3L << 29));
    }
}
