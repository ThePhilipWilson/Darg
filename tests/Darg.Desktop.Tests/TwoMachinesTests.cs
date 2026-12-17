using System.Text.Json.Nodes;
using Avalonia.Headless.XUnit;
using Darg.Core;
using Darg.Desktop.ViewModels;

namespace Darg.Desktop.Tests;

/// <summary>AGE-0009: the whole trip, which each AGE card before it tests a part of. Two instances stand in for the PC and the
/// Mac, open at once, each with its own copy of the project's repo at a different path (the same folder name, as one repo
/// cloned on two machines is), and its .darg/agents copied between them as a sync would. An agent runs a turn on the PC; the
/// Mac lists it as running there while the mark is set, then with its transcript and preview, carries it on with its
/// conversation brought in under the Mac's own key, and the PC, seeing that, ends its copy. With the conversation gone the
/// Mac starts fresh from the transcript instead.
///
/// Both apps share one process, so whichever acts is made the process's instance first (<see cref="DargApp.Be"/>): a
/// machine's id and an agent's process take theirs from it. Claude's own folder is one for both, which is no help to a
/// resume: Claude keys a conversation by the folder's path, and the repos' paths differ. Fake claude refuses a resume whose
/// conversation isn't under its folder's key (FAKE_NO_SESSION=missing), as the real CLI does.</summary>
public class TwoMachinesTests
{
    static readonly byte[] Png = Convert.FromBase64String("iVBORw0KGgoAAAANSUhEUgAAAAEAAAABCAYAAAAfFcSJAAAADUlEQVR42mP8z8BQDwAEhQGAhKmMIQAAAABJRU5ErkJggg==");

    const string Screenshot = "mcp__fake__screenshot";

    /// <summary>The PC and the Mac: two instances, the same repo at two paths.</summary>
    static (DargApp Pc, DargApp Mac) PcAndMac(string test)
    {
        var pc = DargApp.Make(test + "-pc");
        var mac = DargApp.Make(test + "-mac");
        Assert.NotEqual(pc.Repo, mac.Repo, StringComparer.OrdinalIgnoreCase);
        Assert.Equal(Path.GetFileName(pc.Repo), Path.GetFileName(mac.Repo)); // one repo, cloned on two machines
        return (pc, mac);
    }

    /// <summary>Fake claude refuses a --resume only when the conversation isn't under its folder's key, as the real CLI does.</summary>
    sealed class RefuseMissing : IDisposable
    {
        public RefuseMissing() => Environment.SetEnvironmentVariable("FAKE_NO_SESSION", "missing");
        public void Dispose() => Environment.SetEnvironmentVariable("FAKE_NO_SESSION", null);
    }

    /// <summary>What a sync does to the project's .darg/agents: every file from one machine's copied over the other's.</summary>
    static void Sync(string from, string to)
    {
        AgentStore.Flush(); // what the machine had saved, not half of it
        foreach (var file in Directory.EnumerateFiles(from, "*", SearchOption.AllDirectories))
        {
            var target = Path.Combine(to, Path.GetRelativePath(from, file));
            Directory.CreateDirectory(Path.GetDirectoryName(target)!);
            for (var tries = 0; ; tries++)
                try
                {
                    using (var source = new FileStream(file, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete))
                    using (var copy = new FileStream(target, FileMode.Create, FileAccess.Write, FileShare.Read))
                        source.CopyTo(copy);
                    break;
                }
                catch (IOException) when (tries < 50) { Thread.Sleep(20); }
        }
    }

    /// <summary>The machine's list reads its store after a sync, as its watcher would (AGE-0007), while it is the
    /// process's instance: the watcher's own read is let through first, so none comes later under the other machine.</summary>
    static async Task Follow(DargApp app)
    {
        app.Be();
        await DargApp.Settle(700);
        await app.Agents.FollowNow();
        await DargApp.Settle();
    }

    static AgentRecord? Saved(string store, string id)
    {
        AgentStore.Flush();
        return AgentStore.Read(AgentStore.PathOf(store, id), PathTokens.ForStore(store, AgentStore.PlaceOf(store)?.Home));
    }

    static List<List<string>> Starts(DargApp app) =>
        app.ClaudeCalls().Where(c => (string?)c["kind"] == "start").Select(c => c["args"]!.AsArray().Select(a => (string)a!).ToList()).ToList();

    static JsonObject? ResumeOf(DargApp app, string session) =>
        app.ClaudeCalls().FirstOrDefault(c => (string?)c["kind"] == "start" && c["args"]!.AsArray().Select(a => (string?)a).ToList() is var args
            && args.IndexOf("--resume") is var i and >= 0 && i + 1 < args.Count && args[i + 1] == session);

    static bool SamePath(string? a, string b) =>
        a is not null && string.Equals(Path.GetFullPath(a).TrimEnd('\\', '/'), Path.GetFullPath(b).TrimEnd('\\', '/'), StringComparison.OrdinalIgnoreCase);

    static string Fwd(string path) => path.Replace('\\', '/');

    /// <summary>On the PC: an agent started that takes a screenshot (written into its own previews), its turn held.</summary>
    static async Task<AgentViewModel> StartOnThePc(DargApp pc)
    {
        var shot = Path.Combine(Directory.CreateDirectory(Path.Combine(pc.Folder, "Pictures")).FullName, "shot.png");
        File.WriteAllBytes(shot, Png);
        await pc.Start();
        await pc.Api("start-agent", new { project = "proj", prompt = $"tidy the docs FAKE_IMAGE {Fwd(shot)}", name = "Tidy the docs" });
        return pc.Agents.Agents.Single();
    }

    [AvaloniaFact]
    public async Task An_agent_run_on_the_PC_is_carried_on_on_the_Mac_and_the_PC_ends_its_copy()
    {
        using var refuse = new RefuseMissing();
        var (pc, mac) = PcAndMac("TwoMachines-carry");
        using var _pc = pc;
        using var _mac = mac;
        var pcStore = AgentStore.Folder("proj", pc.Home, pc.UserHomeFolder);
        var macStore = AgentStore.Folder("proj", mac.Home, mac.UserHomeFolder);
        var pcHere = Machines.This(pc.Env, pc.Home);
        var macHere = Machines.This(mac.Env, mac.Home);
        Assert.NotEqual(pcHere.Id, macHere.Id);

        // the PC: a turn under way, marked as running there
        using var pcTurn = pc.HoldTurns(name: "pc-turn");
        var onPc = await StartOnThePc(pc);
        var id = onPc.Id;
        await pc.Until(() => onPc.SessionId is not null && onPc.State == AgentState.Working, "the agent to be mid-turn on the PC");
        var session = onPc.SessionId!;
        await pc.Until(() => Saved(pcStore, id) is { TurnStarted: not null, SessionId: not null } r && r.Machine?.Id == pcHere.Id,
            "the PC's record to carry its running mark");
        Assert.Contains("\"{repo:repo}\"", File.ReadAllText(AgentStore.PathOf(pcStore, id))); // its folder as a token, so the Mac reads its own

        // the sync brings it to the Mac, which lists it as running on the PC and sends it nothing
        Sync(pcStore, macStore);
        await mac.Start();
        var onMac = mac.Agents.Find(id) ?? throw new InvalidOperationException("The Mac didn't list the PC's agent." + Environment.NewLine + mac.Diagnose());
        Assert.True(SamePath(onMac.Cwd, mac.Repo), $"its folder on the Mac is the Mac's repo, not {onMac.Cwd}");
        var since = Saved(macStore, id)!.TurnStarted!.Value;
        var running = $"Running on {Machines.Label(pcHere, macHere)} since {since.ToLocalTime():HH:mm}";
        Assert.Equal(running, onMac.RunningOn);
        Assert.Equal(running, onMac.StateText);
        Assert.True(onMac.RunningElsewhere);
        Assert.False(onMac.CanCompose);
        Assert.Contains(onMac.Items, i => i is UserItem u && u.Text.StartsWith("tidy the docs", StringComparison.Ordinal));
        onMac.Compose = "carry on";
        onMac.SendCommand.Execute(null);
        await DargApp.Settle(300);
        Assert.Equal("carry on", onMac.Compose); // not sent
        Assert.Null(ResumeOf(mac, session));
        onMac.Compose = "";
        mac.Project.Section = Section.Agents; // not through the API: the process has one, and its commands are the app started last's
        mac.Agents.Selected = onMac;
        await DargApp.Settle(300);
        mac.Shot("mac-sees-it-running-on-the-pc");

        // the PC's turn ends; it keeps its conversation with the agent, and the sync brings that and the preview over
        pc.Be();
        pcTurn.Release();
        await pc.Until(() => onPc.State == AgentState.Idle, "the PC's turn to end");
        var kept = Path.Combine(AgentStore.AgentFolder(macStore, id), "session", session + ".jsonl");
        var pcKept = Path.Combine(AgentStore.AgentFolder(pcStore, id), "session", session + ".jsonl");
        await pc.Until(() => Saved(pcStore, id) is { TurnStarted: null } && File.Exists(pcKept), "the PC's record with its mark cleared, and its conversation kept");
        var pcSteps = onPc.Items.OfType<ToolItem>().Count();
        Sync(pcStore, macStore);
        await Follow(mac);
        await mac.Until(() => mac.Agents.Find(id) is { RunningElsewhere: false, CanCompose: true }, "the Mac to see the PC's turn over");
        onMac = mac.Agents.Find(id)!;
        Assert.Equal(pcSteps, onMac.Items.OfType<ToolItem>().Count()); // its transcript, step for step
        Assert.Contains(onMac.Items, i => i is NoteItem n && n.Text.StartsWith("Turn done", StringComparison.Ordinal));
        var picture = onMac.Items.OfType<ToolItem>().Single(t => t.Name == Screenshot).Gallery.Single().File;
        Assert.True(AgentPictures.Under(picture, Path.Combine(mac.Repo, ".darg", "agents", id, "previews")), $"the preview from the Mac's own .darg: {picture}");
        Assert.Equal(Png, File.ReadAllBytes(picture));
        Assert.False(File.Exists(SessionCarry.ConversationFile(SessionCarry.Projects(mac.Env), mac.Repo, session)), "Claude on the Mac hasn't got the conversation yet");
        Assert.True(File.Exists(kept), "the conversation came over with .darg");
        var keptLength = new FileInfo(kept).Length;

        // the Mac carries it on: its conversation brought in under the Mac's key, and resumed in the Mac's repo
        using var macTurn = mac.HoldTurns(name: "mac-turn");
        onMac.Compose = "now finish the index";
        onMac.SendCommand.Execute(null);
        await mac.Until(() => ResumeOf(mac, session) is not null, "the Mac to resume the PC's session");
        var resume = ResumeOf(mac, session)!;
        Assert.True(SamePath((string?)resume["cwd"], mac.Repo), $"resumed in the Mac's repo, not {resume["cwd"]}");
        Assert.Equal(keptLength, (long?)resume["conversation"]); // Claude found the PC's conversation under the Mac's key
        Assert.DoesNotContain(mac.ClaudeCalls(), c => (string?)c["kind"] == "refused");
        Assert.Contains(onMac.Items, i => i is NoteItem { Text: var t } && t == $"Carried on from {Machines.Label(pcHere, macHere)}.");
        await mac.Until(() => onMac.State == AgentState.Working && Saved(macStore, id) is { TurnStarted: not null } r && r.Machine?.Id == macHere.Id,
            "the Mac's record to carry its own running mark");
        await mac.Until(() => mac.Prompts().Any(p => p.Contains("now finish the index")), "the message to reach the resumed session");

        // the sync brings that to the PC, which ends its session and lists the agent as running on the Mac
        Assert.True(onPc.Open, "the PC's session is still up, idle after its turn");
        Sync(macStore, pcStore);
        await Follow(pc);
        await pc.Until(() => !onPc.Open, "the PC to end its copy's session");
        var pcNow = pc.Agents.Find(id)!;
        Assert.NotSame(onPc, pcNow);
        Assert.True(pcNow.RunningElsewhere);
        Assert.StartsWith($"Running on {Machines.Label(macHere, pcHere)} since ", pcNow.RunningOn);
        Assert.Contains(pcNow.Items, i => i is NoteItem n && n.Text.StartsWith("Taken over on", StringComparison.Ordinal));
        pc.Project.Section = Section.Agents;
        pc.Agents.Selected = pcNow;
        await DargApp.Settle(300);
        pc.Shot("pc-sees-it-running-on-the-mac");

        // the Mac's turn ends: its own record, its conversation kept for the next machine, and the PC wrote nothing over it
        mac.Be();
        macTurn.Release();
        await mac.Until(() => onMac.State == AgentState.Idle, "the Mac's turn to end");
        var record = Saved(macStore, id)!;
        Assert.Equal(macHere.Id, record.Machine?.Id);
        Assert.Null(record.TurnStarted);
        Assert.Equal(session, record.SessionId);
        await mac.Until(() => File.ReadAllText(kept).Contains("now finish the index"), "the Mac's turn kept into its .darg");
        await DargApp.Settle(500);
        Assert.Equal(macHere.Id, Saved(pcStore, id)!.Machine?.Id);
        Assert.Equal("", pc.Crashes());
        Assert.Equal("", mac.Crashes());
    }

    [AvaloniaFact]
    public async Task Without_its_conversation_the_Mac_carries_the_PCs_agent_on_fresh_from_the_transcript()
    {
        using var refuse = new RefuseMissing();
        var (pc, mac) = PcAndMac("TwoMachines-fresh");
        using var _pc = pc;
        using var _mac = mac;
        var pcStore = AgentStore.Folder("proj", pc.Home, pc.UserHomeFolder);
        var macStore = AgentStore.Folder("proj", mac.Home, mac.UserHomeFolder);

        // a turn on the PC, run to its end and kept
        var onPc = await StartOnThePc(pc);
        var id = onPc.Id;
        await pc.Until(() => onPc.SessionId is not null && onPc.State == AgentState.Idle, "the PC's turn to end");
        var session = onPc.SessionId!;
        await pc.Until(() => Saved(pcStore, id) is { TurnStarted: null, SessionId: not null }
            && File.Exists(Path.Combine(AgentStore.AgentFolder(pcStore, id), "session", session + ".jsonl")), "the PC's record and conversation kept");

        // synced to the Mac without its conversation
        Sync(pcStore, macStore);
        Directory.Delete(Path.Combine(AgentStore.AgentFolder(macStore, id), "session"), true);
        await mac.Start();
        var onMac = mac.Agents.Find(id)!;
        Assert.True(onMac.CanCompose);

        onMac.Compose = "now finish the index";
        onMac.SendCommand.Execute(null);
        await mac.Until(() => onMac.SessionId is { } s && s != session && onMac.IsDone, "the Mac to carry it on in a new session and finish its turn");

        // Claude on the Mac was asked to resume, refused, and a fresh session started in the Mac's repo
        Assert.NotNull(ResumeOf(mac, session));
        Assert.Contains(mac.ClaudeCalls(), c => (string?)c["kind"] == "refused");
        var fresh = mac.ClaudeCalls().Last(c => (string?)c["kind"] == "start");
        Assert.DoesNotContain("--resume", fresh["args"]!.AsArray().Select(a => (string?)a));
        Assert.True(SamePath((string?)fresh["cwd"], mac.Repo), $"started in the Mac's repo, not {fresh["cwd"]}");

        // from the transcript, written into the agent's folder in the Mac's .darg
        var file = ResumeFallback.TranscriptFile(macStore, id);
        Assert.True(file.StartsWith(Path.GetFullPath(mac.Repo), StringComparison.OrdinalIgnoreCase), file);
        Assert.Contains("tidy the docs", File.ReadAllText(file));
        var opening = mac.Prompts().Last();
        Assert.Contains(file, opening);
        Assert.EndsWith("now finish the index", opening);
        Assert.Contains(onMac.Items, i => i is NoteItem n && n.Text.StartsWith("Couldn't resume: ", StringComparison.Ordinal));
        var record = Saved(macStore, id)!;
        Assert.Equal(onMac.SessionId, record.SessionId);
        Assert.Equal(Machines.This(mac.Env, mac.Home).Id, record.Machine?.Id);
        Assert.Equal("", pc.Crashes());
        Assert.Equal("", mac.Crashes());
    }
}
