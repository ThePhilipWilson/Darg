using Darg.Core.Agents;

namespace Darg.Core.Tests;

public class PrinciplesTests
{
    [Fact]
    public void BriefingIsUnderTheBudgetAndSafeOnACommandLine()
    {
        Assert.True(System.Text.Encoding.UTF8.GetByteCount(Principles.Briefing) < Principles.MaxLength, Principles.Briefing.Length.ToString());
        Assert.DoesNotContain(Principles.Briefing, c => c is '<' or '>' or '"' or '&' or '|');
    }

    [Fact]
    public void BriefingNamesAllSevenAndThePath()
    {
        for (var i = 1; i <= 7; i++) Assert.Contains($"{i} ", Principles.Briefing);
        Assert.Contains("docs/principles.md", Principles.Briefing);
    }
}
