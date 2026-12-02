using System.Diagnostics;
using System.Text;
using Avalonia.Controls;
using Avalonia.Headless.XUnit;
using Darg.Core;
using Xunit;

namespace Darg.Desktop.Tests;

/// <summary>DAR-0007: the switch itself, as the PC and the Mac will make it. Two clones of one repo (two instances open
/// at once, the repo at two paths with one folder name, one origin: a GitHub URL fake gh calls private, which git's
/// insteadOf points at a bare repo) each have their own plain <c>.darg</c> with the board in it, as a board Darg made is:
/// what they shared once (a card, a report, the mistake log), then cards of their own, the shared card and the board.json
/// changed differently on each, the mistake log grown differently, and reports and artifacts of their own. The PC presses
/// Sync now first and pushes; the Mac presses it, attaches from the remote and brings its own files in. Then each file
/// either had is on both: one side's alone as it was, a shared one once, and a differing one as the PC's (the branch's)
/// with the Mac's beside it as <c>.mine</c>. A further round on each leaves the two the same. Every file checked is named
/// in the test's output and in <c>checked-files.txt</c> in the PC's folder.</summary>
public class TwoMachineSyncTests(ITestOutputHelper output)
{
    const string Origin = "https://github.com/example-studio/proj.git";

    static readonly byte[] Png = Convert.FromBase64String("iVBORw0KGgoAAAANSUhEUgAAAAEAAAABCAYAAAAfFcSJAAAADUlEQVR42mP8z8BQDwAEhQGAhKmMIQAAAABJRU5ErkJggg==");

    [AvaloniaFact]
    public async Task Two_machines_first_syncs_keep_every_file_on_both()
    {
        using var pc = DargApp.MakeWithBoardsInDarg("TwoMachineSync-pc");
        using var mac = DargApp.MakeWithBoardsInDarg("TwoMachineSync-mac");
        Assert.Equal(Path.GetFileName(pc.Repo), Path.GetFileName(mac.Repo)); // one repo, cloned on two machines
        var bare = Clones(pc, mac);
        var pcDarg = Path.Combine(pc.Repo, ProjectData.FolderName);
        var macDarg = Path.Combine(mac.Repo, ProjectData.FolderName);

        // what both machines had once: a card, a report, the mistake log (copied across by hand before there was a sync)
        var coins = pc.Card("count the coins", "To Do");
        Write(ReportStore.FolderFor("proj", pc.Home), "20261130-0900-T-0001.md", "---\ncard: T-0001\ntitle: count the coins\nread: true\n---\n\n## Asked\nCount them.\n");
        var log = MistakeLog.PathFor("proj", pc.Home);
        Directory.CreateDirectory(Path.GetDirectoryName(log)!);
        File.WriteAllText(log, "# Mistake log\n\n## Entries\n\n### 2026-11-30: counted twice\n- **Category:** process\n");
        Assert.StartsWith(pcDarg, log); // the reports, mistakes and artifacts folders are all in .darg
        Assert.StartsWith(pcDarg, ArtifactStore.Folder("proj", pc.Home));
        Directory.Delete(macDarg, true);
        Copy(pcDarg, macDarg);

        // the PC's own: a card, the shared card edited, a report, an artifact, a mistake
        pc.Card("stack the coins", "To Do");
        Append(Path.Combine(pc.BoardFolder, "items", CardFile(pc.BoardFolder, coins.Id)), "\nEdited on the PC: in tens.\n");
        Write(ReportStore.FolderFor("proj", pc.Home), "20261201-0900-T-0002.md", "---\ncard: T-0002\ntitle: stack the coins\nread: false\n---\n\n## Done\nStacked.\n");
        Write(Path.Combine(ArtifactStore.Folder("proj", pc.Home), "pcagent01"), "coins.html", "<title>Coins</title><p>made on the PC</p>\n");
        Append(log, "\n### 2026-12-01: on the PC\n- **Category:** pc\n");

        // the Mac's own: a board with a card, the shared card moved and edited, a report, an artifact with a picture,
        // a note, a mistake
        var errands = BoardStore.CreateBoard(mac.Boards, "Errands", DargApp.Columns, "E");
        var jar = BoardStore.Create(errands, "buy a coin jar");
        BoardStore.Move(mac.BoardFolder, coins.Id, mac.ColumnId("In Progress"));
        Append(Path.Combine(mac.BoardFolder, "items", CardFile(mac.BoardFolder, coins.Id)), "\nEdited on the Mac: by weight.\n");
        Write(ReportStore.FolderFor("proj", mac.Home), "20261201-1000-E-0001.md", "---\ncard: E-0001\ntitle: buy a coin jar\nread: false\n---\n\n## Done\nBought.\n");
        var macArtifacts = Path.Combine(ArtifactStore.Folder("proj", mac.Home), "macagent01");
        Write(macArtifacts, "jar.html", "<title>Jar</title><img src=\"jar.png\">\n");
        File.WriteAllBytes(Path.Combine(macArtifacts, "jar.png"), Png);
        Write(Path.Combine(macDarg, "notes"), "coin jar.md", "---\ncolumn: Ideas\n---\nA jar for the coins.\n");
        Append(MistakeLog.PathFor("proj", mac.Home), "\n### 2026-12-01: on the Mac\n- **Category:** mac\n");

        await pc.Start();
        await mac.Start();
        await pc.Until(() => pc.Board.Lists.SelectMany(l => l.Cards).Count() == 2, "the PC's board to show its two cards");
        mac.Board.SelectedBoard = "Main"; // Errands comes first A to Z
        await mac.Until(() => mac.Board.Lists.SelectMany(l => l.Cards).Select(c => c.Id).SequenceEqual([coins.Id]), "the Mac's Main board to show its card");

        // the PC first: Sync now, its confirm, and the push
        var pcHad = Files(pcDarg);
        var pcLine = await FirstSync(pc);
        Assert.Contains("pushed", pcLine);
        Assert.True(DargBranch.IsAttached(pc.Repo), pcLine);

        // then the Mac: it attaches from the remote's darg and brings its own files in, keeping both sides of a differing one
        var macHad = Files(macDarg);
        var macLine = await FirstSync(mac);
        Assert.Contains("started from origin's darg", macLine);
        Assert.Contains("both sides kept", macLine);
        Assert.Contains("pushed", macLine);
        Assert.True(DargBranch.IsAttached(mac.Repo), macLine);
        Assert.False(Directory.Exists(Path.Combine(mac.Repo, DargBranch.Aside)), $"the Mac left files in {DargBranch.Aside}: {macLine}");

        // a further round on each: the PC takes what the Mac brought in, and the Mac finds nothing new
        var pcAgain = await Round(pc);
        Assert.Contains("pulled", pcAgain);
        await Round(mac);
        await Round(pc);

        // every file either machine had is on both: as it was, once, or (differing) the PC's with the Mac's as .mine
        var pcNow = Files(pcDarg);
        var macNow = Files(macDarg);
        var named = new List<string>();
        var differing = new List<string>();
        foreach (var path in pcHad.Keys.Union(macHad.Keys).Order(StringComparer.Ordinal))
        {
            var onPc = pcHad.GetValueOrDefault(path);
            var onMac = macHad.GetValueOrDefault(path);
            if (onPc is not null && onMac is not null && !DargBranch.SameContent(onPc, onMac))
            {
                var mine = SyncConflicts.MineName(path);
                foreach (var (machine, now) in new[] { ("PC", pcNow), ("Mac", macNow) })
                {
                    Assert.True(now.ContainsKey(path), $"{path} gone from the {machine}");
                    Assert.True(DargBranch.SameContent(onPc, now[path]), $"{path} on the {machine} isn't the PC's (the branch's) copy");
                    Assert.True(now.ContainsKey(mine), $"{mine}, the Mac's copy of {path}, isn't on the {machine}");
                    Assert.True(DargBranch.SameContent(onMac, now[mine]), $"{mine} on the {machine} isn't the Mac's copy of {path}");
                }
                named.Add($"differing, kept both  {path}  (+ {mine})");
                differing.Add(path);
                continue;
            }
            var had = onPc ?? onMac!;
            var whose = onPc is null ? "the Mac's alone" : onMac is null ? "the PC's alone" : "the same on both";
            foreach (var (machine, now) in new[] { ("PC", pcNow), ("Mac", macNow) })
            {
                Assert.True(now.ContainsKey(path), $"{path} ({whose}) isn't on the {machine}");
                Assert.True(DargBranch.SameContent(had, now[path]), $"{path} ({whose}) changed on the {machine}");
                if (onPc is not null && onMac is not null)
                    Assert.False(now.ContainsKey(SyncConflicts.MineName(path)), $"{path} is the same on both, yet the {machine} has a .mine copy");
            }
            named.Add($"{whose,-17}      {path}");
        }

        // the two machines end the same
        Assert.Equal(pcNow.Keys.Order(StringComparer.Ordinal), macNow.Keys.Order(StringComparer.Ordinal));
        foreach (var path in pcNow.Keys)
            Assert.True(DargBranch.SameContent(pcNow[path], macNow[path]), $"{path} differs between the PC and the Mac after the rounds");
        named.Add($"identical on both after the rounds: {pcNow.Count} files");

        File.WriteAllLines(Path.Combine(pc.Folder, "checked-files.txt"), named);
        foreach (var line in named) output.WriteLine(line);

        // what the test is about is all there: each machine's own, the shared, and the differing card, board and log
        Assert.Contains(named, l => l.StartsWith("the PC's alone") && l.Contains("T-0002 - stack the coins.md"));
        Assert.Contains(named, l => l.StartsWith("the Mac's alone") && l.Contains("tasks/Errands/items/E-0001"));
        Assert.Contains(named, l => l.StartsWith("the Mac's alone") && l.EndsWith("artifacts/macagent01/jar.png"));
        Assert.Contains(named, l => l.StartsWith("the PC's alone") && l.EndsWith("artifacts/pcagent01/coins.html"));
        Assert.Contains(named, l => l.StartsWith("the same on both") && l.EndsWith("reports/20261130-0900-T-0001.md"));
        Assert.Contains("tasks/Main/board.json", differing);
        Assert.Contains("mistakes/mistake_log.md", differing);
        Assert.Contains(differing, p => p.StartsWith("tasks/Main/items/T-0001"));

        // the conflicts are recorded for the person to settle, the same on both
        var rows = SyncConflicts.List(pcDarg).Select(r => r.Path).ToList();
        foreach (var path in differing) Assert.Contains(path, rows);

        // and each machine's board shows the cards: the Mac's Main with the PC's card, the PC's Errands board with the Mac's
        mac.Board.SelectedBoard = "Main"; // the project opened again for the move, on its first board
        await mac.Until(() => mac.Board.Lists.SelectMany(l => l.Cards).Select(c => c.Id).Order().SequenceEqual(["T-0001", "T-0002"]),
            "the Mac's board to show both Main cards");
        Assert.Contains(BoardStore.ReadCards(Path.Combine(pc.Boards, "Errands")), c => c.Id == jar.Id);
        Assert.Equal("", pc.Crashes());
        Assert.Equal("", mac.Crashes());
        Assert.NotEqual("", Git(bare, "rev-parse", "darg").Trim());
    }

    /// <summary>The bare remote both clones push to, as origin: a GitHub URL (fake gh calls it private) that git's insteadOf
    /// points at the bare repo. The PC pushes main; the Mac fetches it, so the two are clones of one repo.</summary>
    static string Clones(DargApp pc, DargApp mac)
    {
        var bare = Path.Combine(pc.Folder, "remote.git");
        Git(pc.Folder, "init", "-q", "--bare", "-b", "main", bare);
        foreach (var app in new[] { pc, mac })
        {
            Git(app.Repo, "remote", "add", "origin", Origin);
            Git(app.Repo, "config", $"url.{bare.Replace('\\', '/')}.insteadOf", Origin);
        }
        Git(pc.Repo, "push", "-q", "origin", "HEAD:refs/heads/main");
        Git(mac.Repo, "fetch", "-q", "origin");
        Assert.Equal(Git(pc.Repo, "rev-parse", "HEAD"), Git(mac.Repo, "rev-parse", "origin/main"));
        return bare;
    }

    /// <summary>Sync now pressed on a project not yet on its branch: the confirm shows, Yes, sync runs it. Answers its line.</summary>
    static async Task<string> FirstSync(DargApp app)
    {
        app.Be();
        var button = app.Window.FindControl<Button>("SyncNowButton") ?? throw new InvalidOperationException("No Sync now button.");
        Assert.Same(app.Main.SyncNowCommand, button.Command);
        await app.Main.SyncNowCommand.ExecuteAsync(null);
        Assert.Contains("First sync for Proj", app.Main.SyncConfirm);
        app.Shot("confirm");
        var yes = app.Window.FindControl<StackPanel>("SyncConfirmBox")!.Children.OfType<Button>().Single(b => b.Content as string == "Yes, sync");
        Assert.Same(app.Main.ConfirmSyncCommand, yes.Command);
        await app.Main.ConfirmSyncCommand.ExecuteAsync(null);
        await app.Until(() => !app.Main.Syncing, "the first sync to finish", 60);
        Assert.Contains("Synced Proj", app.Main.SyncLine);
        await DargApp.Settle();
        app.Shot("synced");
        return app.Main.SyncLine;
    }

    /// <summary>Sync now pressed on a project already on its branch: one round. Answers its line.</summary>
    static async Task<string> Round(DargApp app)
    {
        app.Be();
        await app.Main.SyncNowCommand.ExecuteAsync(null);
        await app.Until(() => !app.Main.Syncing, "the round to finish", 60);
        Assert.Null(app.Main.SyncConfirm);
        Assert.Contains("Synced Proj", app.Main.SyncLine);
        await DargApp.Settle();
        return app.Main.SyncLine;
    }

    /// <summary>Every file in a <c>.darg</c> by its path there (forward slashes), but the worktree's own <c>.git</c> file.</summary>
    static Dictionary<string, byte[]> Files(string darg)
    {
        AgentStore.Flush();
        var files = new Dictionary<string, byte[]>(StringComparer.Ordinal);
        foreach (var file in Directory.EnumerateFiles(darg, "*", SearchOption.AllDirectories))
        {
            var path = Path.GetRelativePath(darg, file).Replace('\\', '/');
            if (path == ".git") continue;
            using var s = new FileStream(file, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete);
            using var m = new MemoryStream();
            s.CopyTo(m);
            files[path] = m.ToArray();
        }
        return files;
    }

    static string CardFile(string board, string id) =>
        Path.GetFileName(Directory.GetFiles(Path.Combine(board, "items"), id + " - *.md").Single());

    static void Write(string folder, string name, string text)
    {
        Directory.CreateDirectory(folder);
        File.WriteAllText(Path.Combine(folder, name), text, new UTF8Encoding(false));
    }

    static void Append(string file, string text) => File.AppendAllText(file, text, new UTF8Encoding(false));

    static void Copy(string from, string to)
    {
        foreach (var file in Directory.EnumerateFiles(from, "*", SearchOption.AllDirectories))
        {
            var target = Path.Combine(to, Path.GetRelativePath(from, file));
            Directory.CreateDirectory(Path.GetDirectoryName(target)!);
            File.Copy(file, target);
        }
    }

    static string Git(string dir, params string[] args)
    {
        var psi = new ProcessStartInfo("git") { WorkingDirectory = dir, RedirectStandardOutput = true, RedirectStandardError = true, UseShellExecute = false };
        foreach (var a in args) psi.ArgumentList.Add(a);
        using var p = Process.Start(psi)!;
        var stdout = p.StandardOutput.ReadToEndAsync();
        var stderr = p.StandardError.ReadToEnd();
        p.WaitForExit();
        if (p.ExitCode != 0) throw new InvalidOperationException($"git {string.Join(' ', args)}: {stderr}");
        return stdout.Result;
    }
}
