using Darg.Core;

namespace Darg.Core.Tests;

public sealed class RepoGitHeldTests : IDisposable
{
    readonly string _dir = Directory.CreateTempSubdirectory("darg-githeld-").FullName;
    readonly FaultyGit _git = new();
    readonly ClockInstantSleep _clock = new();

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

        var repo = SmallRepo(3);
        List<Commit> log;
        log = Repo.Log(repo, _git, 3, _clock);

        Assert.Equal(3, log.Count);
        Assert.Equal(2, _git.Calls("log"));
        Assert.Equal([GitRunner.ReadRetry], _clock.Pauses);
    }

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
        status = Repo.Status(repo, _git, _clock);

        Assert.False(string.IsNullOrEmpty(status.Branch));
        var calls = _git.Calls("status");
        Assert.InRange(calls, 2, 1 + StartFailure.Pauses.Length);
        Assert.Equal(StartFailure.Pauses.Take(calls - 1), _clock.Pauses);
    }

    [Fact]
    public void A_git_that_keeps_dying_is_tried_after_each_pause_and_answers_nothing()
    {
        _git.Die("log", 9);
        var log = Repo.Log(ThisRepo(), _git, 3, _clock);

        Assert.Empty(log);
        Assert.Equal(StartFailure.Pauses, _clock.Pauses);
        Assert.Equal(1 + StartFailure.Pauses.Length, _git.Calls("log"));
    }

    [Fact]
    public void A_git_that_answers_with_its_own_error_is_not_run_again()
    {
        List<string>? files;
        files = Repo.FilesAt(ThisRepo(), "no-such-revision-wor0383", _git);

        Assert.Null(files);
        Assert.Equal(1, _git.Calls("ls-tree"));
    }

    [Theory]
    [InlineData(0, "", "", false, false)]
    [InlineData(128, "", "fatal: bad revision", false, false)]
    [InlineData(-1073741502, "", "", false, true)]
    [InlineData(-1, "", "", true, true)]
    [InlineData(-1, "", "The system cannot find the file specified.", false, false)]
    [InlineData(1, "", "error launching git: The paging file is too small for this operation to complete.\n", false, true)]
    [InlineData(-1073741523, "", "", false, true)]
    public void Did_not_run_is_a_time_out_or_a_death_with_nothing_said(int code, string output, string error, bool timedOut, bool didNotRun) =>
        Assert.Equal(didNotRun, new GitResult(code, output, error, timedOut).DidNotRun);
}
