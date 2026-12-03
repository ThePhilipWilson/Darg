using Darg.Core;

namespace Darg.Core.Tests;

/// <summary>PRO-0010: what a change to a running project's project.json means, told from the file before and after.</summary>
public class ProjectFileWatchTests
{
    static ProjectConfig Running() => new()
    {
        Id = "proj", Name = "Proj", Color = "#e07ab8", Repos = [@"C:\work\repo"],
        Commands = [new SavedCommand { Name = "Build", Command = "dotnet build", Cwd = @"C:\work\repo\src" }],
        Commits = new() { ["repo"] = "never" },
    };

    static string File(string rule = "never", string name = "Proj", string extra = "") => $$"""
        {
          "version": 1, "id": "proj", "name": "{{name}}", "color": "#e07ab8",
          "commands": [{ "name": "Build", "command": "dotnet build", "cwd": "src" }],
          "commits": { "repo": "{{rule}}" },
          "repos": [{ "folder": "repo" }]{{extra}}
        }
        """;

    [Fact]
    public void A_changed_commit_rule_is_named_and_comes_back_in_a_copy()
    {
        var running = Running();
        var change = ProjectFileWatch.Changed(running, File(), File("push"));

        Assert.NotNull(change);
        Assert.Null(change.Error);
        Assert.Equal(["commit rules"], change.Changed);
        Assert.Equal("push", change.Config.Commits!["repo"]);
        Assert.Equal("never", running.Commits!["repo"]); // the running project isn't touched
    }

    [Fact]
    public void The_same_text_or_a_change_to_nothing_Darg_uses_is_no_change()
    {
        Assert.Null(ProjectFileWatch.Changed(Running(), File(), File()));
        // laid out differently, a comment, a newer Darg's key, another machine's repo: nothing to reload
        var other = "// a note\n" + File(extra: """, "newerKey": 3""").Replace("""[{ "folder": "repo" }]""", """[{ "folder": "repo" }, { "folder": "site" }]""");
        Assert.Null(ProjectFileWatch.Changed(Running(), File(), other));
    }

    [Fact]
    public void What_changed_is_told_by_the_two_files_not_by_this_machines_copy()
    {
        // the running copy keeps an absolute cwd the file writes relative: a rule change is still only a rule change
        var change = ProjectFileWatch.Changed(Running(), File(), File("push", name: "Renamed"));

        Assert.Equal(["name", "commit rules"], change!.Changed);
        Assert.Equal("name and commit rules", change.What);
    }

    [Fact]
    public void With_no_file_before_the_running_copy_is_the_baseline()
    {
        var change = ProjectFileWatch.Changed(Running(), null, File("push"));

        Assert.Contains("commit rules", change!.Changed);
    }

    [Fact]
    public void A_rule_keyed_by_path_here_and_by_repo_name_in_the_file_is_no_change()
    {
        // instance.json's leftovers key a rule by the repo's full path; project.json by its folder name (PRO-0003)
        var running = Running();
        running.Commits = new() { [@"C:\work\repo"] = "never" };
        running.Commands[0].Cwd = "src"; // the repo isn't on this disk, so an absolute cwd couldn't be made relative here

        Assert.Null(ProjectFileWatch.Changed(running, null, File()));
        Assert.Equal(["commit rules"], ProjectFileWatch.Changed(running, null, File("push"))!.Changed);
    }

    [Fact]
    public void A_broken_file_is_an_error_and_a_missing_or_foreign_one_changes_nothing()
    {
        var broken = ProjectFileWatch.Changed(Running(), File(), "{ \"id\": ");
        Assert.NotNull(broken!.Error);
        Assert.Contains(ProjectFile.FileName, broken.Error);

        Assert.Null(ProjectFileWatch.Changed(Running(), File(), null)); // deleted: the settings stay
        Assert.Null(ProjectFileWatch.Changed(Running(), File(), File("push").Replace("\"proj\"", "\"another\"")));
    }

    [Fact]
    public void Darg_s_own_write_is_known_once()
    {
        var folder = Path.Combine(Path.GetTempPath(), "darg-pfw-" + Guid.NewGuid().ToString("N")[..8]);
        try
        {
            var path = ProjectFile.PathIn(folder);
            var f = new ProjectFile { Id = "proj", Name = "Proj" };
            Assert.True(f.Write(path).Wrote);
            var text = System.IO.File.ReadAllText(path);

            Assert.False(ProjectFile.TakeWritten(path, text + " ")); // another text: not Darg's, and the record is gone
            Assert.False(ProjectFile.TakeWritten(path, text));
            f.Name = "Again";
            f.Write(path);
            Assert.True(ProjectFile.TakeWritten(path, System.IO.File.ReadAllText(path)));
        }
        finally { if (Directory.Exists(folder)) Directory.Delete(folder, true); }
    }
}
