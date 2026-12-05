using Darg.Core;

namespace Darg.Core.Tests;

/// <summary>WOR-0287: [id](agent:id) links to an agent.</summary>
public class AgentLinksTests
{
    [Theory]
    [InlineData("agent:0dc007b269", "0dc007b269")]
    [InlineData("agent://0dc007b269", "0dc007b269")]
    [InlineData("agent:<0dc007b269>", "0dc007b269")]
    [InlineData("AGENT:0dc007b269", "0dc007b269")]
    public void An_agent_link_gives_its_id(string link, string id) => Assert.Equal(id, AgentLinks.IdOf(link));

    [Theory]
    [InlineData(null)]
    [InlineData("")]
    [InlineData("agent:")]
    [InlineData("agent:two words")]
    [InlineData("card:WOR-0158")]
    [InlineData("https://example.com/agent:0dc007b269")]
    public void Any_other_link_gives_none(string? link) => Assert.Null(AgentLinks.IdOf(link));

    [Fact]
    public void For_makes_the_link_IdOf_reads() => Assert.Equal("0dc007b269", AgentLinks.IdOf(AgentLinks.For("0dc007b269")![(AgentLinks.For("0dc007b269").IndexOf('(') + 1)..^1]));

    [Fact]
    public void Card_links_are_not_agent_links_and_the_reverse()
    {
        Assert.Null(CardLinks.IdOf("agent:0dc007b269"));
        Assert.Null(AgentLinks.IdOf("card:WOR-0158"));
    }

    [Fact]
    public void Fettle_is_told_to_link_agent_ids() => Assert.Contains("(agent:", FettleRules.SayWhatYouDo);
}
