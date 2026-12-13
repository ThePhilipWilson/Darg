using System.Text.Json.Nodes;
using Avalonia.Headless.XUnit;
using Darg.Core;

namespace Darg.Desktop.Tests;

/// <summary>WOR-0467: a profile with <c>MCP: none</c> starts its agents with no MCP servers (<c>--strict-mcp-config</c>
/// alone), the others keep the project's ticked set, and an old profiles.md parses as before.</summary>
public class ProfileMcpTests
{
    static List<string> Args(JsonObject call) => call["args"]!.AsArray().Select(a => (string)a!).ToList();

    [Fact]
    public void A_profile_reads_its_mcp_line_and_defaults_to_the_projects_set()
    {
        var set = ModelProfiles.Parse("""
            ## Lean
            Model: haiku
            MCP: none
            Hooks: off

            ## Full
            Model: opus
            MCP: project

            ## Old
            Model: sonnet
            """);
        Assert.False(set.Find("Lean")!.Mcp);
        Assert.False(set.Find("Lean")!.Hooks);
        Assert.True(set.Find("Full")!.Mcp);
        Assert.True(set.Find("Old")!.Mcp);
        Assert.Contains("no MCP servers", set.Find("Lean")!.Summary);
        Assert.DoesNotContain("MCP", set.Find("Old")!.Summary);
    }

    [AvaloniaFact]
    public async Task Only_a_profile_with_mcp_none_starts_its_agents_without_servers()
    {
        using var app = DargApp.Make();
        File.WriteAllText(Path.Combine(app.Repo, ".mcp.json"), """{ "mcpServers": { "repo-tool": { "command": "node", "args": ["tool.js"] } } }""");
        File.WriteAllText(ModelProfiles.FilePath(app.Home), """
            # Model profiles
            Ask Haiku: no

            ## Lean
            Model: sonnet
            MCP: none

            ## Plain
            Model: sonnet

            ## Rules
            - kind: fettle -> Lean
            - kind: card -> Plain
            """);
        var card = app.Card("fix the logo aliasing", "To Do");
        await app.Start();

        var fettle = app.Main.Mascot;
        fettle.Compose = "what's on the board?";
        fettle.SendCommand.Execute(null);
        await app.Until(() => app.ClaudeCalls().Count(c => (string?)c["kind"] == "start") == 1, "Fettle's process to start");
        var fettleArgs = Args(app.ClaudeCalls().First(c => (string?)c["kind"] == "start"));
        Assert.Contains("--strict-mcp-config", fettleArgs);
        Assert.DoesNotContain("--mcp-config", fettleArgs);
        Assert.True(fettle.Agent!.NoMcp);

        await app.Api("work-on", new { project = "proj", card = card.Id });
        await app.Until(() => app.ClaudeCalls().Count(c => (string?)c["kind"] == "start") == 2, "the card agent's process to start");
        var cardArgs = Args(app.ClaudeCalls().Where(c => (string?)c["kind"] == "start").ElementAt(1));
        Assert.Contains("--strict-mcp-config", cardArgs);
        Assert.Contains("--mcp-config", cardArgs); // repo-tool, ticked by default
        Assert.Equal("", app.Crashes());
    }
}
