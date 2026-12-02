using System.Text.Json.Nodes;
using Avalonia.Headless.XUnit;
using Darg.Core;
using Darg.Desktop.ViewModels;

namespace Darg.Desktop.Tests;

/// <summary>PRO-0005: Setup saves a project's own settings (name, colour, commands, rules, account, features) to its repo's
/// .darg/project.json and its folders to instance.json, through the one Save path; it says which settings are shared,
/// shows the preview it has no box for and opens project.json.</summary>
public class SetupSplitTests
{
    static string ProjectFilePath(DargApp app) => Path.Combine(app.Repo, ProjectData.FolderName, ProjectFile.FileName);

    /// <summary>The project as it is after a save that split it, with a preview that only project.json can set.</summary>
    static void SplitWithPreview(DargApp app)
    {
        var config = InstanceConfig.Load(app.Home);
        config.Projects[0].Preview = new PreviewConfig { Command = "npm run dev", Cwd = "web", Url = "http://localhost:5173" };
        config.Projects[0].Commands = [new SavedCommand { Name = "Test", Command = "pwsh -File tools/test.ps1" }];
        config.Save(app.Home);
    }

    [AvaloniaFact]
    public async Task A_command_goes_to_project_json_and_a_folder_to_instance_json()
    {
        using var app = DargApp.Make();
        SplitWithPreview(app);
        await app.Start();

        app.Main.OpenSetupCommand.Execute(null);
        var setup = app.Main.Setup!;
        var p = setup.Selected!;
        Assert.True(p.Place.Shared);
        Assert.StartsWith("Kept in repo/.darg/project.json", p.Place.Line);
        Assert.Equal(ProjectFilePath(app), p.Place.File);
        Assert.Equal("npm run dev in web at http://localhost:5173", p.PreviewLine);
        app.Shot("setup-shared-line");

        var docs = Directory.CreateDirectory(Path.Combine(app.Folder, "proj", "docs-moved")).FullName;
        p.CommandsText += Environment.NewLine + "Build: dotnet build";
        p.Docs = docs;
        setup.SaveCommand.Execute(null);
        Assert.Null(app.Main.Setup); // saved and closed, not refused

        var shared = JsonNode.Parse(File.ReadAllText(ProjectFilePath(app)))!;
        var commands = shared["commands"]!.AsArray().Select(c => (string)c!["name"]!).ToList();
        Assert.Equal(["Test", "Build"], commands);
        Assert.Equal("npm run dev", (string)shared["preview"]!["command"]!); // kept though Setup has no box for it
        Assert.Null(shared["docs"]);

        var entry = JsonNode.Parse(File.ReadAllText(Path.Combine(app.Home, "instance.json")))!["projects"]![0]!.AsObject();
        Assert.Equal(docs, (string)entry["docs"]!);
        foreach (var key in ProjectData.SharedKeys) Assert.False(entry.ContainsKey(key), $"instance.json still has {key}");
        Assert.Equal(docs, app.Project.Config.Docs);
        Assert.Contains(app.Project.Config.Commands, c => c.Name == "Build");
        Assert.Equal("", app.Crashes());
    }

    [AvaloniaFact]
    public async Task Saving_a_folder_keeps_a_command_the_other_machine_changed_meanwhile()
    {
        using var app = DargApp.Make();
        SplitWithPreview(app);
        await app.Start();
        app.Main.OpenSetupCommand.Execute(null);
        var setup = app.Main.Setup!;

        // a pull brings the other machine's change to the commands while Setup is open
        var path = ProjectFilePath(app);
        var file = ProjectFile.Read(path).File!;
        file.Commands = [new ProjectCommand { Name = "Test", Command = "pwsh -File tools/test.ps1 -Unit" }];
        Assert.Null(file.Write(path).Error);

        setup.Selected!.Docs = Directory.CreateDirectory(Path.Combine(app.Folder, "proj", "docs-two")).FullName;
        setup.SaveCommand.Execute(null);

        var after = ProjectFile.Read(path).File!;
        Assert.Equal("pwsh -File tools/test.ps1 -Unit", Assert.Single(after.Commands).Command);
        Assert.Equal("pwsh -File tools/test.ps1 -Unit", Assert.Single(app.Project.Config.Commands).Command);
    }

    [AvaloniaFact]
    public async Task A_command_edited_in_Setup_wins_over_the_file()
    {
        using var app = DargApp.Make();
        SplitWithPreview(app);
        await app.Start();
        app.Main.OpenSetupCommand.Execute(null);
        var setup = app.Main.Setup!;
        var path = ProjectFilePath(app);
        var file = ProjectFile.Read(path).File!;
        file.Commands = [new ProjectCommand { Name = "Test", Command = "from the other machine" }];
        file.Write(path);

        setup.Selected!.CommandsText = "Test: typed in Setup";
        setup.SaveCommand.Execute(null);

        Assert.Equal("typed in Setup", Assert.Single(ProjectFile.Read(path).File!.Commands).Command);
    }

    [AvaloniaFact]
    public async Task Open_project_json_opens_the_repo_s_file_and_waits_for_one_to_exist()
    {
        using var app = DargApp.Make();
        await app.Start();
        var opened = new List<string>();
        var was = AgentsViewModel.OpenInShell;
        AgentsViewModel.OpenInShell = opened.Add;
        try
        {
            app.Main.OpenSetupCommand.Execute(null);
            var p = app.Main.Setup!.Selected!;
            if (!File.Exists(ProjectFilePath(app)))
            {
                Assert.Null(p.Place.File); // nothing to open yet: written there on Save
                Assert.Contains("written there when you save", p.Place.Line);
            }
            app.Main.Setup.SaveCommand.Execute(null);

            app.Main.OpenSetupCommand.Execute(null);
            p = app.Main.Setup!.Selected!;
            Assert.Equal(ProjectFilePath(app), p.Place.File);
            p.OpenProjectFileCommand.Execute(null);
            Assert.Equal([ProjectFilePath(app)], opened);

            // no repo here: everything stays in instance.json, and the line says so
            p.ReposText = Path.Combine(app.Folder, "nowhere");
            Assert.False(p.Place.Shared);
            Assert.Null(p.Place.File);
            Assert.Contains("instance.json", p.Place.Line);
        }
        finally { AgentsViewModel.OpenInShell = was; }
    }
}
