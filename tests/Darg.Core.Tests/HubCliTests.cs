using Darg.Core.Git.Adapters;
using Darg.Core.Remote.Adapters;
using Darg.Core;

namespace Darg.Core.Tests;

/// <summary>An <see cref="IHubCli"/> with no process: answers from a function and records what it was asked (WOR-0497).</summary>
public sealed class FakeHubCli(Func<HubCall, (int Code, string Output)> answer) : IHubCli
{
    public List<HubCall> Calls { get; } = [];

    public (int Code, string Output) Run(HubCall call)
    {
        lock (Calls) Calls.Add(call);
        return answer(call);
    }
}

/// <summary>The cases every <see cref="IHubCli"/> keeps, run against the real adapter and the fake, so the fake can't drift.</summary>
public abstract class HubCliContract
{
    /// <summary>One whose "dotnet --version" answers 0 and a version, and whose other programs aren't there.</summary>
    protected abstract IHubCli Make();

    [Fact]
    public void A_program_that_runs_answers_its_exit_code_and_output()
    {
        var (code, output) = Make().Run(new HubCall("dotnet", ["--version"]));
        Assert.Equal(0, code);
        Assert.Matches(@"^\d+\.\d+", output.Trim());
    }

    [Fact]
    public void A_program_that_is_not_there_answers_minus_one_and_says_so()
    {
        var (code, output) = Make().Run(new HubCall("darg-no-such-program", []));
        Assert.Equal(-1, code);
        Assert.EndsWith("isn't installed or isn't on PATH.", output);
    }
}

public sealed class ProcessHubCliContract : HubCliContract
{
    protected override IHubCli Make() => new ProcessHubCli();
}

public sealed class FakeHubCliContract : HubCliContract
{
    protected override IHubCli Make() => new FakeHubCli(c =>
        c.Exe == "dotnet" ? (0, "10.0.404\n") : (-1, $"{c.Exe} isn't installed or isn't on PATH."));
}

/// <summary>GitHub and GitLab reads through the fake: no gh, no glab, no process.</summary>
public sealed class HubThroughFakeTests
{
    [Fact]
    public void A_gitlab_origin_is_read_with_glab_given_its_host()
    {
        var fake = new FakeHubCli(c => c switch
        {
            { Exe: "git" } => (0, "git@gitlab.example.com:group/proj.git\n"),
            { Exe: "glab" } when c.Args[1].Contains("merge_requests") => (0, """[{"iid":4,"title":"A change","web_url":"u","author":{"username":"me"},"labels":["x"],"description":"d"}]"""),
            { Exe: "glab" } when c.Args[1].Contains("pipelines") => (0, """[{"id":9,"status":"failed","ref":"main","web_url":"p"}]"""),
            _ => (0, "[]"),
        });
        var repo = GitHub.Load("somewhere", null, fake);
        Assert.True(repo.IsGitLab);
        Assert.Equal("group", repo.Owner);
        Assert.Equal("A change", Assert.Single(repo.Pulls).Title);
        var run = Assert.Single(repo.Runs);
        Assert.Equal("failure", run.State);
        Assert.All(fake.Calls.Where(c => c.Exe == "glab"), c => Assert.Equal("gitlab.example.com", c.Env!["GITLAB_HOST"]));
        Assert.Empty(repo.Error);
    }

    [Fact]
    public void A_glab_that_is_not_installed_says_how_to_get_it()
    {
        var fake = new FakeHubCli(c => c.Exe == "git" ? (0, "https://gitlab.com/g/p.git") : (-1, "glab isn't installed or isn't on PATH."));
        var repo = GitHub.Load("somewhere", null, fake);
        Assert.Contains("glab auth login", repo.Error);
    }

    [Fact]
    public void An_origin_on_neither_host_is_said_so_and_asks_nothing_else()
    {
        var fake = new FakeHubCli(c => (0, "https://example.org/x/y.git"));
        var repo = GitHub.Load("somewhere", null, fake);
        Assert.Contains("isn't on GitHub or GitLab", repo.Error);
        Assert.All(fake.Calls, c => Assert.Equal("git", c.Exe));
    }

    [Fact]
    public void A_private_repo_reads_as_private_with_the_accounts_token_for_that_call_only()
    {
        var account = "acct-" + Guid.NewGuid().ToString("N")[..8];
        var fake = new FakeHubCli(c => c.Args[0] == "auth" ? (0, "tok123\n") : (0, "PRIVATE\n"));
        var seen = GitHub.Visibility("o", "r" + Guid.NewGuid().ToString("N")[..6], account, cli: fake);
        Assert.Equal(RepoVisibility.Private, seen);
        Assert.Contains(fake.Calls, c => c.Args[0] == "repo" && c.Token == "tok123");
    }

    [Fact]
    public void A_missing_repo_reads_as_missing_and_a_dead_gh_as_unknown()
    {
        var name = "r" + Guid.NewGuid().ToString("N")[..6];
        Assert.Equal(RepoVisibility.Missing,
            GitHub.Visibility("o", name, null, cli: new FakeHubCli(_ => (1, "GraphQL: Could not resolve to a Repository"))));
        Assert.Equal(RepoVisibility.Unknown,
            GitHub.Visibility("o", name + "u", null, cli: new FakeHubCli(_ => (1, "boom"))));
    }

    /// <summary>WOR-0508: the real adapter is named only inside Adapters; everything else takes an <see cref="IHubCli"/>.</summary>
    [Fact]
    public void No_src_file_outside_Adapters_names_ProcessHubCli()
    {
        var d = new DirectoryInfo(AppContext.BaseDirectory);
        while (d is not null && !File.Exists(Path.Combine(d.FullName, "Darg.sln"))) d = d.Parent;
        Assert.NotNull(d);
        var sep = Path.DirectorySeparatorChar;
        var named = Directory.EnumerateFiles(Path.Combine(d!.FullName, "src"), "*.cs", SearchOption.AllDirectories)
            .Where(f => !f.Contains($"{sep}obj{sep}") && !f.Contains($"{sep}bin{sep}") && !f.Contains($"{sep}Adapters{sep}"))
            .Where(f => File.ReadAllText(f).Contains("ProcessHubCli"))
            .Select(Path.GetFileName).ToList();
        Assert.Empty(named);
    }
}