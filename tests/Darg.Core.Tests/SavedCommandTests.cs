using Darg.Core;
using Xunit;

namespace Darg.Core.Tests;

/// <summary>PRO-0011: a saved command can belong to one OS. Setup's box writes it as <c>[mac] Name: command</c>, the
/// Terminal shows only this OS's and those with none, and a save on the other machine keeps it.</summary>
public class SavedCommandTests : IDisposable
{
    readonly string _dir = Path.Combine(Path.GetTempPath(), "darg-cmds-" + Guid.NewGuid().ToString("N"));

    public void Dispose() { try { Directory.Delete(_dir, true); } catch { } }

    [Fact]
    public void Parses_an_os_prefix_and_renders_it_back()
    {
        var text = string.Join("\n",
            "Git: git status",
            "[mac] Open: open .",
            "[windows] Open: explorer .",
            "[MacOS]Glued: no space, so not a prefix",
            "[win] Short: dir",
            "[osx] Finder: open -R .",
            "[linux] Files: xdg-open .",
            "[mac] ls -la",
            "[Console]::Beep()",
            "[mac]");
        var cmds = SavedCommand.Parse(text);

        Assert.Equal(
            new (string, string, string?)[]
            {
                ("Git", "git status", null),
                ("Open", "open .", "mac"),
                ("Open", "explorer .", "windows"),
                ("[MacOS]Glued", "no space, so not a prefix", null),
                ("Short", "dir", "windows"),
                ("Finder", "open -R .", "mac"),
                ("Files", "xdg-open .", "linux"),
                ("ls -la", "ls -la", "mac"),
                ("[Console]::Beep()", "[Console]::Beep()", null),
            },
            cmds.Select(c => (c.Name, c.Command, c.Os)));

        var rendered = SavedCommand.Render(cmds).Split(Environment.NewLine);
        Assert.Equal("Git: git status", rendered[0]);
        Assert.Equal("[mac] Open: open .", rendered[1]);
        Assert.Equal("[windows] Short: dir", rendered[4]);
        Assert.Equal("[mac] ls -la", rendered[7]);
        // and the rendered text reads back the same
        Assert.Equal(cmds.Select(c => (c.Name, c.Command, c.Os)), SavedCommand.Parse(SavedCommand.Render(cmds)).Select(c => (c.Name, c.Command, c.Os)));
    }

    [Fact]
    public void Only_this_os_commands_and_those_for_every_os_show()
    {
        var cmds = SavedCommand.Parse("Git: git status\n[mac] Open: open .\n[windows] Open: explorer .\n[linux] Files: xdg-open .");

        Assert.Equal(["Git: git status", "Open: open ."], SavedCommand.Here(cmds, "mac").Select(c => $"{c.Name}: {c.Command}"));
        Assert.Equal(["Git: git status", "Open: explorer ."], SavedCommand.Here(cmds, "windows").Select(c => $"{c.Name}: {c.Command}"));
        Assert.Equal(["Git: git status", "Files: xdg-open ."], SavedCommand.Here(cmds, "linux").Select(c => $"{c.Name}: {c.Command}"));
        // with no OS given, this machine's
        Assert.All(SavedCommand.Here(cmds), c => Assert.True(c.Os is null || c.Os == Machines.Os));
        Assert.Equal(2, SavedCommand.Here(cmds).Count);
    }

    [Fact]
    public void Saving_here_keeps_the_other_machines_command_in_project_json()
    {
        var other = Machines.Os == "mac" ? "windows" : "mac";
        var instance = Path.Combine(_dir, "home");
        var repo = Path.Combine(_dir, "Site");
        Directory.CreateDirectory(instance);
        Directory.CreateDirectory(Path.Combine(repo, ".git"));
        var projectJson = Path.Combine(repo, ".darg", "project.json");
        Directory.CreateDirectory(Path.GetDirectoryName(projectJson)!);
        // as the other machine wrote it
        File.WriteAllText(projectJson, $$"""
            { "version": 1, "id": "site", "name": "Site",
              "commands": [
                { "name": "Git", "command": "git status" },
                { "name": "Other only", "command": "do-it", "os": "{{other}}" },
              ],
              "repos": [ { "folder": "Site" } ] }
            """);
        File.WriteAllText(InstanceConfig.FilePath(instance),
            $$"""{ "name": "home", "projects": [ { "id": "site", "repos": [ {{System.Text.Json.JsonSerializer.Serialize(repo)}} ] } ] }""");

        var config = InstanceConfig.Load(instance);
        var p = config.Projects.Single();
        Assert.Equal(["Git"], SavedCommand.Here(p.Commands).Select(c => c.Name)); // hidden here
        // Setup shows every command in its box and saves what the box holds, with one added here
        p.Commands = SavedCommand.Parse(SavedCommand.Render(p.Commands) + $"\n[{Machines.Os}] Here only: run-it");
        config.Save(instance);

        var saved = ProjectFile.Read(projectJson).File!;
        Assert.Equal(
            new (string, string, string?)[] { ("Git", "git status", null), ("Other only", "do-it", other), ("Here only", "run-it", Machines.Os) },
            saved.Commands.Select(c => (c.Name, c.Command, c.Os)));
    }
}
