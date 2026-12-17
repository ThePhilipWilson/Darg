using Avalonia.Headless.XUnit;

namespace Darg.Desktop.Tests;

public class ClaudeSignInTests
{
    [AvaloniaFact]
    public async Task Signed_out_shows_Sign_in_and_pressing_it_shows_the_account_and_plan()
    {
        using var app = DargApp.Make();
        var state = Path.Combine(app.Home, "fake-auth.txt");
        Environment.SetEnvironmentVariable("FAKE_AUTH", state);
        try
        {
            await app.Start();
            await app.Api("show", new { project = "proj", section = "Terminal" });
            var consoles = app.Project.Consoles ?? throw new InvalidOperationException("no consoles");
            await app.Until(() => consoles.CanSignIn, "the Sign in button for a signed-out Claude");
            Assert.Contains("signed out", consoles.AuthText);
            var tabs = consoles.Tabs.Count;

            consoles.SignInCommand.Execute(null);
            await app.Until(() => !consoles.CanSignIn && consoles.AuthText.Contains("fake@example.com"), "the account after signing in");

            Assert.Contains("Max 5x", consoles.AuthText);
            Assert.Equal(tabs, consoles.Tabs.Count);
            Assert.Equal("in", File.ReadAllText(state).Trim());
        }
        finally { Environment.SetEnvironmentVariable("FAKE_AUTH", null); }
    }
}
