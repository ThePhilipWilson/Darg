using Darg.Core;

namespace Darg.Core.Tests;

/// <summary>WOR-0490: the cases every <see cref="IGit"/> answers the same, run against the real adapter (<see cref="ProcessGit"/>)
/// and the fake the tests use (<see cref="FaultyGit"/> with no rule set), so the fake cannot drift from the real thing.</summary>
public abstract class GitContract : IDisposable
{
    protected abstract IGit Make();

    readonly string _dir = Directory.CreateTempSubdirectory("darg-gitcontract-").FullName;

    public void Dispose()
    {
        try { Directory.Delete(_dir, recursive: true); } catch (Exception e) when (e is IOException or UnauthorizedAccessException) { }
    }

    static readonly TimeSpan Wait = TimeSpan.FromMinutes(1);

    [Fact]
    public void A_command_that_works_answers_zero_and_its_output()
    {
        var o = Make().Run(_dir, ["--version"], Wait);
        Assert.Equal(0, o.Code);
        Assert.StartsWith("git version", o.StdoutText);
        Assert.False(o.TimedOut);
    }

    [Fact]
    public void A_command_git_refuses_answers_its_exit_code_and_says_why_on_stderr()
    {
        var o = Make().Run(_dir, ["no-such-command-wor0490"], Wait);
        Assert.NotEqual(0, o.Code);
        Assert.NotEmpty(o.Stderr);
    }

    [Fact]
    public void A_folder_that_is_not_there_is_minus_one_not_an_exception()
    {
        var o = Make().Run(Path.Combine(_dir, "missing"), ["--version"], Wait);
        Assert.Equal(-1, o.Code);
        Assert.False(o.TimedOut);
    }

    [Fact]
    public void Input_reaches_stdin_and_output_comes_back_as_the_bytes_git_wrote()
    {
        var o = Make().Run(_dir, ["hash-object", "--stdin"], Wait, input: "hello\n");
        Assert.Equal(0, o.Code);
        Assert.Equal("ce013625030ba8dba906f756967f9e9ca394464a", o.StdoutText.Trim()); // git's hash of "hello\n"
    }

    [Fact]
    public void An_environment_is_set_for_the_call_alone()
    {
        var o = Make().Run(_dir, ["var", "GIT_AUTHOR_IDENT"], Wait, env: new Dictionary<string, string>
            { ["GIT_AUTHOR_NAME"] = "Contract", ["GIT_AUTHOR_EMAIL"] = "c@example.com" });
        Assert.Equal(0, o.Code);
        Assert.StartsWith("Contract <c@example.com>", o.StdoutText);
        Assert.Null(Environment.GetEnvironmentVariable("GIT_AUTHOR_NAME"));
    }
}

public sealed class ProcessGitContractTests : GitContract
{
    protected override IGit Make() => new ProcessGit();
}

public sealed class FaultyGitContractTests : GitContract
{
    protected override IGit Make() => new FaultyGit();

    [Fact]
    public void A_hang_rule_answers_timed_out_at_once_and_a_die_rule_answers_the_start_failure()
    {
        var git = new FaultyGit().Hang("log", 1).Die("status", 1);
        var hung = git.Run(Path.GetTempPath(), ["log"], TimeSpan.FromSeconds(5));
        Assert.True(hung.TimedOut);
        Assert.Equal(-1, hung.Code);
        var died = git.Run(Path.GetTempPath(), ["-c", "core.x=y", "status"], TimeSpan.FromSeconds(5));
        Assert.Equal(FaultyGit.Died, died.Code);
        Assert.True(died.ToResult().DidNotRun);
        Assert.Equal(1, git.Calls("log"));
        Assert.Equal(1, git.Calls("status"));
    }
}
