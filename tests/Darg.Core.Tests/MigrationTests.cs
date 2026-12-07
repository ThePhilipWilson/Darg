using Darg.Core;
using Xunit;

namespace Darg.Core.Tests;

public class MigrationTests
{
    [Fact]
    public void The_Workbench_data_folder_moves_to_Darg_and_the_old_path_still_leads_there()
    {
        var appData = Path.Combine(Path.GetTempPath(), "darg-mig-" + Guid.NewGuid().ToString("N"));
        var inst = Path.Combine(appData, "Workbench", "home");
        Directory.CreateDirectory(inst);
        File.WriteAllText(Path.Combine(inst, "instance.json"), "{}");
        try
        {
            InstanceConfig.MigrateFromWorkbench(appData);
            Assert.True(File.Exists(Path.Combine(appData, "Darg", "home", "instance.json")));
            Assert.True(File.Exists(Path.Combine(inst, "instance.json"))); // via the link, if the machine allows one
            InstanceConfig.MigrateFromWorkbench(appData); // second run changes nothing
            Assert.True(File.Exists(Path.Combine(appData, "Darg", "home", "instance.json")));
        }
        finally { try { Directory.Delete(Path.Combine(appData, "Workbench")); } catch (Exception) { } Directory.Delete(appData, true); }
    }

    /// <summary>WOR-0339: the instance folder is asked for on every path, so the Workbench move is tried once per process, not
    /// on every call, and the answer is kept once Darg's folder is there.</summary>
    [Fact]
    public void The_instance_folder_tries_the_Workbench_move_once_per_process()
    {
        var appData = Path.Combine(Path.GetTempPath(), "darg-mig-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(Path.Combine(appData, "Workbench", "home"));
        try
        {
            var darg = Path.Combine(appData, "Darg", "home");
            Assert.Equal(darg, InstanceConfig.FolderIn(appData, "home"));
            Assert.True(Directory.Exists(darg));

            // a Workbench instance turning up later isn't moved by the next call: no listing on every path
            var later = Path.Combine(appData, "Workbench", "later");
            if (Directory.Exists(Path.Combine(appData, "Workbench")) && new DirectoryInfo(Path.Combine(appData, "Workbench")).LinkTarget is null)
            {
                Directory.CreateDirectory(later);
                InstanceConfig.FolderIn(appData, "home");
                Assert.False(Directory.Exists(Path.Combine(appData, "Darg", "later")));
            }

            // the kept answer stands without asking the disk
            Directory.Delete(darg, true);
            Assert.Equal(darg, InstanceConfig.FolderIn(appData, "home"));
        }
        finally { try { Directory.Delete(Path.Combine(appData, "Workbench")); } catch (Exception) { } Directory.Delete(appData, true); }
    }

    /// <summary>PRO-0004: on the first start each project's own settings leave instance.json for its .darg/project.json, a
    /// backup is kept, the footer says what moved, a project with no repo here is left and named, ids (Darg's own
    /// <c>workbench</c> too) stay as they were, and a second run touches nothing.</summary>
    [Fact]
    public void Project_settings_move_out_of_instance_json_once()
    {
        var dir = Path.Combine(Path.GetTempPath(), "darg-mig-" + Guid.NewGuid().ToString("N"));
        var instance = Path.Combine(dir, "home");
        var repo = Path.Combine(dir, "code", "Darg");
        var docs = Path.Combine(repo, "docs");
        var missing = Path.Combine(dir, "elsewhere", "Gamma");
        Directory.CreateDirectory(instance);
        Directory.CreateDirectory(Path.Combine(repo, ".git"));
        Directory.CreateDirectory(docs);
        File.WriteAllText(Path.Combine(repo, ".git", "config"),
            "[core]\n\tbare = false\n[remote \"origin\"]\n\turl = https://github.com/example-studio/darg.git\n");
        string J(string p) => p.Replace("\\", "\\\\");
        var old = $$"""
            {
              "name": "home",
              "projects": [
                {
                  "id": "workbench", "name": "Darg", "color": "#3366CC",
                  "repos": ["{{J(repo)}}"], "docs": "{{J(docs)}}",
                  "commands": [{ "name": "Test", "command": "pwsh -File tools/test.ps1", "cwd": "{{J(repo)}}" }],
                  "commits": { "{{J(repo)}}": "push", "{{J(docs)}}": "commit", "X:\\gone": "never" },
                  "gitHub": "example-studio", "features": ["agents"], "maxAgents": 3
                },
                {
                  "id": "gamma", "name": "Project C",
                  "repos": ["{{J(missing)}}"],
                  "commands": [{ "name": "Run", "command": "make run" }],
                  "gitHub": "example-studio"
                }
              ]
            }
            """;
        var file = InstanceConfig.FilePath(instance);
        File.WriteAllText(file, old);
        try
        {
            var line = ProjectData.MoveSettings(instance);

            Assert.Equal("Moved the settings of Darg out of instance.json into .darg/project.json (the old one kept as instance.json.bak). "
                + "Left in instance.json: Project C (no repo here). "
                + "Commit rules kept as written, naming no folder here: Darg: X:\\gone.", line);
            Assert.Equal(old, File.ReadAllText(file + ".bak"));

            // project.json in Darg's repo holds its own settings, rules by repo name and docs, cwd relative, id unchanged
            var shared = ProjectFile.Read(Path.Combine(repo, ".darg", "project.json")).File!;
            Assert.Equal("workbench", shared.Id);
            Assert.Equal("Darg", shared.Name);
            Assert.Equal("#3366CC", shared.Color);
            Assert.Equal("example-studio", shared.GitHub);
            Assert.Equal(["agents"], shared.Features);
            Assert.Equal(".", Assert.Single(shared.Commands).Cwd);
            Assert.Equal("push", shared.Commits["Darg"]);
            Assert.Equal("commit", shared.Commits["docs"]);
            Assert.Equal("never", shared.Commits["X:\\gone"]);
            Assert.Equal("https://github.com/example-studio/darg.git", Assert.Single(shared.Repos).Remote);

            // instance.json keeps Darg's paths and machine settings only, and Project C whole
            var now = System.Text.Json.Nodes.JsonNode.Parse(File.ReadAllText(file))!["projects"]!.AsArray();
            var darg = now[0]!.AsObject();
            Assert.Equal("workbench", (string?)darg["id"]);
            foreach (var key in ProjectData.SharedKeys) Assert.False(darg.ContainsKey(key), key);
            Assert.Equal(repo, (string?)darg["repos"]![0]);
            Assert.Equal(3, (int?)darg["maxAgents"]);
            var gamma = now[1]!.AsObject();
            Assert.Equal("gamma", (string?)gamma["id"]);
            Assert.Equal("Project C", (string?)gamma["name"]);
            Assert.Equal("make run", (string?)gamma["commands"]![0]!["command"]);
            Assert.False(Directory.Exists(missing));

            // loaded back, both projects read as before, with their ids
            var loaded = InstanceConfig.Load(instance);
            Assert.Equal(["workbench", "gamma"], loaded.Projects.Select(p => p.Id));
            Assert.Equal("Darg", loaded.Projects[0].Name);
            Assert.Equal("Project C", loaded.Projects[1].Name);

            // a second run says nothing and writes nothing
            var files = new[] { file, file + ".bak", Path.Combine(repo, ".darg", "project.json") };
            var was = files.Select(f => (File.ReadAllText(f), File.GetLastWriteTimeUtc(f))).ToList();
            Assert.Equal("", ProjectData.MoveSettings(instance));
            Assert.Equal(was, files.Select(f => (File.ReadAllText(f), File.GetLastWriteTimeUtc(f))).ToList());
        }
        finally { Directory.Delete(dir, true); }
    }

    /// <summary>WOR-0196: the dictation model was downloaded into Darg/models before the instance moved, and
    /// the whole-folder move then never ran, so the real instance stayed in Workbench/home for good.</summary>
    [Fact]
    public void The_instance_moves_into_a_Darg_folder_that_is_already_there()
    {
        var appData = Path.Combine(Path.GetTempPath(), "darg-mig-" + Guid.NewGuid().ToString("N"));
        var inst = Path.Combine(appData, "Workbench", "home");
        Directory.CreateDirectory(inst);
        File.WriteAllText(Path.Combine(inst, "instance.json"), "{}");
        var models = Path.Combine(appData, "Darg", "models");
        Directory.CreateDirectory(models);
        File.WriteAllText(Path.Combine(models, "model.bin"), "x");
        try
        {
            InstanceConfig.MigrateFromWorkbench(appData);
            Assert.True(File.Exists(Path.Combine(appData, "Darg", "home", "instance.json")));
            Assert.True(File.Exists(Path.Combine(models, "model.bin")));
            Assert.True(File.Exists(Path.Combine(inst, "instance.json"))); // via the link, if the machine allows one
            InstanceConfig.MigrateFromWorkbench(appData); // second run changes nothing
            Assert.True(File.Exists(Path.Combine(appData, "Darg", "home", "instance.json")));
        }
        finally { try { Directory.Delete(inst); } catch (Exception) { } Directory.Delete(appData, true); }
    }
}
