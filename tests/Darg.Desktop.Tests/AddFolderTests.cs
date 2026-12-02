using Avalonia.Headless.XUnit;
using Darg.Core;

namespace Darg.Desktop.Tests;

/// <summary>PRO-0006: a folder whose repo holds a .darg/project.json is added as that project, keeping its id; one naming a
/// project already in Setup selects it rather than adding it twice.</summary>
public sealed class AddFolderTests
{
    /// <summary>A git repo at <paramref name="rel"/> under the test's folder, holding a project.json with this id and name.</summary>
    static string SharedRepo(DargApp app, string rel, string id, string name)
    {
        var repo = Directory.CreateDirectory(Path.Combine(app.Folder, rel)).FullName;
        Directory.CreateDirectory(Path.Combine(repo, ".git"));
        Directory.CreateDirectory(Path.Combine(repo, ProjectData.FolderName));
        File.WriteAllText(Path.Combine(repo, ProjectData.FolderName, ProjectFile.FileName), $$"""
            { "id": "{{id}}", "name": "{{name}}", "commands": [ { "name": "Test", "command": "pwsh -File tools/test.ps1" } ],
              "commits": { "{{Path.GetFileName(repo)}}": "push" } }
            """);
        return repo;
    }

    [AvaloniaFact]
    public async Task A_folder_with_a_project_json_keeps_its_id_and_adding_it_again_selects_it()
    {
        using var app = DargApp.Make();
        await app.Start();
        app.Main.OpenSetupCommand.Execute(null);
        var setup = app.Main.Setup!;
        var proj = Assert.Single(setup.Projects);

        // the project already here, in another folder (a second clone): selected, not added
        setup.Selected = null;
        setup.AddFolder(SharedRepo(app, "clone/Proj", "proj", "Proj"));
        Assert.Single(setup.Projects);
        Assert.Same(proj, setup.Selected);
        Assert.Contains("already a project here", setup.Error);

        // a new one: its id, name, commands and rule from the file, and the Found text saying so
        var shared = SharedRepo(app, "code/Shared", "workbench", "Darg");
        setup.AddFolder(shared);
        Assert.Equal(2, setup.Projects.Count);
        var added = setup.Selected!;
        Assert.NotSame(proj, added);
        Assert.Equal("", setup.Error);
        var config = added.ToConfig();
        Assert.Equal(("workbench", "Darg"), (config.Id, config.Name));
        Assert.Equal("Test", Assert.Single(config.Commands).Name);
        Assert.Equal("push", config.Commits!["Shared"]);
        Assert.Contains("Read .darg/project.json: Darg (id workbench), 1 command, 1 commit rule", added.Found);
        app.Shot("added");

        // added again from a second clone before saving: the one just added is selected
        setup.Selected = proj;
        setup.AddFolder(SharedRepo(app, "elsewhere/Shared", "workbench", "Darg"));
        Assert.Equal(2, setup.Projects.Count);
        Assert.Same(added, setup.Selected);
        Assert.Contains("Darg (id workbench), already a project here", setup.Error);

        // saved, the id stands
        setup.SaveCommand.Execute(null);
        Assert.Contains(app.Main.Projects, p => p.Config.Id == "workbench");
    }
}
