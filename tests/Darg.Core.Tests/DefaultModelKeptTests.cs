using Darg.Core;

namespace Darg.Core.Tests;

/// <summary>WOR-0318: a new agent's constructor named its default model by reading up to three settings files on the UI
/// thread. Now a folder's first ask reads; later asks answer from what was kept and read again in the background.</summary>
public class DefaultModelKeptTests
{
    [Fact]
    public async Task The_first_ask_reads_later_asks_answer_from_the_kept_model_and_a_change_arrives_after_a_reread()
    {
        var cwd = Path.Combine(Path.GetTempPath(), "darg-model-kept-" + Guid.NewGuid().ToString("N")[..8]);
        var settings = Path.Combine(cwd, ".claude", "settings.local.json");
        Directory.CreateDirectory(Path.GetDirectoryName(settings)!);
        try
        {
            File.WriteAllText(settings, """{ "model": "opus" }""");
            Assert.Equal("opus", AgentChoices.DefaultModelKept(cwd)); // the first ask reads there and then

            File.WriteAllText(settings, """{ "model": "sonnet" }""");
            Assert.Equal("opus", AgentChoices.DefaultModelKept(cwd)); // answered from what was kept, read again behind it

            var deadline = DateTime.UtcNow.AddSeconds(10);
            string? now = "opus";
            while (now != "sonnet" && DateTime.UtcNow < deadline)
            {
                await Task.Delay(50);
                now = AgentChoices.DefaultModelKept(cwd);
            }
            Assert.Equal("sonnet", now);
        }
        finally { try { Directory.Delete(cwd, true); } catch (IOException) { } }
    }
}
