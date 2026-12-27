using Darg.Core;

namespace Darg.Core.Tests;

public class DecisionsTests
{

    [Fact]
    public void BriefingIsSafeOnACommandLineAndNamesTheTool()
    {
        Assert.DoesNotContain(Decisions.Briefing, c => c is '<' or '>' or '"' or '&' or '|');
        Assert.Contains("AskUserQuestion", Decisions.Briefing);
    }

    [Fact]
    public void DefaultContextShowsTheBriefing()
    {
        var folder = Path.Combine(Path.GetTempPath(), "darg-decisions-" + Guid.NewGuid().ToString("N")[..6]);
        Directory.CreateDirectory(folder);
        try
        {
            var text = DefaultContext.Build(new ProjectConfig { Id = "p", Name = "P" }, folder, DiskFileStore.Instance, userHome: folder, instanceFolder: folder, mcpSources: new McpServers.Sources(folder, Path.Combine(folder, ".claude.json"), Darg.Core.Platform.Adapters.DiskFileStore.Instance));
            Assert.Contains(Decisions.Briefing, text);
        }
        finally { Directory.Delete(folder, true); }
    }
}
