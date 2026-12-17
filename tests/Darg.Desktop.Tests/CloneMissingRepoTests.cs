using System.Text.Json.Nodes;
using Avalonia.Headless.XUnit;
using Darg.Core;

namespace Darg.Desktop.Tests;

public sealed class CloneMissingRepoTests
{
    static string BareRemote(DargApp app)
    {
        var work = Directory.CreateDirectory(Path.Combine(app.Folder, "remote-work")).FullName;
        Git(work, "init", "-q", "-b", "main");
        File.WriteAllText(Path.Combine(work, "README.md"), "# Workspace\n");
        Git(work, "add", ".");
        Git(work, "-c", "user.name=t", "-c", "user.email=t@example.com", "commit", "-q", "-m", "first");
        var bare = Path.Combine(app.Folder, "remotes", "Workspace.git");
        Directory.CreateDirectory(Path.GetDirectoryName(bare)!);
        Git(app.Folder, "clone", "-q", "--bare", work, bare);
        return bare.Replace('\\', '/');
    }

    static void Git(string dir, params string[] args)
    {
        var r = GitRunner.Default.Run(dir, args);
        Assert.True(r.Ok, $"git {string.Join(' ', args)}: {r.Text}");
    }

    [AvaloniaFact]
    public async Task A_missing_repo_clones_through_the_button_and_then_shows_as_present()
    {
        using var app = DargApp.Make();
        var remote = BareRemote(app);
        var dargFolder = Directory.CreateDirectory(Path.Combine(app.Repo, ProjectData.FolderName)).FullName;
        File.WriteAllText(ProjectFile.PathIn(dargFolder), $$"""
            { "id": "proj", "name": "Proj", "color": "#e07ab8",
              "repos": [ { "folder": "repo" }, { "folder": "Workspace", "remote": "{{remote}}" } ] }
            """);
        await app.Start();

        Assert.Contains("Not on this machine: Workspace", app.Project.Code!.MissingText);
        Assert.Contains(remote, app.Agents.MissingRepoText);
        app.Project.OpenCommand.Execute("Agents");
        await DargApp.Settle();
        app.Shot("agents-missing");

        app.Main.OpenSetupCommand.Execute(null);
        await DargApp.Settle();
        var setup = app.Main.Setup!;
        var proj = Assert.Single(setup.Projects);
        var row = Assert.Single(proj.Missing);
        Assert.Equal(("Workspace", remote), (row.Folder, row.Remote));
        Assert.True(row.CanClone);
        app.Shot("setup-missing");

        var into = Path.GetDirectoryName(Path.GetFullPath(app.Repo))!;
        setup.PickFolder = (_, _) => throw new InvalidOperationException("asked for a folder though a repo of the project is here");
        var instanceBefore = File.ReadAllText(Path.Combine(app.Home, "instance.json"));
        var taken = Directory.CreateDirectory(Path.Combine(into, "Workspace")).FullName;
        File.WriteAllText(Path.Combine(taken, "something.txt"), "in the way");
        await row.CloneCommand.ExecuteAsync(null);
        Assert.True(row.HasError);
        Assert.Contains("Couldn't clone Workspace", row.Error);
        Assert.Equal(instanceBefore, File.ReadAllText(Path.Combine(app.Home, "instance.json")));
        Assert.DoesNotContain("Workspace", proj.ReposText);
        Assert.Same(row, Assert.Single(proj.Missing));
        File.Delete(Path.Combine(taken, "something.txt"));
        Directory.Delete(taken);

        var badRow = new ViewModels.MissingRepoRow(proj, new MissingRepo("Workspace", remote + "-gone"));
        await badRow.CloneCommand.ExecuteAsync(null);
        Assert.Contains("Couldn't clone Workspace", badRow.Error);
        Assert.False(Directory.Exists(Path.Combine(into, "Workspace")));
        Assert.Equal(instanceBefore, File.ReadAllText(Path.Combine(app.Home, "instance.json")));
        app.Shot("clone-failed");

        await row.CloneCommand.ExecuteAsync(null);
        var cloned = Path.Combine(into, "Workspace");
        Assert.True(File.Exists(Path.Combine(cloned, "README.md")), row.Error);
        Assert.Empty(proj.Missing);
        Assert.Contains("Cloned Workspace", proj.CloneNote);
        var instance = JsonNode.Parse(File.ReadAllText(Path.Combine(app.Home, "instance.json")))!;
        var repos = instance["projects"]![0]!["repos"]!.AsArray().Select(r => Path.GetFullPath((string)r!)).ToList();
        Assert.Equal([Path.GetFullPath(app.Repo), Path.GetFullPath(cloned)], repos);
        Assert.NotNull(app.Main.Setup);
        app.Shot("setup-cloned");

        Assert.Equal(2, app.Project.Config.Repos.Count);
        Assert.False(app.Project.Code!.HasMissing);
        Assert.False(app.Agents.HasMissingRepo);
    }
}
