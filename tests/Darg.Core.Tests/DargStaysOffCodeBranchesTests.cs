using System.Diagnostics;
using Xunit;

namespace Darg.Core.Tests;

/// <summary>DAR-0001 (the darg-on-its-own-branch plan): Darg's own boards and cards stay off its code branches.
/// DAR-0003 had force-added .darg/tasks and taken it back in with a .gitignore rule, and a checkout of a branch that
/// tracked it in the main checkout deleted 210 card files, since git overwrites and removes ignored files without
/// asking. So nothing under .darg is tracked here, and the .darg/ line Darg writes into .git/info/exclude is left to
/// keep every file there (cards included) out of an agent's git add -A.</summary>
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
        Assert.Equal("", Git(Root(), "ls-files", "--", ".darg").Trim());
    }

    [Fact]
    public void New_cards_stay_ignored_with_the_repos_gitignore()
    {
        var repo = Directory.CreateDirectory(Path.Combine(_dir, "repo")).FullName;
        var instance = Directory.CreateDirectory(Path.Combine(_dir, "inst")).FullName;
        Git(repo, "init", "-q", ".");
        File.Copy(Path.Combine(Root(), ".gitignore"), Path.Combine(repo, ".gitignore"));
        new InstanceConfig { Projects = [new() { Id = "p", Name = "P", Repos = [repo] }] }.Save(instance);

        // Darg makes .darg as it does on every machine, excluding it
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
        var psi = new ProcessStartInfo("git") { WorkingDirectory = cwd, RedirectStandardOutput = true, RedirectStandardError = true, UseShellExecute = false };
        foreach (var a in args) psi.ArgumentList.Add(a);
        using var p = Process.Start(psi)!;
        var output = p.StandardOutput.ReadToEnd();
        var error = p.StandardError.ReadToEnd();
        p.WaitForExit();
        if (p.ExitCode != 0) throw new InvalidOperationException($"git {string.Join(' ', args)}: {error}");
        return output;
    }

    public void Dispose()
    {
        try { Directory.Delete(_dir, true); } catch (Exception) { }
    }
}
