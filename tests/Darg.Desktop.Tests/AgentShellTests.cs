using Avalonia.Headless.XUnit;
using Darg.Core;

namespace Darg.Desktop.Tests;

/// <summary>WOR-0313: on Windows every agent starts with Bash denied and the PowerShell tool on, so it has no reason to
/// start bash, grep, head or tail, and its briefing says to use the dedicated tools and filter inside PowerShell.</summary>
public class AgentShellTests
{
    static List<string> StartArgs(DargApp app) =>
        app.ClaudeCalls().First(c => (string?)c["kind"] == "start")["args"]!.AsArray().Select(a => (string)a!).ToList();

    [AvaloniaFact]
    public async Task A_card_agent_starts_without_Bash_with_PowerShell_on_and_is_told_so()
    {
        if (!OperatingSystem.IsWindows()) return;
        using var app = DargApp.Make();
        var card = app.Card("Tidy the readme", "To Do");
        await app.Start();
        await app.Api("work-on", new { project = "proj", card = card.Id });
        await app.Until(() => app.ClaudeCalls().Any(c => (string?)c["kind"] == "start"), "the card agent's process to start");

        var start = app.ClaudeCalls().First(c => (string?)c["kind"] == "start");
        var args = StartArgs(app);
        var deny = args.IndexOf("--disallowedTools");
        Assert.True(deny >= 0, string.Join(' ', args));
        Assert.Equal("Bash", args[deny + 1]);
        Assert.True(deny + 2 == args.Count || args[deny + 2].StartsWith("--"), "the variadic flag must take Bash alone");
        Assert.Equal("1", (string?)start["powershell_tool"]);
        var brief = args[args.IndexOf("--append-system-prompt") + 1];
        Assert.Contains(AgentShell.PowerShell, brief);
        Assert.Contains(AgentShell.Tools, brief);
        Assert.Equal("", app.Crashes());
    }

    [AvaloniaFact]
    public async Task Fettle_starts_without_Bash_and_its_briefing_says_PowerShell()
    {
        if (!OperatingSystem.IsWindows()) return;
        using var app = DargApp.Make();
        await app.Start();
        var fettle = app.Main.Mascot;
        fettle.Compose = "what is on the board";
        fettle.SendCommand.Execute(null);
        await app.Until(() => app.ClaudeCalls().Any(c => (string?)c["kind"] == "start"), "Fettle's process to start");

        var args = StartArgs(app);
        Assert.Equal("Bash", args[args.IndexOf("--disallowedTools") + 1]);
        var briefing = File.ReadAllText(args[args.IndexOf("--append-system-prompt-file") + 1]);
        Assert.Contains(AgentShell.PowerShell, briefing);
    }
}
