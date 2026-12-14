using Avalonia.Controls;
using Avalonia.Headless.XUnit;
using Avalonia.VisualTree;
using Darg.Core;

namespace Darg.Desktop.Tests;

/// <summary>PER-0003: the app writes <c>synced/projects.json</c> as it starts and whenever Setup saves, and Setup's two removes
/// do what the plan's removal Question settled: Remove from this instance leaves the project listed, Remove everywhere takes
/// it off the list for every machine.</summary>
public class SyncedProjectsAppTests
{
    [AvaloniaFact]
    public async Task Start_and_Setup_write_the_synced_project_list_and_the_two_removes_differ()
    {
        using var app = DargApp.Make();
        GitRunner.Default.Run(app.Repo, "remote", "add", "origin", "https://github.com/example-studio/proj.git");
        await app.Start();

        ProjectList List() => SyncedProjects.Read(app.Home) ?? new ProjectList();
        await app.Until(() => List().Projects.FirstOrDefault(p => p.Id == "proj")?.Repos.SingleOrDefault()?.Remote
            == "https://github.com/example-studio/proj.git", "the start to list Proj with its repo's remote");
        Assert.DoesNotContain(app.Folder.Replace("\\", "\\\\"), File.ReadAllText(SyncedProjects.FilePath(app.Home)));

        app.Main.OpenSetupCommand.Execute(null);
        var setup = app.Main.Setup!;
        setup.AddCommand.Execute(null);
        setup.Selected!.Name = "Other";
        setup.AddCommand.Execute(null);
        setup.Selected!.Name = "Spare";
        setup.SaveCommand.Execute(null);
        await app.Until(() => List().Projects.Select(p => p.Id).SequenceEqual(["proj", "other", "spare"]), "Setup's save to list the new projects");

        app.Main.OpenSetupCommand.Execute(null);
        setup = app.Main.Setup!;
        setup.Projects.Single(p => p.Name == "Other").RemoveEverywhereCommand.Execute(null);
        setup.Projects.Single(p => p.Name == "Spare").RemoveCommand.Execute(null);
        setup.Selected = setup.Projects.Single();
        await DargApp.Settle(200);
        foreach (var sv in app.Window.GetVisualDescendants().OfType<ScrollViewer>()) sv.ScrollToEnd(); // to the two removes
        await DargApp.Settle(200);
        app.Shot("setup");
        setup.SaveCommand.Execute(null);

        await app.Until(() => List().Removed.Any(r => r.Id == "other"), "Remove everywhere to take Other off the list");
        var list = List();
        Assert.Equal(["proj", "spare"], list.Projects.Select(p => p.Id)); // removed here only: still listed
        Assert.Equal(["proj"], app.Main.Projects.Select(p => p.Config.Id));
        Assert.Equal(["spare"], SyncedProjects.For(list, InstanceConfig.Load(app.Home)).Missing.Select(p => p.Id));
        Assert.Equal("", app.Crashes());
    }
}
