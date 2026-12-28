using System.Text.Json.Nodes;
using Avalonia.Headless.XUnit;
using Darg.Core;

namespace Darg.Desktop.Tests;

public class ProjectSettingsMoveTests
{
    [AvaloniaFact]
    public async Task The_first_start_moves_project_settings_into_the_repo_and_the_footer_says_so()
    {
        using var app = DargApp.Make();
        app.OldInstanceJson = true;
        var file = Path.Combine(app.Home, "instance.json");
        var old = File.ReadAllText(file);
        await app.Start();

        Assert.StartsWith("Moved the settings of Proj out of instance.json into .darg/project.json (the old one kept as instance.json.bak).",
            app.Main.FooterLine);
        Assert.Equal(old, File.ReadAllText(file + ".bak"));
        var entry = JsonNode.Parse(File.ReadAllText(file))!["projects"]![0]!.AsObject();
        Assert.Equal("proj", (string?)entry["id"]);
        Assert.False(entry.ContainsKey("name"));
        Assert.False(entry.ContainsKey("color"));
        var shared = ProjectFile.Read(Path.Combine(app.Repo, ".darg", "project.json"), Darg.Core.Platform.Adapters.DiskFileStore.Instance).File!;
        Assert.Equal("proj", shared.Id);
        Assert.Equal("Proj", shared.Name);
        Assert.Equal("Proj", app.Project.Name);
        Assert.Equal("", app.Crashes());
    }
}
