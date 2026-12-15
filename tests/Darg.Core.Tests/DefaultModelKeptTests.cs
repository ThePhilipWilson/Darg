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
            Assert.Equal("opus", AgentChoices.DefaultModelKept(cwd, new FakeEnvironment())); // the first ask reads there and then

            File.WriteAllText(settings, """{ "model": "sonnet" }""");
            Assert.Equal("opus", AgentChoices.DefaultModelKept(cwd, new FakeEnvironment())); // answered from what was kept, read again behind it

            var deadline = DateTime.UtcNow.AddSeconds(10);
            string? now = "opus";
            while (now != "sonnet" && DateTime.UtcNow < deadline)
            {
                await Task.Delay(50);
                now = AgentChoices.DefaultModelKept(cwd, new FakeEnvironment());
            }
            Assert.Equal("sonnet", now);
        }
        finally { try { Directory.Delete(cwd, true); } catch (IOException) { } }
    }

    /// <summary>WOR-0342: the UI thread asks with TryDefaultModelKept, which never reads: a folder with nothing kept says so
    /// (the caller reads it on the pool), and once kept it answers.</summary>
    [Fact]
    public void Try_reads_nothing_for_a_folder_with_nothing_kept_and_answers_once_it_is_kept()
    {
        var cwd = Path.Combine(Path.GetTempPath(), "darg-model-try-" + Guid.NewGuid().ToString("N")[..8]);
        var settings = Path.Combine(cwd, ".claude", "settings.local.json");
        Directory.CreateDirectory(Path.GetDirectoryName(settings)!);
        try
        {
            File.WriteAllText(settings, """{ "model": "opus" }""");
            Assert.False(AgentChoices.TryDefaultModelKept(cwd, new FakeEnvironment(), out var none));
            Assert.Null(none);
            Assert.False(AgentChoices.TryDefaultModelKept(cwd, new FakeEnvironment(), out _)); // asking didn't read it either

            Assert.Equal("opus", AgentChoices.DefaultModelKept(cwd, new FakeEnvironment())); // the pool's read
            Assert.True(AgentChoices.TryDefaultModelKept(cwd, new FakeEnvironment(), out var kept));
            Assert.Equal("opus", kept);
        }
        finally { try { Directory.Delete(cwd, true); } catch (IOException) { } }
    }
}
