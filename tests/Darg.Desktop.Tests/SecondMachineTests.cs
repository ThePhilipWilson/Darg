using System.Text.Json.Nodes;
using Avalonia.Headless.XUnit;
using Darg.Core;
using Darg.Desktop.ViewModels;

namespace Darg.Desktop.Tests;

public sealed class SecondMachineTests
{
    const string Remote = "https://github.com/example-studio/proj.git";

    static string[] Forms(string path) => [path, path.Replace('\\', '/'), path.Replace('\\', '/').Replace("/", "\\\\")];

    static void NoneOf(string text, string path, string whose)
    {
        foreach (var form in Forms(Path.GetFullPath(path).TrimEnd('\\', '/')))
            Assert.False(text.Contains(form, StringComparison.OrdinalIgnoreCase), $"project.json names {whose} path {form}:\n{text}");
    }

    [AvaloniaFact]
    public async Task A_repo_added_on_a_second_machine_is_the_same_project()
    {
        using var pc = DargApp.Make("SecondMachine-pc");
        using var mac = DargApp.MakeEmpty("SecondMachine-mac");
        Assert.NotEqual(pc.Repo, mac.Repo, StringComparer.OrdinalIgnoreCase);
        Assert.NotEqual(Path.GetRelativePath(pc.Folder, pc.Repo), Path.GetRelativePath(mac.Folder, mac.Repo), StringComparer.OrdinalIgnoreCase);

        DargApp.Git(pc.Repo, "remote", "add", "origin", Remote);
        var tools = Directory.CreateDirectory(Path.Combine(pc.Repo, "tools")).FullName;
        pc.Configure(p =>
        {
            p["name"] = "Shared tools";
            p["gitHub"] = "example-studio";
            p["commands"] = new JsonArray(
                new JsonObject { ["name"] = "Test", ["command"] = "pwsh -File test.ps1", ["cwd"] = tools },
                new JsonObject { ["name"] = "Git", ["command"] = "git status" });
            p["commits"] = new JsonObject { [pc.Repo] = "push", [pc.Docs] = "ask" };
        });
        await pc.Start();
        pc.Main.OpenSetupCommand.Execute(null);
        pc.Main.Setup!.SaveCommand.Execute(null);
        await DargApp.Settle();
        var file = ProjectFile.PathIn(Path.Combine(pc.Repo, ProjectData.FolderName));
        Assert.True(File.Exists(file), "Setup's Save on the PC wrote no project.json");
        NoneOf(File.ReadAllText(file), pc.Folder, "the PC's");

        await pc.Api("start-agent", new { project = "proj", prompt = "tidy the docs", name = "Tidy the docs" });
        var onPc = pc.Agents.Agents.Single();
        await pc.Until(() => onPc.SessionId is not null && onPc.State == AgentState.Idle,
            "the PC's agent to finish its turn");
        var id = onPc.Id;
        AgentStore.Flush();
        await pc.Until(() => File.Exists(AgentStore.PathOf(AgentStore.Folder("proj", pc.Home, pc.UserHomeFolder), id)), "the PC's agent to be saved");
        pc.Dispose();

        mac.CloneOf(pc.Repo);
        await mac.Start();
        Assert.Empty(mac.Main.Projects);
        mac.Main.OpenSetupCommand.Execute(null);
        var setup = mac.Main.Setup!;
        setup.AddFolder(mac.Repo);
        Assert.Equal("", setup.Error);
        var added = setup.Selected!;
        Assert.Contains("Read .darg/project.json: Shared tools (id proj), 2 commands, 2 commit rules", added.Found);
        mac.Shot("added");
        setup.SaveCommand.Execute(null);
        await DargApp.Settle();

        var project = Assert.Single(mac.Main.Projects);
        var config = project.Config;
        Assert.Equal(("proj", "Shared tools", "example-studio"), (config.Id, config.Name, config.GitHub));
        Assert.Equal(mac.Repo, Path.GetFullPath(Assert.Single(config.Repos)), StringComparer.OrdinalIgnoreCase);
        Assert.Equal(new[] { "Test", "Git" }, config.Commands.Select(c => c.Name));
        Assert.Equal("tools", config.Commands[0].Cwd);
        Assert.Equal(CommitRule.Push, Commits.For(config, mac.Repo));
        Assert.Equal(CommitRule.Push, Commits.For(config, Path.Combine(mac.Repo, "src")));
        Assert.Equal("ask", config.Commits!["docs"]);

        await mac.Until(() => mac.Agents.Agents.Any(a => a.Id == id), "the PC's agent to be listed on the Mac");
        var listed = mac.Agents.Agents.Single(a => a.Id == id);
        Assert.Equal("Tidy the docs", listed.Name);
        Assert.Equal(AgentStore.Folder("proj", mac.Home, mac.UserHomeFolder), Path.Combine(mac.Repo, ProjectData.FolderName, "agents"), StringComparer.OrdinalIgnoreCase);
        mac.Shot("listed");

        var text = File.ReadAllText(ProjectFile.PathIn(Path.Combine(mac.Repo, ProjectData.FolderName)));
        NoneOf(text, pc.Folder, "the PC's");
        NoneOf(text, mac.Folder, "the Mac's");
        var shared = ProjectFile.Read(ProjectFile.PathIn(Path.Combine(mac.Repo, ProjectData.FolderName)), Darg.Core.Platform.Adapters.DiskFileStore.Instance).File!;
        Assert.Equal("proj", shared.Id);
        var repo = Assert.Single(shared.Repos);
        Assert.Equal(("repo", Remote), (repo.Folder, repo.Remote));
    }
}
