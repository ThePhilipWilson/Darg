using System.Text.Json.Nodes;
using Avalonia.Headless.XUnit;
using Darg.Core;

namespace Darg.Desktop.Tests;

/// <summary>PER-0004: Setup lists the projects the synced list (PER-0003) has that this machine doesn't, under "On your other
/// machine", each with Clone; a project here with one repo missing gets a Clone for that repo. Clone runs <c>gh repo clone</c>
/// (the fake plays it) with the project's account's token for that call only, off the UI thread, into the folder the plan's
/// clone-location Question settles (beside the project's other repos, else this machine's clone folder, asked for once), adds
/// the project to instance.json and opens its tab; a failure says why and which account it tried.</summary>
public sealed class CloneOtherMachineTests
{
    static string Bare(DargApp app, string name)
    {
        var work = Directory.CreateDirectory(Path.Combine(app.Folder, "remote-work-" + name)).FullName;
        Git(work, "init", "-q", "-b", "main");
        File.WriteAllText(Path.Combine(work, "README.md"), $"# {name}\n");
        Git(work, "add", ".");
        Git(work, "-c", "user.name=t", "-c", "user.email=t@example.com", "commit", "-q", "-m", "first");
        var bare = Path.Combine(app.Folder, "remotes", name + ".git");
        Directory.CreateDirectory(Path.GetDirectoryName(bare)!);
        Git(app.Folder, "clone", "-q", "--bare", work, bare);
        return bare.Replace('\\', '/');
    }

    static void Git(string dir, params string[] args)
    {
        var r = GitRunner.Default.Run(dir, args);
        Assert.True(r.Ok, $"git {string.Join(' ', args)}: {r.Text}");
    }

    static string Url(string repo) => $"https://github.com/example-studio/{repo}.git";

    [AvaloniaFact]
    public async Task A_project_from_the_other_machine_is_listed_and_cloned_with_its_accounts_token()
    {
        using var app = DargApp.Make();
        var clones = Path.Combine(app.Folder, "clones.json");
        File.WriteAllText(clones, new JsonObject
        {
            ["example-studio/gamma-app"] = new JsonObject { ["from"] = Bare(app, "gamma-app"), ["token"] = "fake-token-work" },
            ["example-studio/gamma-lib"] = new JsonObject { ["from"] = Bare(app, "gamma-lib"), ["token"] = "fake-token-work" },
            ["example-studio/secret"] = new JsonObject { ["from"] = Bare(app, "secret"), ["token"] = "fake-token-work" },
            ["example-studio/extra-lib"] = new JsonObject { ["from"] = Bare(app, "extra-lib") },
        }.ToJsonString());
        var repoName = Path.GetFileName(app.Repo);
        // what the other machine wrote: Gamma (two repos, as work), Secret (a private repo, listed under the wrong account),
        // and Proj, which has a repo this machine lacks
        var list = new ProjectList
        {
            Projects =
            [
                new SyncedProject { Id = "proj", Name = "Proj", Repos = [new SyncedRepo { Name = repoName }, new SyncedRepo { Name = "extra-lib", Remote = Url("extra-lib") }] },
                new SyncedProject
                {
                    Id = "gamma", Name = "Gamma", Color = "#6aa5e8", Account = "work",
                    Repos = [new SyncedRepo { Name = "gamma-app", Remote = Url("gamma-app") }, new SyncedRepo { Name = "gamma-lib", Remote = Url("gamma-lib") }],
                },
                new SyncedProject { Id = "secret", Name = "Secret", Account = "wrong", Repos = [new SyncedRepo { Name = "secret", Remote = Url("secret") }] },
            ],
        };
        Directory.CreateDirectory(Path.GetDirectoryName(SyncedProjects.FilePath(app.Home))!);
        File.WriteAllText(SyncedProjects.FilePath(app.Home), System.Text.Json.JsonSerializer.Serialize(list,
            new System.Text.Json.JsonSerializerOptions(System.Text.Json.JsonSerializerDefaults.Web)));
        Environment.SetEnvironmentVariable("FAKE_GH_CLONES", clones);
        try
        {
            await app.Start();
            app.Main.OpenSetupCommand.Execute(null);
            await DargApp.Settle();
            var setup = app.Main.Setup!;
            Assert.Equal(["gamma", "secret"], setup.OtherMachine.Select(r => r.Listed.Id));
            Assert.True(setup.HasOtherMachine);
            var proj = Assert.Single(setup.Projects);
            Assert.Equal(["extra-lib"], proj.Missing.Select(m => m.Folder)); // the repo this machine lacks gets its own Clone
            Assert.True(proj.Missing.Single().CanClone);
            app.Shot("setup-other-machine");

            // no repo of the project is here and no clone folder is set: asked once; a clone as the wrong account fails, saying so
            var asked = new List<string>();
            var cloneRoot = Directory.CreateDirectory(Path.Combine(app.Folder, "clone-root")).FullName;
            setup.PickFolder = (title, _) => { asked.Add(title); return Task.FromResult<string?>(cloneRoot); };
            var instanceBefore = File.ReadAllText(Path.Combine(app.Home, "instance.json"));
            var secret = setup.OtherMachine.Single(r => r.Listed.Id == "secret");
            await secret.CloneCommand.ExecuteAsync(null);
            Assert.True(secret.HasError);
            Assert.Contains("Couldn't clone secret as wrong", secret.Error);
            Assert.Contains("Could not resolve to a Repository", secret.Error);
            Assert.Equal("", secret.Status);
            Assert.False(Directory.Exists(Path.Combine(cloneRoot, "secret")));
            Assert.Equal(instanceBefore, File.ReadAllText(Path.Combine(app.Home, "instance.json")));
            Assert.Single(asked);
            Assert.Equal(cloneRoot.Replace('\\', '/'), CloneLocation.Root(DiskFileStore.Instance, app.Home));
            app.Shot("setup-clone-failed");

            // Gamma: into the clone folder set before (not asked again), both repos, signed in as work
            var gamma = setup.OtherMachine.Single(r => r.Listed.Id == "gamma");
            await gamma.CloneCommand.ExecuteAsync(null);
            Assert.False(gamma.HasError, gamma.Error);
            Assert.Single(asked);
            var instance = JsonNode.Parse(File.ReadAllText(Path.Combine(app.Home, "instance.json")))!;
            var added = instance["projects"]!.AsArray().Single(p => (string?)p!["id"] == "gamma")!;
            Assert.Equal("work", InstanceConfig.Load(app.Home).Projects.Single(p => p.Id == "gamma").GitHub); // in its project.json (PRO-0005), as Load reads it
            Assert.Equal(new[] { Path.Combine(cloneRoot, "gamma-app"), Path.Combine(cloneRoot, "gamma-lib") }.Select(Path.GetFullPath),
                added["repos"]!.AsArray().Select(r => Path.GetFullPath((string)r!)));
            Assert.True(File.Exists(Path.Combine(cloneRoot, "gamma-lib", "README.md")));
            Assert.Contains(app.Main.Projects, p => p.Config.Id == "gamma"); // its tab
            Assert.Equal("gamma", app.Main.Selected!.Config.Id); // and it is open
            Assert.Contains(setup.Projects, p => p.Id == "gamma");
            Assert.Equal(["secret"], setup.OtherMachine.Select(r => r.Listed.Id));
            app.Shot("setup-cloned-project");

            // the repo of Proj that was missing goes beside the repo that is here
            var extra = proj.Missing.Single();
            await extra.CloneCommand.ExecuteAsync(null);
            Assert.False(extra.HasError, extra.Error);
            var beside = Path.Combine(Path.GetDirectoryName(Path.GetFullPath(app.Repo))!, "extra-lib");
            Assert.True(File.Exists(Path.Combine(beside, "README.md")));
            Assert.Empty(proj.Missing);
            Assert.Single(asked);

            // every call signed in with its own account's token (the project's, or none), in a folder of its own
            var calls = File.ReadAllLines(clones + ".calls").Select(l => JsonNode.Parse(l)!).ToList();
            Assert.Equal(["fake-token-wrong", "fake-token-work", "fake-token-work", ""],
                calls.Select(c => (string)c["token"]!));
            Assert.Equal("", app.Crashes());
        }
        finally { Environment.SetEnvironmentVariable("FAKE_GH_CLONES", null); }
    }
}
