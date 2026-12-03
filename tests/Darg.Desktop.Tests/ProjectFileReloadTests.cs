using System.Text.Json.Nodes;
using Avalonia.Headless.XUnit;
using Darg.Core;
using Darg.Desktop.ViewModels;

namespace Darg.Desktop.Tests;

/// <summary>PRO-0010: a project's <c>.darg/project.json</c> changing under a running Darg (a pull, a text editor) reloads that
/// project at once, as Setup's Apply does, leaving the others running; Darg's own writes reload nothing, and while Setup has
/// unsaved edits to the project the change waits, said in the footer.</summary>
public class ProjectFileReloadTests
{
    /// <summary>A second project, "Other", with a folder of its own, added to the instance before the app starts.</summary>
    static string AddOther(DargApp app)
    {
        var folder = Directory.CreateDirectory(Path.Combine(app.Folder, "other", "repo")).FullName;
        var file = Path.Combine(app.Home, "instance.json");
        var json = JsonNode.Parse(File.ReadAllText(file))!;
        json["projects"]!.AsArray().Add(new JsonObject
        {
            ["id"] = "other", ["name"] = "Other", ["color"] = "#7ab8e0", ["repos"] = new JsonArray(folder), ["defaultFlow"] = FlowStore.NoFlow,
        });
        File.WriteAllText(file, json.ToJsonString());
        return folder;
    }

    /// <summary>Proj's project.json, as another machine or a hand edit left it, with a commit rule for its repo.</summary>
    static string WriteProjectFile(DargApp app, string rule, string name = "Proj")
    {
        var path = ProjectFile.PathIn(Path.Combine(app.Repo, ProjectData.FolderName));
        Directory.CreateDirectory(Path.GetDirectoryName(path)!);
        var json = new JsonObject
        {
            ["version"] = 1, ["id"] = "proj", ["name"] = name, ["color"] = "#e07ab8",
            ["commits"] = new JsonObject { [Path.GetFileName(app.Repo)] = rule }, // keyed by the repo's folder name, as Darg writes it
            ["repos"] = new JsonArray(new JsonObject { ["folder"] = "repo" }),
        };
        // as an editor writes it: straight over the file, no temp file and rename
        File.WriteAllText(path, "// edited by hand\n" + json.ToJsonString(new() { WriteIndented = true }));
        return path;
    }

    static ProjectViewModel Proj(DargApp app) => app.Main.Projects.Single(p => p.Config.Id == "proj");
    static ProjectViewModel Other(DargApp app) => app.Main.Projects.Single(p => p.Config.Id == "other");

    [AvaloniaFact]
    public async Task A_commit_rule_edited_in_project_json_reaches_the_next_agents_briefing_and_another_projects_agent_runs_on()
    {
        using var app = DargApp.Make();
        AddOther(app);
        WriteProjectFile(app, "never");
        var card = app.Card("Export the board", "To Do");
        await app.Start();
        Assert.Equal(CommitRule.Never, Commits.For(Proj(app).Config, app.Repo));

        using var hold = app.HoldTurns();
        var other = Other(app);
        await app.Api("start-agent", new { project = "other", prompt = "look at the code" });
        var chat = Assert.Single(other.Agents!.Agents);
        await app.Until(() => chat.State == AgentState.Working, "the other project's agent to be at work");
        var proj = Proj(app);
        var starts = app.ClaudeCalls().Count(c => (string?)c["kind"] == "start");

        WriteProjectFile(app, "push");

        await app.Until(() => app.Main.SettingsReloads == 1, "the edited project.json to be taken in");
        Assert.Contains("commit rules", app.Main.FooterLine);
        Assert.Contains("Proj", app.Main.FooterLine);
        var kept = ProjectData.KeptCopy(app.Home, "proj"); // PRO-0009's copy follows what this machine now runs with
        await app.Until(() => File.Exists(kept) && File.ReadAllText(kept).Contains("\"push\""), "the kept copy to take the new rule");
        Assert.Same(proj, Proj(app)); // a commit rule alone is taken in place: the project and its agents carry on
        Assert.Same(other, Other(app));
        Assert.Same(chat, Assert.Single(other.Agents!.Agents));
        Assert.Equal(AgentState.Working, chat.State);

        hold.Release();
        await app.Api("work-on", new { project = "proj", card = card.Id });
        await app.Until(() => app.Prompts().Any(p => p.Contains(card.Id)), "the card agent to be sent its card");
        var prompt = app.Prompts().Single(p => p.Contains(card.Id));
        Assert.Contains(Commits.Describe(CommitRule.Push, app.Repo), prompt);
        Assert.DoesNotContain(Commits.Describe(CommitRule.Never, app.Repo), prompt);
        // the other project's agent wasn't started again: the only new process is the card agent's
        Assert.Equal(starts + 1, app.ClaudeCalls().Count(c => (string?)c["kind"] == "start"));
        Assert.Equal("", app.Crashes());
    }

    [AvaloniaFact]
    public async Task A_name_changed_in_project_json_reloads_that_project_only()
    {
        using var app = DargApp.Make();
        AddOther(app);
        WriteProjectFile(app, "never");
        await app.Start();
        var proj = Proj(app);
        var other = Other(app);

        WriteProjectFile(app, "never", name: "Renamed");

        await app.Until(() => app.Main.SettingsReloads == 1, "the edited project.json to be taken in");
        Assert.NotSame(proj, Proj(app)); // the name isn't read live: the project is made again, as Setup's Apply does
        Assert.Equal("Renamed", Proj(app).Name);
        Assert.Same(other, Other(app));
        Assert.Contains("name", app.Main.FooterLine);
        Assert.Equal("", app.Crashes());
    }

    [AvaloniaFact]
    public async Task Darg_saving_project_json_itself_reloads_nothing()
    {
        using var app = DargApp.Make();
        WriteProjectFile(app, "never");
        await app.Start();
        var path = ProjectData.SettingsFile(Proj(app).Config)!;

        app.Main.OpenSetupCommand.Execute(null);
        var setup = app.Main.Setup!;
        setup.Selected!.CommitsText = "push " + app.Repo;
        setup.Selected.CommandsText = "Hello: echo hi";
        setup.SaveCommand.Execute(null);
        Assert.Contains("echo hi", File.ReadAllText(path)); // Darg did write the file
        var proj = Proj(app);

        await DargApp.Settle(MainViewModel.SettingsQuietMs + 1200);

        Assert.Equal(0, app.Main.SettingsReloads);
        Assert.Equal("", app.Main.SettingsNote);
        Assert.Same(proj, Proj(app));
        Assert.Equal(CommitRule.Push, Commits.For(Proj(app).Config, app.Repo));
        Assert.Equal("", app.Crashes());
    }

    [AvaloniaFact]
    public async Task A_change_waits_while_Setup_has_unsaved_edits_to_the_project_and_is_taken_in_when_it_closes()
    {
        using var app = DargApp.Make();
        WriteProjectFile(app, "never");
        await app.Start();
        app.Main.OpenSetupCommand.Execute(null);
        var setup = app.Main.Setup!;
        setup.Selected!.CommandsText = "Hello: echo hi"; // typed, not saved

        WriteProjectFile(app, "push");

        await app.Until(() => app.Main.SettingsNote.Contains("unsaved"), "the footer to say the change waits on Setup");
        Assert.Contains("commit rules", app.Main.FooterLine);
        Assert.Equal(0, app.Main.SettingsReloads);
        Assert.Equal(CommitRule.Never, Commits.For(Proj(app).Config, app.Repo));
        Assert.Same(setup, app.Main.Setup); // Setup stays open, with what was typed

        setup.CloseCommand.Execute(null);

        await app.Until(() => app.Main.SettingsReloads == 1, "the change to be taken in once Setup closed");
        Assert.Equal(CommitRule.Push, Commits.For(Proj(app).Config, app.Repo));
        Assert.Equal("", app.Crashes());
    }

    [AvaloniaFact]
    public async Task With_Setup_open_but_no_edits_to_the_project_the_change_is_taken_in_and_Setup_shows_it()
    {
        using var app = DargApp.Make();
        WriteProjectFile(app, "never");
        await app.Start();
        app.Main.OpenSetupCommand.Execute(null);
        var setup = app.Main.Setup!;

        WriteProjectFile(app, "push");

        await app.Until(() => app.Main.SettingsReloads == 1, "the change to be taken in with Setup open");
        Assert.Same(setup, app.Main.Setup);
        Assert.Contains("push", setup.Selected!.CommitsText); // a Save now won't write the old rule back
        Assert.Equal("", app.Crashes());
    }
}
