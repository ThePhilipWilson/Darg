using Darg.Core;

namespace Darg.Core.Tests;

public class SharedSettingsTests : IDisposable
{
    readonly string _root = Directory.CreateTempSubdirectory("darg-shared-").FullName;

    public void Dispose()
    {
        try { Directory.Delete(_root, true); } catch (IOException) { }
    }

    ProjectConfig Project(string id = "proj")
    {
        var repo = Directory.CreateDirectory(Path.Combine(_root, "repo")).FullName;
        Directory.CreateDirectory(Path.Combine(repo, ".git"));
        return new ProjectConfig
        {
            Id = id, Name = "Proj", Repos = [repo], Docs = Path.Combine(_root, "docs"),
            Commands = [new SavedCommand { Name = "Web", Command = "npm run dev", Cwd = Path.Combine(repo, "web") }],
        };
    }

    [Fact]
    public void A_cwd_spelt_relative_or_absolute_is_no_change()
    {
        var a = Project();
        var b = Project();
        b.Commands[0].Cwd = "web";
        Assert.True(SharedSettings.Same(a, b));
        b.Commands[0].Cwd = "api";
        Assert.Equal(["commands"], SharedSettings.Changed(a, b));
        Assert.False(SharedSettings.Same(a, b));
    }

    [Fact]
    public void A_folder_change_is_this_machine_s_part_only()
    {
        var a = Project();
        var b = Project();
        b.Docs = Path.Combine(_root, "elsewhere");
        Assert.True(SharedSettings.SharedSame(a, b));
        Assert.False(SharedSettings.Same(a, b));
        Assert.DoesNotContain("commands", SharedSettings.Machine(a));
        Assert.Contains("docs", SharedSettings.Machine(a));
    }

    [Fact]
    public void A_commit_rule_on_the_repo_s_full_path_or_its_name_is_no_change()
    {
        var a = Project();
        a.Commits = new() { [a.Repos[0]] = "push" };
        var b = Project();
        b.Commits = new() { ["repo"] = "push" };
        Assert.True(SharedSettings.Same(a, b));
        b.Commits["repo"] = "ask";
        Assert.Equal(["commits"], SharedSettings.Changed(a, b));
    }

    [Fact]
    public void No_commit_rules_and_empty_rules_are_the_same()
    {
        var a = Project();
        var b = Project();
        b.Commits = [];
        Assert.True(SharedSettings.Same(a, b));
    }

    [Fact]
    public void An_untouched_setting_is_taken_from_the_file_and_an_edited_one_stands()
    {
        var opened = Project();
        Assert.True(ProjectData.WriteSettings(opened, _root));
        var path = ProjectData.SettingsFile(opened)!;
        var file = ProjectFile.Read(path, Darg.Core.Platform.Adapters.DiskFileStore.Instance).File!;
        file.Name = "Renamed there";
        file.Commands = [new ProjectCommand { Name = "Web", Command = "npm run start" }];
        file.Write(path, Darg.Core.Platform.Adapters.DiskFileStore.Instance);

        var edited = Project();
        edited.Name = "Renamed here";
        var taken = SharedSettings.TakeUnchanged(edited, opened, _root, Darg.Core.Platform.Adapters.DiskFileStore.Instance);

        Assert.Equal(["commands"], taken);
        Assert.Equal("Renamed here", edited.Name);
        Assert.Equal("npm run start", Assert.Single(edited.Commands).Command);
    }

    [Fact]
    public void Nothing_is_taken_without_a_file_or_from_another_project_s()
    {
        var opened = Project();
        var edited = Project();
        Assert.Empty(SharedSettings.TakeUnchanged(edited, opened, _root, Darg.Core.Platform.Adapters.DiskFileStore.Instance));
        Assert.True(ProjectData.WriteSettings(Project("other"), _root));
        Assert.Empty(SharedSettings.TakeUnchanged(edited, opened, _root, Darg.Core.Platform.Adapters.DiskFileStore.Instance));
        Assert.Equal("npm run dev", edited.Commands[0].Command);
    }

    [Fact]
    public void The_line_says_where_the_settings_go()
    {
        var p = Project();
        var before = SharedSettings.Place(p, Darg.Core.Platform.Adapters.DiskFileStore.Instance);
        Assert.True(before.Shared);
        Assert.Null(before.File);
        Assert.Contains("written there when you save", before.Line);

        ProjectData.WriteSettings(p, _root);
        var after = SharedSettings.Place(p, Darg.Core.Platform.Adapters.DiskFileStore.Instance);
        Assert.Equal(ProjectData.SettingsFile(p), after.File);

        File.WriteAllText(after.File!, "{ not json");
        var broken = SharedSettings.Place(p, Darg.Core.Platform.Adapters.DiskFileStore.Instance);
        Assert.False(broken.Shared);
        Assert.Equal(after.File, broken.File);
        Assert.Contains("won't read", broken.Line);

        var nowhere = SharedSettings.Place(new ProjectConfig { Id = "proj", Repos = [Path.Combine(_root, "missing")] }, Darg.Core.Platform.Adapters.DiskFileStore.Instance);
        Assert.False(nowhere.Shared);
        Assert.Contains("No repo", nowhere.Line);
    }

    [Theory]
    [InlineData(null, null, null, "None set")]
    [InlineData("npm run dev", ".", null, "npm run dev")]
    [InlineData("npm run dev", "web", "http://localhost:5173", "npm run dev in web at http://localhost:5173")]
    [InlineData(null, null, "http://localhost:8080", "at http://localhost:8080")]
    public void The_preview_reads_as_a_line(string? command, string? cwd, string? url, string expected)
    {
        var preview = command is null && url is null ? null : new PreviewConfig { Command = command, Cwd = cwd, Url = url };
        Assert.StartsWith(expected, SharedSettings.PreviewLine(preview));
    }
}
