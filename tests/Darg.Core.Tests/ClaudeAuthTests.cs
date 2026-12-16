using Darg.Core.Agents;

namespace Darg.Core.Tests;

/// <summary>WOR-0456: what `claude auth status` says, as the Terminal section shows it.</summary>
public class ClaudeAuthTests
{
    [Fact]
    public void Signed_in_shows_the_account_and_plan()
    {
        var a = ClaudeAuth.Parse("""{"loggedIn":true,"authMethod":"claude.ai","email":"me@example.com","subscriptionType":"max","planTier":"max_5x"}""");
        Assert.True(a.SignedIn);
        Assert.Equal("Signed in as me@example.com · Max 5x plan.", a.Text);
    }

    [Fact]
    public void Plan_falls_back_to_the_subscription_type() =>
        Assert.Equal("Signed in as me@example.com · Pro plan.", ClaudeAuth.Parse("""{"loggedIn":true,"email":"me@example.com","subscriptionType":"pro"}""").Text);

    [Fact]
    public void Signed_out_is_known_and_offers_sign_in()
    {
        var a = ClaudeAuth.Parse("""{"loggedIn":false,"authMethod":"none"}""");
        Assert.True(a.Known);
        Assert.False(a.SignedIn);
    }

    [Theory]
    [InlineData("")]
    [InlineData("error: unknown command 'auth'")]
    [InlineData("{not json")]
    [InlineData("""{"email":"x"}""")]
    public void Anything_else_is_unknown_never_signed_out(string output)
    {
        var a = ClaudeAuth.Parse(output);
        Assert.False(a.Known);
        Assert.False(a.SignedIn);
    }
}
