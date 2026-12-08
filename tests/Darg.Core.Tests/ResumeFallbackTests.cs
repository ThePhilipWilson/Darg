using Darg.Core;

namespace Darg.Core.Tests;

/// <summary>AGE-0002: which failures of a resumed session mean the conversation won't carry on, and what the fresh
/// session is given instead.</summary>
public class ResumeFallbackTests
{
    // recorded from Claude Code 2.1.326 on 2026-11-29, `claude -p ... --resume <id>` (usage trimmed)
    const string NoConversation = """{"type":"result","subtype":"error_during_execution","duration_ms":0,"duration_api_ms":0,"is_error":true,"num_turns":0,"stop_reason":null,"session_id":"3f2c9a7e-1b4d-4e8a-9c6f-0a1b2c3d4e5f","total_cost_usd":0,"modelUsage":{},"permission_denials":[],"uuid":"9fe51c54-e980-4279-ae4f-a9890db81086","errors":["No conversation found with session ID: 3f2c9a7e-1b4d-4e8a-9c6f-0a1b2c3d4e5f"],"result_index":0}""";
    const string NotAUuid = """{"type":"result","subtype":"error_during_execution","is_error":true,"num_turns":0,"session_id":"c9d55990-b657-4bc2-a8ea-14f8a6d08d57","total_cost_usd":0,"errors":["Error: --resume requires a valid session ID or session title when used with --print. Usage: claude -p --resume <session-id|title>. Provided value \"fake-12345\" is not a UUID and does not match any session title."]}""";

    static TurnFinished Turn(string line) => Assert.IsType<TurnFinished>(Assert.Single(StreamParser.Parse(line)));

    [Fact]
    public void A_refusal_with_no_result_text_reads_its_reasons_from_errors()
    {
        var f = Turn(NoConversation);
        Assert.True(f.IsError);
        Assert.Equal("No conversation found with session ID: 3f2c9a7e-1b4d-4e8a-9c6f-0a1b2c3d4e5f", f.Text);
        Assert.Contains("is not a UUID", Turn(NotAUuid).Text);
    }

    [Fact]
    public void A_result_with_text_keeps_it()
    {
        var f = Turn("""{"type":"result","is_error":false,"result":"done","total_cost_usd":0.01,"errors":["ignored"]}""");
        Assert.Equal("done", f.Text);
    }

    [Theory]
    [InlineData(NoConversation)]
    [InlineData(NotAUuid)]
    public void Any_error_before_a_session_starts_is_a_refusal(string line)
    {
        var f = Turn(line);
        Assert.Equal(f.Text, ResumeFallback.RefusedTurn(started: false, f.IsError, f.Text));
    }

    [Fact]
    public void An_error_before_a_session_starts_with_nothing_said_is_still_a_refusal() =>
        Assert.Equal("Claude refused the session", ResumeFallback.RefusedTurn(false, true, ""));

    [Theory]
    [InlineData("Couldn't read the conversation for session 3f2c9a7e")]
    [InlineData("Session file is corrupt")]
    [InlineData("Failed to resume: transcript is unreadable")]
    public void After_the_session_starts_only_an_error_about_the_conversation_is_a_refusal(string text) =>
        Assert.NotNull(ResumeFallback.RefusedTurn(started: true, isError: true, text));

    [Theory]
    [InlineData("API Error: 500 Internal Server Error")]
    [InlineData("Credit balance is too low")]
    [InlineData("")]
    public void After_the_session_starts_other_errors_are_the_turns_own(string text) =>
        Assert.Null(ResumeFallback.RefusedTurn(started: true, isError: true, text));

    [Fact]
    public void A_turn_that_went_well_is_never_a_refusal()
    {
        Assert.Null(ResumeFallback.RefusedTurn(false, false, "No conversation found"));
        Assert.Null(ResumeFallback.RefusedTurn(true, false, "the session went fine"));
    }

    [Fact]
    public void An_exit_before_a_session_starts_is_a_refusal_with_stderrs_last_line()
    {
        Assert.Equal("No conversation found with session ID: x",
            ResumeFallback.RefusedExit(started: false, 1, "some warning\nNo conversation found with session ID: x\n"));
        Assert.Equal("Claude exited (3) before the session started", ResumeFallback.RefusedExit(false, 3, ""));
    }

    [Fact]
    public void A_clean_exit_or_one_after_the_session_started_is_not_a_refusal()
    {
        Assert.Null(ResumeFallback.RefusedExit(false, 0, "No conversation found"));
        Assert.Null(ResumeFallback.RefusedExit(true, 1, "No conversation found"));
    }

    [Fact]
    public void A_process_Windows_couldnt_start_is_not_a_refusal()
    {
        // WOR-0416: 0xC0000142 (DLLs failed to load) and 0xC000012D (commit limit), each having said nothing
        Assert.Null(ResumeFallback.RefusedExit(false, unchecked((int)0xC0000142), ""));
        Assert.Null(ResumeFallback.RefusedExit(false, unchecked((int)0xC000012D), "  \n"));
        // a code Windows gives with something said, or claude's own code, is still Claude's answer
        Assert.NotNull(ResumeFallback.RefusedExit(false, unchecked((int)0xC0000142), "No conversation found"));
        Assert.NotNull(ResumeFallback.RefusedExit(false, 1, ""));
    }

    static readonly List<ItemRecord> History =
    [
        new() { Kind = "user", Text = "one" }, new() { Kind = "text", Text = "reply one" },
        new() { Kind = "user", Text = "two" }, new() { Kind = "tool", Name = "Read", Summary = "a.cs" }, new() { Kind = "text", Text = "reply two" },
        new() { Kind = "user", Text = "three" }, new() { Kind = "text", Text = "reply three" },
        new() { Kind = "user", Text = "four" }, new() { Kind = "note", Text = "Turn done" }, new() { Kind = "text", Text = new string('x', 3000) },
    ];

    [Fact]
    public void The_opening_names_the_file_quotes_the_last_three_exchanges_and_ends_with_the_new_message()
    {
        var o = ResumeFallback.Opening(@"C:\store\abc\transcript.md", "No conversation found", History, "carry on please");
        Assert.Contains(@"C:\store\abc\transcript.md", o);
        Assert.Contains("No conversation found", o);
        Assert.DoesNotContain("The person: one", o); // only the last three
        Assert.DoesNotContain("reply one", o);
        Assert.Contains("The person: two", o);
        Assert.Contains("You: reply three", o);
        Assert.Contains("The person: four", o);
        Assert.DoesNotContain("a.cs", o); // tool steps are in the file, not quoted
        Assert.Contains(new string('x', ResumeFallback.QuoteChars) + " […]", o); // a long reply is cut
        Assert.DoesNotContain(new string('x', ResumeFallback.QuoteChars + 1), o);
        Assert.EndsWith("carry on please", o);
    }

    [Fact]
    public void The_transcript_has_every_message_whole_a_line_per_tool_step_and_notes()
    {
        var t = ResumeFallback.Transcript("Logo chat", "abc", @"D:\repo", "WOR-1", "sess-1", History, new DateTime(2026, 11, 29, 8, 0, 0));
        Assert.StartsWith("# Logo chat", t);
        Assert.Contains("on card WOR-1", t);
        Assert.Contains("session sess-1", t);
        Assert.Contains("## The person\n\none", t);
        Assert.Contains("- Read: a.cs", t);
        Assert.Contains("> Darg: Turn done", t);
        Assert.Contains(new string('x', 3000), t);
        Assert.Equal(4, t.Split("## The person").Length - 1);
    }

    [Fact]
    public void A_missing_worktree_names_its_branch_and_a_missing_repo_its_name()
    {
        var w = ResumeFallback.MissingFolder(@"D:\GitHub\Me\Darg\.claude\worktrees\wor-0042");
        Assert.Contains("branch wor-0042", w);
        Assert.Contains("D:/GitHub/Me/Darg", w);
        Assert.Contains("Nothing was started", w);
        var mac = ResumeFallback.MissingFolder("/Users/me/code/Darg/.claude/worktrees/age-0002/");
        Assert.Contains("branch age-0002", mac);
        var repo = ResumeFallback.MissingFolder("/Users/me/code/Alpha");
        Assert.Contains("clone the repo Alpha", repo);
    }

    [Fact]
    public void The_transcript_file_is_in_a_folder_of_the_agents_own_beside_its_record() =>
        Assert.Equal(Path.Combine("store", "abc", "transcript.md"), ResumeFallback.TranscriptFile("store", "abc"));
}
