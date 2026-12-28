using Avalonia.Headless.XUnit;
using Darg.Core;
using Xunit;

namespace Darg.Desktop.Tests;

public class SavedCommandOsTests
{
    [AvaloniaFact]
    public async Task A_command_for_the_other_os_is_hidden_here_and_kept_when_Setup_saves()
    {
        using var app = DargApp.Make();
        await app.Start();
        var other = Machines.Os == "mac" ? "windows" : "mac";

        app.Main.OpenSetupCommand.Execute(null);
        var setup = app.Main.Setup!;
        setup.Selected!.CommandsText = $"Shared: git status\n[{other}] Theirs: do-it\n[{Machines.Os}] Mine: run-it";
        setup.SaveCommand.Execute(null);

        var file = ProjectFile.Read(Path.Combine(app.Repo, ".darg", "project.json"), Darg.Core.Platform.Adapters.DiskFileStore.Instance).File!;
        Assert.Equal(
            new (string, string?)[] { ("Shared", null), ("Theirs", other), ("Mine", Machines.Os) },
            file.Commands.Select(c => (c.Name, c.Os)));

        await app.Api("show", new { project = "proj", section = "Terminal" });
        var consoles = app.Project.Consoles ?? throw new InvalidOperationException("no consoles");
        Assert.Equal(["Shared", "Mine"], consoles.Commands.Select(c => c.Name));
        Assert.Contains("\"Shared\"", await app.Api("projects"));
        Assert.DoesNotContain("\"Theirs\"", await app.Api("projects"));
        var refused = await Assert.ThrowsAnyAsync<Exception>(() => app.Api("run-command", new { project = "proj", command = "Theirs" }));
        Assert.Contains($"for {other}, not this machine", refused.Message);

        app.Main.OpenSetupCommand.Execute(null);
        setup = app.Main.Setup!;
        Assert.Contains($"[{other}] Theirs: do-it", setup.Selected!.CommandsText);
        setup.Selected.Name += " ";
        setup.SaveCommand.Execute(null);
        file = ProjectFile.Read(Path.Combine(app.Repo, ".darg", "project.json"), Darg.Core.Platform.Adapters.DiskFileStore.Instance).File!;
        Assert.Contains(file.Commands, c => c.Name == "Theirs" && c.Os == other);
    }
}
