using System.Diagnostics;
using System.Text.Json.Nodes;
using Avalonia.Headless.XUnit;
using Darg.Core;
using Darg.Core.Tests;
using Darg.Desktop.ViewModels;

namespace Darg.Desktop.Tests;

/// <summary>AUT-0008: the API's <c>sync</c> (state, conflicts, last syncs), <c>sync-now</c> and <c>sync-keep</c>, with
/// <see cref="TwoMachines"/> playing the other machine. The project's board is in its <c>.darg</c> on the <c>darg</c> branch,
/// and origin is a GitHub URL (fake gh says private) that insteadOf points at the bare remote, as in <c>AutoSyncTests</c>.</summary>
public class SyncApiTests
{
    const string Origin = "https://github.com/example-studio/proj.git";

    sealed record Setup(TwoMachines Machines, Card Card, string Board) : IDisposable
    {
        public string CardFile => $"tasks/Main/items/{Card.File}";
        public void Dispose() => Machines.Dispose();
    }

    static async Task<Setup> Make(DargApp app)
    {
        var tasks = Path.Combine(app.Repo, ProjectData.FolderName, "tasks");
        var board = BoardStore.CreateBoard(tasks, "Main", DargApp.Columns, "S");
        var card = BoardStore.Create(board, "round the coins", "");
        var machines = new TwoMachines(Path.Combine(app.Folder, "sync"), app.Repo);
        Git(app.Repo, "remote", "set-url", "origin", Origin);
        Git(app.Repo, "config", $"url.{machines.Remote.Replace('\\', '/')}.insteadOf", Origin);

        var file = Path.Combine(app.Home, "instance.json");
        var json = JsonNode.Parse(File.ReadAllText(file))!;
        json["projects"]![0]!["boards"] = tasks;
        File.WriteAllText(file, json.ToJsonString());

        await app.Start();
        // the round at open ends first, so nothing the test does races it (two minutes: a round is a dozen git and gh
        // processes, which ran past 30 s on a machine loaded with other suites, WOR-0338)
        await app.Until(() => app.Main.Sync["proj"] is { Rounds: >= 1, Running: false }, "the round at open to end", seconds: 120);
        return new Setup(machines, BoardStore.ReadCards(board).Single(c => c.Id == card.Id), board);
    }

    /// <summary>Both machines change the card; the Mac pushes first, so the PC's next round meets the conflict.</summary>
    static async Task Conflict(DargApp app, Setup s)
    {
        s.Machines.Mac.Round();
        s.Machines.Pc.Write(s.CardFile, "the PC's version");
        s.Machines.Mac.Write(s.CardFile, "the Mac's version");
        Assert.Equal(SyncKind.Synced, s.Machines.Mac.Round().State.Kind);
        var line = await app.Api("sync-now", new { project = "proj" });
        Assert.Contains("1 conflict", line);
    }

    static JsonObject Sync(string body) => JsonNode.Parse(body)!.AsObject();

    [AvaloniaFact]
    public async Task Sync_lists_a_conflict_with_the_other_machine_and_sync_keep_settles_it()
    {
        using var app = DargApp.Make();
        using var s = await Make(app);
        await Conflict(app, s);

        var sync = Sync(await app.Api("sync", new { project = "proj" }));
        Assert.True((bool)sync["branch"]!);
        Assert.True((bool)sync["on"]!);
        Assert.Equal("conflict", (string?)sync["state"]!["kind"]);
        Assert.Equal(1, (int)sync["state"]!["conflicts"]!);
        var row = Assert.Single(sync["conflicts"]!.AsArray())!;
        Assert.Equal(s.CardFile, (string?)row["path"]);
        Assert.Equal("edited", (string?)row["kind"]);
        Assert.Equal("the Mac", (string?)row["theirs"]!["name"]); // from the Mac's commit trailer
        var mineFile = Assert.Single(row["mineFiles"]!.AsArray())!.ToString();
        Assert.Equal("the PC's version", s.Machines.Pc.Read(mineFile));
        Assert.Contains(s.CardFile, (string?)sync["text"]);
        // the last syncs, as the Sync panel lists them: the sync-now round that met the conflict first (written in the
        // background, so it may land a moment after the round's answer)
        await app.Until(() => SyncHistory.Read("proj") is [{ Met: 1 }, ..], "the round that met the conflict in the last syncs");
        sync = Sync(await app.Api("sync", new { project = "proj" }));
        var newest = sync["last"]!.AsArray()[0]!;
        Assert.Equal("conflict", (string?)newest["kind"]);
        Assert.Contains("1 conflict met", (string?)newest["line"]);

        // keep mine: the PC's version goes back in the file, the .mine copy and the row go, and a round pushes it
        var kept = await app.Api("sync-keep", new { project = "proj", path = s.CardFile, keep = "mine" });
        Assert.Contains("Kept the version of", kept);
        Assert.Equal("the PC's version", s.Machines.Pc.Read(s.CardFile));
        Assert.Null(s.Machines.Pc.Read(mineFile));
        Assert.Empty(SyncConflicts.List(s.Machines.Pc.Darg));
        await app.Until(() => s.Machines.OnRemote(s.CardFile) == "the PC's version" && s.Machines.OnRemote(mineFile) is null,
            "the settled card pushed by the round sync-keep starts");
        await app.Until(() => app.Main.Sync["proj"] is { Running: false }, "the round to end");

        sync = Sync(await app.Api("sync", new { project = "proj" }));
        Assert.Empty(sync["conflicts"]!.AsArray());
        Assert.Equal("synced", (string?)sync["state"]!["kind"]);

        // and the Mac takes it
        Assert.Equal(SyncKind.Synced, s.Machines.Mac.Round().State.Kind);
        Assert.Equal("the PC's version", s.Machines.Mac.Read(s.CardFile));
        Assert.Empty(SyncConflicts.List(s.Machines.Mac.Darg));
        Assert.Equal("", app.Crashes());
    }

    [AvaloniaFact]
    public async Task Sync_now_pushes_a_change_and_answers_its_state()
    {
        using var app = DargApp.Make();
        using var s = await Make(app);
        await app.Api("move-card", new { project = "proj", card = s.Card.Id, column = "In Progress" });
        // the move is in the card's own file (its Status line; MER-0003 left board.json alone)
        var card = s.Machines.Pc.Read(s.CardFile)!.Replace("\r", "");
        Assert.Contains("In Progress", card);
        Assert.NotEqual(card, s.Machines.OnRemote(s.CardFile)?.Replace("\r", ""));

        var line = await app.Api("sync-now", new { project = "proj" });

        Assert.Contains("Synced Proj", line);
        Assert.Contains("synced", line);
        Assert.Contains("pushed", line);
        Assert.Equal(card, s.Machines.OnRemote(s.CardFile)?.Replace("\r", ""));
        await app.Until(() => SyncHistory.Read("proj") is [{ Pushed: true }, ..], "the pushed round in the last syncs");
        var sync = Sync(await app.Api("sync", new { project = "proj" }));
        Assert.Equal("synced", (string?)sync["state"]!["kind"]);
        Assert.True((bool)sync["last"]![0]!["pushed"]!);
        Assert.Contains("out:", (string?)sync["last"]![0]!["line"]);
        Assert.Equal("", app.Crashes());
    }

    [AvaloniaFact]
    public async Task A_bad_path_keep_or_project_answers_a_400_saying_why()
    {
        using var app = DargApp.Make();
        using var s = await Make(app);
        await Conflict(app, s);
        var api = ArtifactHost.Server!.Api;

        async Task<string> Refused(string command, object args)
        {
            var (status, body) = await api.Call(command, ApiArgs.Parse(System.Text.Json.JsonSerializer.Serialize(args)));
            Assert.Equal(400, status);
            return body;
        }

        Assert.Contains("No project \"nope\"", await Refused("sync", new { project = "nope" }));
        Assert.Contains("No project \"nope\"", await Refused("sync-now", new { project = "nope" }));
        Assert.Contains("No project \"nope\"", await Refused("sync-keep", new { project = "nope", path = s.CardFile, keep = "mine" }));
        Assert.Contains("isn't a path inside", await Refused("sync-keep", new { project = "proj", path = "../escape.md", keep = "mine" }));
        var unknown = await Refused("sync-keep", new { project = "proj", path = "tasks/Main/items/none.md", keep = "theirs" });
        Assert.Contains("No sync conflict recorded", unknown);
        Assert.Contains(s.CardFile, unknown); // names the ones there are
        Assert.Contains("theirs, mine or done", await Refused("sync-keep", new { project = "proj", path = s.CardFile, keep = "both" }));
        Assert.Contains("Missing \"path\"", await Refused("sync-keep", new { project = "proj", keep = "mine" }));

        // nothing was settled
        Assert.Single(SyncConflicts.List(s.Machines.Pc.Darg));
        // and a full path inside .darg is taken, theirs leaving the Mac's version in the file
        var kept = await app.Api("sync-keep", new { project = "proj", path = s.Machines.Pc.PathOf(s.CardFile), keep = "theirs" });
        Assert.Contains("from the Mac", kept);
        Assert.Equal("the Mac's version", s.Machines.Pc.Read(s.CardFile));
        Assert.Empty(SyncConflicts.List(s.Machines.Pc.Darg));
        Assert.Equal("", app.Crashes());
    }

    [AvaloniaFact]
    public async Task Sync_says_when_darg_is_not_on_its_branch_and_all_three_are_open_to_the_phone()
    {
        using var app = DargApp.Make();
        await app.Start();

        var sync = Sync(await app.Api("sync", new { project = "proj" }));

        Assert.False((bool)sync["branch"]!);
        Assert.Equal("off", (string?)sync["state"]!["kind"]);
        Assert.Contains("isn't on its darg branch yet", (string?)sync["text"]);
        Assert.Empty(sync["conflicts"]!.AsArray());
        foreach (var c in new[] { "sync", "sync-now", "sync-keep" }) Assert.Contains(c, RemoteAccess.Commands);
        Assert.Equal("", app.Crashes());
    }

    static string Git(string dir, params string[] args)
    {
        var psi = new ProcessStartInfo("git") { WorkingDirectory = dir, RedirectStandardOutput = true, RedirectStandardError = true, UseShellExecute = false };
        foreach (var a in args) psi.ArgumentList.Add(a);
        using var p = Process.Start(psi)!;
        var output = p.StandardOutput.ReadToEndAsync();
        var error = p.StandardError.ReadToEnd();
        p.WaitForExit();
        if (p.ExitCode != 0) throw new InvalidOperationException($"git {string.Join(' ', args)}: {error}");
        return output.Result;
    }
}
