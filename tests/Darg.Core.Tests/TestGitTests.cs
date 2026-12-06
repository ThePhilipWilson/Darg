using Darg.Core;

namespace Darg.Core.Tests;

/// <summary>WOR-0356: the test process's cheaper git (<see cref="FastGit"/>) and <see cref="TwoMachines"/> made by copying
/// a template rather than with twenty git calls a test.</summary>
public class TestGitTests
{
    [Fact]
    public void A_copied_pair_is_its_own_two_machines_and_names_nothing_of_the_template()
    {
        using var m = new TwoMachines();
        var template = TwoMachines.Template.Value;
        Assert.NotEqual(template, Path.GetDirectoryName(Path.GetDirectoryName(m.Pc.Repo)));

        // no file outside objects still names the template's folder, in any spelling
        var root = Path.GetDirectoryName(Path.GetDirectoryName(m.Pc.Repo))!;
        foreach (var f in Directory.EnumerateFiles(root, "*", SearchOption.AllDirectories))
        {
            if (f.Contains($"{Path.DirectorySeparatorChar}objects{Path.DirectorySeparatorChar}")) continue;
            var text = File.ReadAllText(f);
            Assert.DoesNotContain(Path.GetFileName(template), text, StringComparison.OrdinalIgnoreCase);
        }

        // each .darg is a worktree of its own machine's repo, and each origin is this pair's remote
        foreach (var side in new[] { m.Pc, m.Mac })
        {
            var common = side.Git("rev-parse", "--path-format=absolute", "--git-common-dir").Trim();
            Assert.Equal(Path.GetFullPath(Path.Combine(side.Repo, ".git")), Path.GetFullPath(common), ignoreCase: true);
            Assert.Equal(Path.GetFullPath(m.Remote), Path.GetFullPath(TwoMachines.Git(side.Repo, "remote", "get-url", "origin").Trim()), ignoreCase: true);
            Assert.Equal("darg", side.Git("branch", "--show-current").Trim());
            var list = TwoMachines.Git(side.Repo, "worktree", "list", "--porcelain");
            Assert.DoesNotContain("prunable", list);
        }

        // and they sync: a card made on the PC arrives on the Mac, and the template's remote never sees it
        m.Pc.Write(TwoMachines.Side.Card("SYN-0001", "Copied"), "# SYN-0001\n");
        Assert.Equal(SyncKind.Synced, m.Pc.Round().State.Kind);
        Assert.Equal(SyncKind.Synced, m.Mac.Round().State.Kind);
        Assert.Equal("# SYN-0001\n", m.Mac.Read(TwoMachines.Side.Card("SYN-0001", "Copied")));
        Assert.NotEqual(0, TwoMachines.TryGit(Path.Combine(template, "remote.git"), "cat-file", "-e", "darg:" + TwoMachines.Side.Card("SYN-0001", "Copied")).Code);
    }

    [Fact]
    public void Two_copies_are_apart()
    {
        using var a = new TwoMachines();
        using var b = new TwoMachines();
        a.Pc.Write("tasks/Main/a.md", "a");
        Assert.Equal(SyncKind.Synced, a.Pc.Round().State.Kind);
        Assert.Null(b.OnRemote("tasks/Main/a.md"));
        Assert.Equal("a", a.OnRemote("tasks/Main/a.md"));
    }

    [Fact]
    public void Git_in_tests_skips_the_launcher_and_auto_maintenance()
    {
        Assert.NotNull(FastGit.ConfigFile);
        Assert.Equal(FastGit.ConfigFile, Environment.GetEnvironmentVariable("GIT_CONFIG_SYSTEM"));
        var dir = Directory.CreateTempSubdirectory("darg-fastgit-").FullName;
        try
        {
            TwoMachines.Git(dir, "init", "-q");
            Assert.Equal("false", TwoMachines.Git(dir, "config", "maintenance.auto").Trim());
            Assert.Equal("0", TwoMachines.Git(dir, "config", "gc.auto").Trim());
            // the real system config is still read through the include
            if (OperatingSystem.IsWindows())
            {
                Assert.Contains("[include]", File.ReadAllText(FastGit.ConfigFile!));
                var first = (Environment.GetEnvironmentVariable("PATH") ?? "").Split(';')[0];
                Assert.True(!first.EndsWith(@"\cmd", StringComparison.OrdinalIgnoreCase), $"PATH starts {first}");
            }
        }
        finally { try { Directory.Delete(dir, true); } catch (IOException) { } catch (UnauthorizedAccessException) { } }
    }
}
