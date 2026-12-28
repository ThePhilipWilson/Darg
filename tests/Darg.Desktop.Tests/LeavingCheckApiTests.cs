using Darg.Core.Tests;
using System.Diagnostics;
using System.Net;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
using Avalonia.Headless.XUnit;
using Darg.Core;
using Darg.Desktop.ViewModels;
using Darg.Mobile;

namespace Darg.Desktop.Tests;

public class LeavingCheckApiTests
{
    const string Origin = "https://github.com/example-studio/proj.git";

    static string Remote(DargApp app, string rule)
    {
        var bare = Path.Combine(app.Folder, "remote.git");
        Git(app.Folder, "init", "-q", "--bare", "-b", "main", bare);
        Git(app.Repo, "remote", "add", "origin", Origin);
        Git(app.Repo, "config", $"url.{bare.Replace('\\', '/')}.insteadOf", Origin);
        Git(app.Repo, "push", "-q", "-u", "origin", "HEAD:refs/heads/main");
        Git(app.Repo, "branch", "--set-upstream-to=origin/main");
        File.AppendAllText(Path.Combine(app.Repo, ".git", "info", "exclude"), "\n.claude/worktrees/\n");
        var configFile = Path.Combine(app.Home, "instance.json");
        var config = JsonNode.Parse(File.ReadAllText(configFile))!;
        config["projects"]![0]!["commits"] = new JsonObject { [app.Repo] = rule };
        File.WriteAllText(configFile, config.ToJsonString(new JsonSerializerOptions { WriteIndented = true }));
        return bare;
    }

    static void SetSync(DargApp app, bool on)
    {
        var configFile = Path.Combine(app.Home, "instance.json");
        var config = JsonNode.Parse(File.ReadAllText(configFile))!;
        config["projects"]![0]!["sync"] = on;
        File.WriteAllText(configFile, config.ToJsonString(new JsonSerializerOptions { WriteIndented = true }));
    }

    static void Commit(string repo, string file, string message)
    {
        File.WriteAllText(Path.Combine(repo, file), message);
        Git(repo, "add", file);
        Git(repo, "commit", "-q", "-m", message);
    }

    static async Task<JsonObject> Check(DargApp app, object args) => JsonNode.Parse(await app.Api("leaving-check", args))!.AsObject();

    static List<string> Kinds(JsonObject answer) => answer["findings"]!.AsArray().Select(f => (string)f!["kind"]!).ToList();

    static JsonObject Finding(JsonObject answer, string kind) =>
        answer["findings"]!.AsArray().Select(f => f!.AsObject()).Single(f => (string)f["kind"]! == kind);

    static string? RemoteHead(string bare, string branch)
    {
        try { return Git(bare, "rev-parse", "--verify", "--quiet", $"refs/heads/{branch}"); }
        catch (InvalidOperationException) { return null; }
    }

    [AvaloniaFact]
    public async Task It_answers_the_findings_push_false_pushes_nothing_and_push_true_pushes_what_the_rule_allows()
    {
        using var app = DargApp.Make();
        var bare = Remote(app, "push");
        var pushedMain = RemoteHead(bare, "main");
        var card = app.Card("make the coins round", "To Do");
        var branch = card.Id.ToLowerInvariant();
        await app.Start();

        using var turns = app.HoldTurns();
        var agent = app.Agents.Start("work on the coins", app.Repo, cardId: card.Id, name: $"{card.Id} coins");
        await app.Until(() => agent.State == AgentState.Working, "the agent to be at work");
        var tree = Path.Combine(app.Repo, ".claude", "worktrees", branch);
        Git(app.Repo, "worktree", "add", "-q", tree, "-b", branch, "HEAD");
        Commit(tree, "coins.txt", $"{card.Id}: round coins");
        Commit(app.Repo, "main.txt", "Main moves on");
        File.WriteAllText(Path.Combine(app.Repo, "half.txt"), "not yet");

        foreach (var args in new object[] { new { project = "proj" }, new { project = "proj", push = false } })
        {
            var answer = await Check(app, args);
            Assert.False((bool)answer["clean"]!);
            Assert.Null(answer["pushed"]);
            Assert.Equal(["uncommitted", "unpushed", "cardBranch", "liveAgent", "dargNotSynced"], Kinds(answer));
            Assert.True((bool)Finding(answer, "unpushed")["fixableByPush"]!);
            Assert.True((bool)Finding(answer, "cardBranch")["fixableByPush"]!);
            Assert.False((bool)Finding(answer, "uncommitted")["fixableByPush"]!);
            Assert.Contains("half.txt", (string)Finding(answer, "uncommitted")["text"]!);
            Assert.Contains(card.Id, (string)Finding(answer, "liveAgent")["text"]!);
            Assert.Equal("proj", (string)Finding(answer, "unpushed")["project"]!);
            Assert.Equal(Path.GetFileName(app.Repo), (string)Finding(answer, "unpushed")["repoName"]!);
            Assert.Equal(pushedMain, RemoteHead(bare, "main"));
            Assert.Null(RemoteHead(bare, branch));
        }

        var after = await Check(app, new { project = "proj", push = true });
        var pushed = after["pushed"]!.AsArray().Select(p => p!.AsObject()).ToList();
        Assert.Equal(["main", branch], pushed.Select(p => (string)p["branch"]!));
        Assert.Equal(["origin/main", $"origin/{branch}"], pushed.Select(p => (string)p["to"]!));
        Assert.All(pushed, p => Assert.Equal(1, (int)p["commits"]!));
        Assert.Equal(Git(app.Repo, "rev-parse", "HEAD"), RemoteHead(bare, "main"));
        Assert.Equal(Git(tree, "rev-parse", "HEAD"), RemoteHead(bare, branch));
        Assert.Equal(["uncommitted", "liveAgent", "dargNotSynced"], Kinds(after));

        Assert.Equal(["uncommitted", "liveAgent", "dargNotSynced"], Kinds(await Check(app, new { })));
        turns.Release();
        Assert.Equal("", app.Crashes());
    }

    [AvaloniaFact]
    public async Task A_repo_whose_rule_is_not_push_is_reported_and_never_pushed()
    {
        using var app = DargApp.Make();
        var bare = Remote(app, "commit");
        var pushedMain = RemoteHead(bare, "main");
        Commit(app.Repo, "main.txt", "Main moves on");
        await app.Start();

        var answer = await Check(app, new { project = "proj", push = true });
        Assert.Empty(answer["pushed"]!.AsArray());
        var unpushed = Finding(answer, "unpushed");
        Assert.False((bool)unpushed["fixableByPush"]!);
        Assert.Contains("the commit rule here is commit", (string)unpushed["text"]!);
        Assert.Equal(pushedMain, RemoteHead(bare, "main"));
    }

    [AvaloniaFact]
    public async Task A_project_with_its_code_pushed_and_darg_synced_is_clean()
    {
        using var app = DargApp.Make();
        Remote(app, "push");
        var darg = Path.Combine(app.Repo, ProjectData.FolderName);
        Git(app.Repo, "worktree", "add", "-q", "--orphan", "-b", "darg", darg);
        ProjectData.MoveSettings(DiskFileStore.Instance, app.Home);
        Git(darg, "add", "project.json");
        Commit(darg, "README.md", "Darg's working files");
        Git(darg, "push", "-q", "-u", "origin", "darg");
        File.AppendAllText(Path.Combine(app.Repo, ".git", "info", "exclude"), ".darg/\n");
        SetSync(app, false);
        await app.Start();
        await app.Until(() => app.Main.Sync["proj"] is { Rounds: >= 1, Running: false }, "the round at open to end", DargApp.GitWorkSeconds);

        var clean = await Check(app, new { project = "proj" });
        Assert.True((bool)clean["clean"]!, clean.ToJsonString());
        Assert.Empty(clean["findings"]!.AsArray());

        File.WriteAllText(Path.Combine(darg, "note.md"), "jotted");
        Assert.Equal(["dargUncommitted"], Kinds(await Check(app, new { project = "proj" })));
        var pushed = await Check(app, new { project = "proj", push = true });
        Assert.True((bool)pushed["clean"]!, pushed.ToJsonString());
        Assert.Equal("darg", (string?)Assert.Single(pushed["pushed"]!.AsArray())!["branch"]);
    }

    [AvaloniaFact]
    public async Task A_push_the_remote_refuses_comes_back_as_a_finding()
    {
        using var app = DargApp.Make();
        var bare = Remote(app, "push");
        var other = Path.Combine(app.Folder, "other");
        Git(app.Folder, "clone", "-q", bare, other);
        Commit(other, "theirs.txt", "From the other machine");
        Git(other, "push", "-q", "origin", "main");
        var theirs = RemoteHead(bare, "main");
        Commit(app.Repo, "main.txt", "Main moves on");
        await app.Start();

        var answer = await Check(app, new { project = "proj", push = true });
        Assert.Empty(answer["pushed"]!.AsArray());
        Assert.False((bool)answer["clean"]!);
        Assert.Equal("main", (string?)Finding(answer, "behind")["branch"]);
        Assert.DoesNotContain("unpushed", Kinds(answer));
        Assert.Equal(theirs, RemoteHead(bare, "main"));
    }

    [AvaloniaFact]
    public async Task The_phones_server_refuses_it_with_403_and_leaves_it_off_its_list()
    {
        Assert.DoesNotContain("leaving-check", RemoteAccess.Commands);
        using var app = DargApp.Make();
        await app.Start();
        Assert.Contains("leaving-check: ", ArtifactHost.Server!.Api.Help());

        var pair = JsonNode.Parse(await app.Api("phone-pair"))!;
        var q = System.Web.HttpUtility.ParseQueryString(new Uri((string)pair["uri"]!).Query);
        var link = PairingLink.Parse($"darg://pair?v=1&name=Desk&hosts=127.0.0.1&port={q["port"]}&code={q["code"]}&fp={q["fp"]}")!;
        var phone = await Pairer.Pair(link, "Phone", new Darg.Mobile.Adapters.HttpPhoneNetwork());
        using var http = new HttpClient(Darg.Mobile.Adapters.HttpPhoneNetwork.PinnedHandler(phone.Fingerprint));
        http.DefaultRequestHeaders.Authorization = new System.Net.Http.Headers.AuthenticationHeaderValue("Bearer", phone.Token);
        var root = phone.Address.TrimEnd('/');

        var refused = await http.PostAsync($"{root}/api/leaving-check", new StringContent("""{"project":"proj","push":true}""", Encoding.UTF8, "application/json"));
        Assert.Equal(HttpStatusCode.Forbidden, refused.StatusCode);
        Assert.Contains("can't be called from a phone", await refused.Content.ReadAsStringAsync());
        Assert.DoesNotContain("leaving-check", await http.GetStringAsync($"{root}/api"));
        Assert.Equal(HttpStatusCode.OK, (await http.PostAsync($"{root}/api/projects", new StringContent("{}"))).StatusCode);
    }

    [AvaloniaFact]
    public async Task Fettles_briefing_carries_the_command_and_says_to_use_it_when_asked_about_leaving()
    {
        using var app = DargApp.Make();
        await app.Start();
        var mascot = app.Main.Mascot;
        mascot.Compose = "can I leave?";
        mascot.SendCommand.Execute(null);
        await app.Until(() => app.ClaudeCalls().Any(c => (string?)c["kind"] == "start"), "Fettle's process to start");
        var args = app.ClaudeCalls().First(c => (string?)c["kind"] == "start")["args"]!.AsArray().Select(a => (string)a!).ToList();
        var briefing = File.ReadAllText(args[args.IndexOf("--append-system-prompt-file") + 1]);
        Assert.Contains($"leaving-check: {MainViewModel.LeavingCheckUsage}", briefing);
        Assert.Contains("\"can I leave?\"", briefing);
        Assert.Contains("Pass push: true only when he asks you to push", briefing);
    }

    static string Git(string cwd, params string[] args)
    {
        var (output, error, code) = BoundedGit.Git(cwd, args, before: ["-c", "user.name=t", "-c", "user.email=t@example.com"]);
        if (code != 0) throw new InvalidOperationException($"git {string.Join(' ', args)}: {error}");
        return output.Trim();
    }
}
