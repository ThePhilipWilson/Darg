using System.Diagnostics;
using System.Text.Json;
using Darg.Core;

namespace Darg.Core.Tests;

/// <summary>WOR-0396: on a loaded machine a git can die before it runs (0xC0000142, saying nothing). <see cref="Repo"/>'s
/// reads took that for an answer: <see cref="Repo.Unpushed"/> read a dead <c>rev-list</c> as "no such branch", so the
/// leaving check left a card branch with an unpushed commit out of its findings. Its reads run such a git again
/// (<see cref="GitRunner.Read"/>, WOR-0383 and WOR-0395); these pin it for the leaving check's reads.
/// The fake git is <see cref="SyncRoundGitDiesTests.MakeGit"/>'s.</summary>
public sealed class RepoGitDiesTests : IDisposable
{
    readonly string _dir = Directory.CreateTempSubdirectory("darg-repodies-").FullName;
    readonly string _git;
    readonly string _repo;

    public RepoGitDiesTests()
    {
        var fake = Directory.CreateDirectory(Path.Combine(_dir, "fake")).FullName;
        _git = SyncRoundGitDiesTests.MakeGit(fake);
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

    void Die(string command, int times, params string[] with) =>
        File.WriteAllText(Path.Combine(_dir, "fake", "die.json"), JsonSerializer.Serialize(new[] { new { cmd = command, times, with } }));

    int Calls(string command) =>
        File.Exists(Path.Combine(_dir, "fake", "calls.log")) ? File.ReadAllLines(Path.Combine(_dir, "fake", "calls.log")).Count(l => l == command) : 0;

    [Fact]
    public void A_read_whose_git_dies_once_is_run_again_and_answers()
    {
        Die("rev-list", 1);
        int? unpushed;
        using (GitRunner.UseGit(_git)) unpushed = Repo.Unpushed(_repo, "t-0001");
        Assert.Equal(1, unpushed); // no remote has its one commit; before, null: "no such branch"
        Assert.Equal(2, Calls("rev-list"));
    }

    [Fact]
    public void The_leaving_check_keeps_a_card_branch_whose_first_read_died()
    {
        Die("rev-list", 1, "refs/heads/t-0001");
        LeavingRepo repo;
        using (GitRunner.UseGit(_git)) repo = LeavingRepo.Read(_repo, null, ["t-0001"]);
        var branch = Assert.Single(repo.CardBranches!);
        Assert.Equal(("t-0001", 1), (branch.Name, branch.Unpushed));
    }

    [Fact]
    public void A_git_that_keeps_dying_gives_no_answer_after_its_tries()
    {
        Die("rev-list", 50);
        int? unpushed;
        using (GitRunner.UseGit(_git)) unpushed = Repo.Unpushed(_repo, "t-0001");
        Assert.Null(unpushed); // never a count made up from no answer
        Assert.True(Calls("rev-list") > 1, "it was tried again");
    }

    [Fact]
    public void A_git_that_says_why_it_failed_is_not_run_again()
    {
        int? unpushed;
        using (GitRunner.UseGit(_git)) unpushed = Repo.Unpushed(_repo, "no-such-branch");
        Assert.Null(unpushed);
        Assert.Equal(1, Calls("rev-list"));
    }

    void Git(params string[] args)
    {
        var psi = new ProcessStartInfo("git") { WorkingDirectory = _repo, RedirectStandardOutput = true, RedirectStandardError = true, UseShellExecute = false };
        foreach (var a in new[] { "-c", "user.name=t", "-c", "user.email=t@example.com" }.Concat(args)) psi.ArgumentList.Add(a);
        using var p = Process.Start(psi)!;
        var error = p.StandardError.ReadToEndAsync();
        p.StandardOutput.ReadToEnd();
        p.WaitForExit();
        if (p.ExitCode != 0) throw new InvalidOperationException($"git {string.Join(' ', args)}: {error.Result}");
    }
}
