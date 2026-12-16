using Darg.Core.Agents;

namespace Darg.Core.Tests;

/// <summary>WOR-0503: "Catch me up" reads a copy of an agent's transcript and writes a few plain sentences.</summary>
public class CatchUpTests
{
    static CatchUpEntry E(string kind, string text) => new(kind, text);

    [Fact]
    public void Digest_keeps_the_newest_entries_one_line_each()
    {
        var entries = Enumerable.Range(0, CatchUp.Recent + 10).Select(i => E(CatchUp.Agent, $"reply {i}\nsecond   line")).ToList();
        var lines = CatchUp.Digest(entries).Split('\n');
        Assert.Equal(CatchUp.Recent, lines.Length);
        Assert.Equal("Agent: reply 10 second line", lines[0].TrimEnd('\r'));
    }

    [Fact]
    public void Commits_are_the_steps_that_ran_git_commit()
    {
        var entries = new[] { E(CatchUp.Step, "PowerShell: git status"), E(CatchUp.Step, "PowerShell: git commit -m \"WOR-1: x\""), E(CatchUp.Agent, "I will git commit later") };
        Assert.Single(CatchUp.Commits(entries));
    }

    [Fact]
    public void Fallback_names_the_last_reply_the_commits_and_what_it_waits_on()
    {
        var entries = new[] { E(CatchUp.You, "fix it"), E(CatchUp.Step, "Edit: a.cs"), E(CatchUp.Step, "PowerShell: git commit -m x"), E(CatchUp.Agent, "Fixed it.") };
        var text = CatchUp.Fallback(entries, ["Keep the old name?"], "waiting for you");
        Assert.Contains("Fixed it.", text);
        Assert.Contains("1 commit", text);
        Assert.Contains("Keep the old name?", text);
    }

    [Fact]
    public void Fallback_for_an_agent_that_has_done_nothing_says_so()
        => Assert.Contains("Nothing to catch up on", CatchUp.Fallback([], [], "idle"));

    [Fact]
    public void Prompt_carries_the_transcript_the_state_and_the_open_question()
    {
        var p = CatchUp.Prompt([E(CatchUp.Agent, "Built it.")], ["Ship now?"], "waiting for you");
        Assert.Contains("Agent: Built it.", p);
        Assert.Contains("Ship now?", p);
        Assert.Contains("waiting for you", p);
    }

    [Fact]
    public async Task Make_with_no_claude_gives_the_fallback()
    {
        var text = await CatchUp.Make([E(CatchUp.Agent, "Done.")], [], "idle", launcher: new FakeAgentLauncher { Claude = null });
        Assert.Contains("Done.", text);
    }
}
