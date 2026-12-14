using System.Diagnostics;
using System.Text.Json;
using Darg.Core;

namespace Darg.Core.Tests;

/// <summary>WOR-0396: on a loaded machine a git can die before it runs (0xC0000142, saying nothing). <see cref="Repo"/>'s
/// reads took that for an answer: <see cref="Repo.Unpushed"/> read a dead <c>rev-list</c> as "no such branch", so the
/// leaving check left a card branch with an unpushed commit out of its findings. Its reads run such a git again
/// (<see cref="GitClient.Read"/>, WOR-0383 and WOR-0395); these pin it for the leaving check's reads.
/// The fake git is a <see cref="FaultyGit"/>.</summary>
public sealed class RepoGitDiesTests : IDisposable
{
    readonly string _dir = Directory.CreateTempSubdirectory("darg-repodies-").FullName;
    readonly FaultyGit _git = new();
    readonly string _repo;

    public RepoGitDiesTests()
    {
        _repo = Directory.CreateDirectory(Path.Combine(_dir, "repo")).FullName;
        Git("init", "-q", "-b", "main");
        File.WriteAllText(Path.Combine(_repo, "a.txt"), "a");
        Git("add", "a.txt");
        Git("commit", "-q", "-m", "first");
        Git("branch", "t-0001");
    }

    public void Dispose()
    {
        try
        {
            foreach (var f in Directory.EnumerateFiles(_dir, "*", SearchOption.AllDirectories)) File.SetAttributes(f, FileAttributes.Normal);
            Directory.Delete(_dir, recursive: true);
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException) { }
    }

    [Fact]
    public void A_read_whose_git_dies_once_is_run_again_and_answers()
    {
        _git.Die("rev-list", 1);
        int? unpushed;
        unpushed = Repo.Unpushed(_repo, "t-0001", _git);
        Assert.Equal(1, unpushed); // no remote has its one commit; before, null: "no such branch"
        Assert.Equal(2, _git.Calls("rev-list"));
    }

    [Fact]
    public void The_leaving_check_keeps_a_card_branch_whose_first_read_died()
    {
        _git.Die("rev-list", 1, "refs/heads/t-0001");
        LeavingRepo repo;
        repo = LeavingRepo.Read(_repo, null, ["t-0001"], _git);
        var branch = Assert.Single(repo.CardBranches!);
        Assert.Equal(("t-0001", 1), (branch.Name, branch.Unpushed));
    }

    [Fact]
    public void A_git_that_keeps_dying_gives_no_answer_after_its_tries()
    {
        _git.Die("rev-list", 50);
        int? unpushed;
        unpushed = Repo.Unpushed(_repo, "t-0001", _git);
        Assert.Null(unpushed); // never a count made up from no answer
        Assert.True(_git.Calls("rev-list") > 1, "it was tried again");
    }

    [Fact]
    public void A_git_that_says_why_it_failed_is_not_run_again()
    {
        int? unpushed;
        unpushed = Repo.Unpushed(_repo, "no-such-branch", _git);
        Assert.Null(unpushed);
        Assert.Equal(1, _git.Calls("rev-list"));
    }

    void Git(params string[] args)
    {
        var (_, e, code) = BoundedGit.Git(_repo, args, before: new[] { "-c", "user.name=t", "-c", "user.email=t@example.com" });
        if (code != 0) throw new InvalidOperationException($"git {string.Join(' ', args)}: {e}");
    }
}
