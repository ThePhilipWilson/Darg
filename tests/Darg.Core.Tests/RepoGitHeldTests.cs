using Darg.Core;

namespace Darg.Core.Tests;

/// <summary>WOR-0383: under a loaded suite (commit 86%) Windows sometimes fails to start git (0xC0000142) and shows
/// "The application was unable to start correctly" as a hard-error box, which holds the process until it is killed at
/// its time limit; the event log had such boxes for git.exe. Repo's reads took that as no answer:
/// <c>ProjectHomeTests.Log_is_parsed_and_read_from_a_real_repo</c> read 0 commits and
/// <c>RepoTests.Status_of_this_repo_has_a_branch</c> no branch, each after 30 s. Here git is a fake that hangs (as held
/// by the box) or dies with that code on cue, as <c>rules.json</c> beside it says, and runs the real git otherwise.</summary>
public sealed class RepoGitHeldTests : IDisposable
{
    readonly string _dir = Directory.CreateTempSubdirectory("darg-githeld-").FullName;
    readonly FaultyGit _git = new();

    public void Dispose()
    {
        try { Directory.Delete(_dir, recursive: true); } catch (Exception e) when (e is IOException or UnauthorizedAccessException) { }
    }

    static string ThisRepo()
    {
        var d = new DirectoryInfo(AppContext.BaseDirectory);
        while (d is not null && !File.Exists(Path.Combine(d.FullName, "Darg.sln"))) d = d.Parent;
        return d?.FullName ?? throw new InvalidOperationException("not run from inside the Darg repo");
    }

    [Fact]
    public void A_git_log_held_past_its_time_is_run_again_and_the_commits_come()
    {
        _git.Hang("log", 1);

        // WOR-0441: a repo of three commits made here, not this checkout: the rerun gets the same 15 s as the held run,
        // and `git log` on this checkout (worktrees nested in it) outran it under a loaded suite, answering 0 commits.
        var repo = SmallRepo(3);
        List<Commit> log;
        log = Repo.Log(repo, 3, git: _git);

        Assert.Equal(3, log.Count);
        Assert.Equal(2, _git.Calls("log"));
    }

    /// <summary>A repo of one commit made here (WOR-0429): <c>git status --untracked-files=all</c> on this whole checkout,
    /// worktrees nested in it and all, outran the 30 s limit on a loaded machine, so the count of runs was 3, not 2.</summary>
    string SmallRepo(int commits = 1)
    {
        var repo = Path.Combine(_dir, "small");
        Directory.CreateDirectory(repo);
        var steps = new List<string[]> { new[] { "init", "-q", "-b", "main" } };
        for (var i = 1; i <= commits; i++)
            steps.Add(new[] { "-c", "user.name=t", "-c", "user.email=t@example.com", "commit", "-q", "--allow-empty", "-m", $"commit {i}" });
        foreach (var args in steps)
        {
            var r = GitRunner.Default.Run(repo, TimeSpan.FromMinutes(2), args);
            Assert.Equal(0, r.Code);
        }
        return repo;
    }

    [Fact]
    public void A_git_status_that_dies_before_it_runs_is_run_again_and_has_a_branch()
    {
        _git.Die("status", 1);

        var repo = SmallRepo();
        RepoStatus status;
        status = Repo.Status(repo, _git);

        Assert.False(string.IsNullOrEmpty(status.Branch));
        // WOR-0433: the faked death makes one run again; a genuine launch failure under load may add more (each is
        // tried again after a pause), so the count is at least 2 and within the tries a start failure gets.
        var calls = _git.Calls("status");
        Assert.InRange(calls, 2, 1 + StartFailure.Pauses.Length);
    }

    [Fact]
    public void A_git_that_keeps_dying_is_tried_after_each_pause_and_answers_nothing()
    {
        _git.Die("log", 9);
        List<string[]> started;
        // WOR-0449: counted at the start in GitRunner, not in the fake's calls.log: under load the fake's own start (cmd, then
        // python) fails too, before it writes its line, so calls.log held 2 where 4 runs were made
        List<Commit> log;
        GitRunner.Started = [];
        try { log = Repo.Log(ThisRepo(), 3, git: _git); }
        finally { started = GitRunner.Started; GitRunner.Started = null; }

        Assert.Empty(log);
        Assert.Equal(1 + StartFailure.Pauses.Length, started.Count(a => a.Contains("log"))); // WOR-0395: a commit spike can outlast one second
    }

    [Fact]
    public void A_git_that_answers_with_its_own_error_is_not_run_again()
    {
        List<string>? files;
        files = Repo.FilesAt(ThisRepo(), "no-such-revision-wor0383", git: _git);

        Assert.Null(files);
        Assert.Equal(1, _git.Calls("ls-tree"));
    }

    [Theory]
    [InlineData(0, "", "", false, false)]
    [InlineData(128, "", "fatal: bad revision", false, false)]
    [InlineData(-1073741502, "", "", false, true)] // 0xC0000142
    [InlineData(-1, "", "", true, true)]
    [InlineData(-1, "", "The system cannot find the file specified.", false, false)] // no git: running again won't help
    [InlineData(1, "", "error launching git: The paging file is too small for this operation to complete.\n", false, true)] // WOR-0395
    [InlineData(-1073741523, "", "", false, true)] // 0xC000012D, the commit limit
    public void Did_not_run_is_a_time_out_or_a_death_with_nothing_said(int code, string output, string error, bool timedOut, bool didNotRun) =>
        Assert.Equal(didNotRun, new GitResult(code, output, error, timedOut).DidNotRun);
}
