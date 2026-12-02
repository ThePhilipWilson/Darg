using Darg.Core;

namespace Darg.Core.Tests;

public class CommitsTests
{
    static ProjectConfig With(params (string Folder, string Rule)[] rules) =>
        new() { Commits = rules.ToDictionary(r => r.Folder, r => r.Rule) };

    [Fact]
    public void EachRepoHasItsOwnRule()
    {
        var p = With(("D:/Code/Bench", "push"), ("D:/Web/Site", "ask"), ("D:/Web/Workspace", "commit"));
        Assert.Equal(CommitRule.Push, Commits.For(p, "D:/Code/Bench"));
        Assert.Equal(CommitRule.Ask, Commits.For(p, @"D:\Web\Site\"));
        Assert.Equal(CommitRule.Commit, Commits.For(p, "d:/web/workspace"));
        Assert.Null(Commits.For(p, "D:/Web"));
    }

    [Fact]
    public void AFolderRuleCoversWhatIsInsideIt_DeepestWins()
    {
        var p = With(("D:/vault", "never"), ("D:/vault/Code/Bench", "push"));
        Assert.Equal(CommitRule.Never, Commits.For(p, "D:/vault/Tatty/tasks"));
        Assert.Equal(CommitRule.Push, Commits.For(p, "D:/vault/Code/Bench/docs"));
        // a sibling whose name starts the same is not inside
        Assert.Null(Commits.For(p, "D:/vaultish"));
    }

    [Fact]
    public void NoRulesOrABadRuleIsNoRule()
    {
        Assert.Null(Commits.For(new ProjectConfig(), "D:/x"));
        Assert.Null(Commits.For(With(("D:/x", "sometimes")), "D:/x"));
        Assert.Null(Commits.For(With(("D:/x", "1")), "D:/x"));
        Assert.Equal(CommitRule.Ask, Commits.For(With(("D:/x", " ASK ")), "D:/x"));
    }

    [Fact]
    public void SetupTextRoundTrips()
    {
        var text = "push D:/Code/Bench\nask   D:/Web/Site\n\nnever C:/Program Files/Thing";
        var map = Commits.ParseText(text)!;
        Assert.Equal("push", map["D:/Code/Bench"]);
        Assert.Equal("ask", map["D:/Web/Site"]);
        Assert.Equal("never", map["C:/Program Files/Thing"]);
        Assert.Equal(map, Commits.ParseText(Commits.Render(map)));
    }

    [Fact]
    public void ALineWithoutARuleIsReadAsAsk_ARuleWithoutAFolderIsDropped()
    {
        var map = Commits.ParseText("D:/Forgot/Rule\npush\npsuh D:/Typo")!;
        Assert.Equal("ask", map["D:/Forgot/Rule"]);
        Assert.Equal("ask", map["psuh D:/Typo"]);
        Assert.Equal(2, map.Count);
        Assert.Null(Commits.ParseText("  \n "));
    }

    [Fact]
    public void DescribeSaysWhatToDo()
    {
        Assert.Contains("push it without asking", Commits.Describe(CommitRule.Push, "D:/a"));
        Assert.Contains("never push", Commits.Describe(CommitRule.Commit, "D:/a"));
        Assert.Contains("AskUserQuestion", Commits.Describe(CommitRule.Ask, "D:/a"));
        Assert.Contains("never commit or push", Commits.Describe(CommitRule.Never, "D:/a"));
        var lines = Commits.Describe(With(("D:/vault/Code", "push"), ("D:/vault", "never"))).ToList();
        Assert.StartsWith("In D:/vault,", lines[0]); // the general rule first, the exception after
    }

    // PRO-0003: in project.json a rule names a repo by its folder name, or docs or boards, so it reads the same on every machine

    static ProjectConfig Machine(string root, string id = "site") => new()
    {
        Id = id, Name = "Site",
        Repos = [Path.Combine(root, "code", "Site"), Path.Combine(root, "web", "Workspace")],
        Docs = Path.Combine(root, "web", "Workspace", "docs"),
        Boards = Path.Combine(root, "vault", "tasks"),
    };

    [Fact]
    public void NamesResolveAgainstThisMachinesPaths()
    {
        var p = Machine("D:/A");
        p.Commits = new() { ["Site"] = "ask", ["workspace"] = "push", ["docs"] = "commit", ["boards"] = "never", ["Workspace/public"] = "never" };
        Assert.Equal(CommitRule.Ask, Commits.For(p, "D:/A/code/Site/src"));
        Assert.Equal(CommitRule.Push, Commits.For(p, "D:/A/web/Workspace"));
        Assert.Equal(CommitRule.Commit, Commits.For(p, @"D:\A\web\Workspace\docs\design")); // docs is deeper than its repo
        Assert.Equal(CommitRule.Never, Commits.For(p, "D:/A/vault/tasks/Main"));
        Assert.Equal(CommitRule.Never, Commits.For(p, "D:/A/web/Workspace/public/img"));
        Assert.Null(Commits.For(p, "D:/A/code"));
        Assert.Contains(Commits.Describe(p), l => l.StartsWith("In D:/A/code/Site, ask with AskUserQuestion"));
        Assert.Contains(Commits.Describe(p), l => l.StartsWith("In D:/A/web/Workspace/public,"));
    }

    [Fact]
    public void FullPathKeysBecomeNamesForTheFile_AndOneNothingHoldsIsKeptAndListed()
    {
        var p = Machine("D:/A");
        p.Commits = new()
        {
            ["D:/A/code/Site"] = "ask", [@"D:\A\web\Workspace\"] = "push", ["D:/A/web/Workspace/docs"] = "commit",
            ["d:/a/vault/tasks"] = "never", ["D:/A/web/Workspace/public"] = "never", ["E:/Elsewhere"] = "push",
        };
        var file = Commits.ForFile(p);
        Assert.Equal(new Dictionary<string, string>
        {
            ["Site"] = "ask", ["Workspace"] = "push", ["docs"] = "commit", ["boards"] = "never", ["Workspace/public"] = "never",
            ["E:/Elsewhere"] = "push",
        }, file);
        Assert.Equal(["E:/Elsewhere"], Commits.Unmatched(p));
        // full paths still work before the split
        Assert.Equal(CommitRule.Push, Commits.For(p, "D:/A/web/Workspace/src"));
    }

    [Fact]
    public void ANameForSomethingTheProjectHasntGotIsListed_AndLeftOutOfTheBriefing()
    {
        var p = Machine("D:/A");
        p.Docs = null;
        p.Commits = new() { ["Site"] = "push", ["Gone"] = "ask", ["docs"] = "commit" };
        Assert.Equal(["Gone", "docs"], Commits.Unmatched(p));
        Assert.Single(Commits.Describe(p));
        Assert.Equal(p.Commits, Commits.ForFile(p)); // kept, never dropped
    }

    [Fact]
    public void ARepoNamedDocsKeepsItsFullPath_DocsMeansTheDocsFolder()
    {
        var p = new ProjectConfig { Repos = ["D:/A/docs"], Docs = "D:/B/docs", Commits = new() { ["D:/A/docs"] = "push", ["D:/B/docs"] = "ask" } };
        Assert.Equal(new Dictionary<string, string> { ["D:/A/docs"] = "push", ["docs"] = "ask" }, Commits.ForFile(p));
        Assert.Equal(["D:/A/docs"], Commits.Unmatched(p));
    }

    [Fact]
    public void TheSameProjectJsonGivesTheRightRuleOnTwoMachines()
    {
        var dir = Path.Combine(Path.GetTempPath(), "darg-commits-" + Guid.NewGuid().ToString("N"));
        try
        {
            // the first machine: today's full-path keys, split out into project.json by a save
            var a = Machine(Path.Combine(dir, "pc"));
            var elsewhere = Path.Combine(dir, "pc", "elsewhere");
            a.Commits = new()
            {
                [a.Repos[0]] = "ask", [a.Repos[1]] = "push", [a.Docs!] = "commit", [a.Boards!] = "never",
                [Path.Combine(a.Repos[1], "public")] = "never", [elsewhere] = "push",
            };
            foreach (var r in a.Repos) Directory.CreateDirectory(r);
            new InstanceConfig { Projects = [a] }.Save(Path.Combine(dir, "pc", "home"));
            var fileA = Path.Combine(a.Repos[0], ".darg", ProjectFile.FileName);
            var read = ProjectFile.Read(fileA).File!;
            Assert.Equal(["Site", "Workspace", "docs", "boards", "Workspace/public", elsewhere], read.Commits.Keys);

            // the second machine: the same repos laid out elsewhere, and only paths in its instance.json
            var mac = Path.Combine(dir, "mac");
            var b = new ProjectConfig
            {
                Id = "site", Repos = [Path.Combine(mac, "Site"), Path.Combine(mac, "deep", "er", "Workspace")],
                Docs = Path.Combine(mac, "notes", "docs"), Boards = Path.Combine(mac, "boards"),
            };
            foreach (var r in b.Repos) Directory.CreateDirectory(r);
            Directory.CreateDirectory(Path.Combine(b.Repos[0], ".darg"));
            File.Copy(fileA, Path.Combine(b.Repos[0], ".darg", ProjectFile.FileName));
            var home = Path.Combine(mac, "home");
            Directory.CreateDirectory(home);
            File.WriteAllText(InstanceConfig.FilePath(home), System.Text.Json.JsonSerializer.Serialize(new
            {
                projects = new[] { new { id = b.Id, repos = b.Repos, docs = b.Docs, boards = b.Boards } },
            }));

            var loaded = InstanceConfig.Load(home).Projects[0];
            Assert.Equal(CommitRule.Ask, Commits.For(loaded, Path.Combine(b.Repos[0], "src")));
            Assert.Equal(CommitRule.Push, Commits.For(loaded, b.Repos[1]));
            Assert.Equal(CommitRule.Never, Commits.For(loaded, Path.Combine(b.Repos[1], "public", "img")));
            Assert.Equal(CommitRule.Commit, Commits.For(loaded, Path.Combine(b.Docs, "design")));
            Assert.Equal(CommitRule.Never, Commits.For(loaded, Path.Combine(b.Boards, "Main")));
            Assert.Null(Commits.For(loaded, a.Repos[0])); // the first machine's paths mean nothing here
            Assert.Equal([elsewhere], Commits.Unmatched(loaded)); // the one key no folder held, kept and listed
            Assert.Contains(Commits.Describe(loaded), l => l.StartsWith($"In {b.Repos[0].Replace('\\', '/')}, ask"));
        }
        finally { try { Directory.Delete(dir, true); } catch { } }
    }

    [Fact]
    public void InstanceJsonKeepsTheRules()
    {
        var dir = Path.Combine(Path.GetTempPath(), "wb-commits-" + Guid.NewGuid().ToString("N"));
        try
        {
            new InstanceConfig { Projects = [new ProjectConfig { Id = "a", Commits = new() { ["D:/Code/Bench"] = "push" } }] }.Save(dir);
            Assert.Contains("\"commits\"", File.ReadAllText(InstanceConfig.FilePath(dir)));
            Assert.Equal(CommitRule.Push, Commits.For(InstanceConfig.Load(dir).Projects[0], "D:/Code/Bench"));
        }
        finally { Directory.Delete(dir, true); }
    }
}
