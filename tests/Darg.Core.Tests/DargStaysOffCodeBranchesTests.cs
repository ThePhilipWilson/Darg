using System.Diagnostics;
using Xunit;

namespace Darg.Core.Tests;

public sealed class DargStaysOffCodeBranchesTests : IDisposable
{
    readonly string _dir = Directory.CreateTempSubdirectory("wb-dargoff-").FullName;

    static string Root()
    {
        var d = new DirectoryInfo(AppContext.BaseDirectory);
        while (d is not null && !File.Exists(Path.Combine(d.FullName, "Darg.sln"))) d = d.Parent;
        return d!.FullName;
    }

    [Fact]
    public void This_repo_tracks_nothing_under_dot_darg()
    {
        Assert.True(Git(Root(), "ls-files", "--", ".darg").Trim() == "", "Rule: .darg is Darg's own worktree on the darg branch; a code branch never tracks it, and nobody but Darg adds or commits it (docs/features/core-and-projects.md, docs/rules.md).");
    }

    [Fact]
    public void New_cards_stay_ignored_with_the_repos_gitignore()
    {
        var repo = Directory.CreateDirectory(Path.Combine(_dir, "repo")).FullName;
        var instance = Directory.CreateDirectory(Path.Combine(_dir, "inst")).FullName;
        Git(repo, "init", "-q", ".");
        File.Copy(Path.Combine(Root(), ".gitignore"), Path.Combine(repo, ".gitignore"));
        new InstanceConfig { Projects = [new() { Id = "p", Name = "P", Repos = [repo] }] }.Save(instance, Darg.Core.Platform.Adapters.DiskFileStore.Instance);

        var reports = Directory.CreateDirectory(ReportStore.FolderFor("p", instance)).FullName;
        Assert.Contains(".darg/", File.ReadAllLines(Path.Combine(repo, ".git", "info", "exclude")));
        File.WriteAllText(Path.Combine(reports, "r.md"), "report");
        var items = Directory.CreateDirectory(Path.Combine(repo, ".darg", "tasks", "Main", "items")).FullName;
        File.WriteAllText(Path.Combine(repo, ".darg", "tasks", "Main", "board.json"), "{}");
        File.WriteAllText(Path.Combine(items, "WOR-0001 - a card made today.md"), "# WOR-0001: a card made today\n");

        var seen = Git(repo, "status", "--porcelain", "--untracked-files=all").Split('\n').Select(l => l.Trim()).ToList();
        Assert.DoesNotContain(seen, l => l.Contains(".darg"));
        Assert.Contains("?? .gitignore", seen);
    }

    static string Git(string cwd, params string[] args)
    {
        var (o, e, code) = BoundedGit.Git(cwd, args, before: null);
        if (code != 0) throw new InvalidOperationException($"git {string.Join(' ', args)}: {e}");
        return o;
    }

    public void Dispose()
    {
        try { Directory.Delete(_dir, true); } catch (Exception) { }
    }
}
