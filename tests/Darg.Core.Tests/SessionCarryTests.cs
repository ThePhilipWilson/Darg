using Darg.Core;
using Xunit;

namespace Darg.Core.Tests;

/// <summary>AGE-0005: an agent's Claude conversation is kept in its .darg folder after a turn and copied back under this
/// machine's key before a resume, as the resume spike measured Claude Code doing it (docs/resume-spike-findings.md).</summary>
public class SessionCarryTests : IDisposable
{
    readonly string _dir = Path.Combine(Path.GetTempPath(), "darg-sessioncarry-" + Guid.NewGuid().ToString("N"));

    public void Dispose()
    {
        try { Directory.Delete(_dir, true); } catch (IOException) { }
    }

    string Folder(string name) => Directory.CreateDirectory(Path.Combine(_dir, name)).FullName;

    [Theory]
    [InlineData(@"D:\GitHub\ThePhilipWilson\Darg", "D--GitHub-ThePhilipWilson-Darg")]
    [InlineData(@"C:\Users\Philip\.claude", "C--Users-Philip--claude")]
    [InlineData(@"D:\x\resume-spike\b-other path", "D--x-resume-spike-b-other-path")]
    [InlineData("/Users/philip/Code/Darg", "-Users-philip-Code-Darg")]
    [InlineData(@"D:\x\café_1", "D--x-caf--1")]
    public void The_key_turns_every_character_but_ascii_letters_and_digits_into_a_dash(string path, string key) =>
        Assert.Equal(key, SessionCarry.KeyOf(path));

    [Fact]
    public void A_key_over_200_characters_is_cut_and_given_the_hash_claude_gave_it()
    {
        // the 220-character folder of the spike's run (RES-0002): Claude Code 2.1.326 filed it under this key
        var path = @"D:\GitHub\ThePhilipWilson\Darg\.claude\worktrees\age-0005\.shots\resume-spike\long-" + new string('x', 50) + @"\" + new string('y', 86);
        Assert.Equal(220, path.Length);
        var key = SessionCarry.KeyOf(path);
        Assert.Equal(207, key.Length);
        Assert.Equal(path.Replace('\\', '-').Replace(':', '-').Replace('.', '-').Replace('_', '-')[..200] + "-bl9e7p", key);
    }

    [Fact]
    public void A_session_kept_on_one_machine_is_brought_in_under_the_other_machines_key_before_resume()
    {
        // two machines: each its own home (its ~/.claude/projects) and its own path to the same project
        var pcProjects = Path.Combine(Folder("pc-home"), ".claude", "projects");
        var macProjects = Path.Combine(Folder("mac-home"), ".claude", "projects");
        var pcCwd = Folder(@"pc\GitHub\Darg");
        var macCwd = Folder("mac code/Darg");
        var agent = Path.Combine(Folder("darg"), "agents", "a1"); // the agent's folder in .darg, synced between them
        const string sid = "4f1c-session";

        // on the PC, Claude wrote the conversation under the PC folder's key; the turn ends
        var pcFile = SessionCarry.ConversationFile(pcProjects, pcCwd, sid);
        Assert.Equal(Path.Combine(pcProjects, SessionCarry.Key(pcCwd), sid + ".jsonl"), pcFile);
        Directory.CreateDirectory(Path.GetDirectoryName(pcFile)!);
        File.WriteAllText(pcFile, "{\"type\":\"user\"}\n{\"type\":\"assistant\"}\n");
        Assert.Equal(SessionCarry.Outcome.Copied, SessionCarry.Keep(pcProjects, pcCwd, sid, agent));
        var saved = Path.Combine(agent, "session", sid + ".jsonl");
        Assert.Equal(File.ReadAllText(pcFile), File.ReadAllText(saved));
        Assert.Equal(SessionCarry.Outcome.Nothing, SessionCarry.Keep(pcProjects, pcCwd, sid, agent)); // nothing new

        // on the Mac, before --resume: none under its key, so the saved one is copied in there
        var macFile = SessionCarry.ConversationFile(macProjects, macCwd, sid);
        Assert.NotEqual(Path.GetFileName(Path.GetDirectoryName(pcFile)), Path.GetFileName(Path.GetDirectoryName(macFile)));
        Assert.Equal(SessionCarry.Outcome.Copied, SessionCarry.Bring(macProjects, macCwd, sid, agent));
        Assert.Equal(File.ReadAllText(pcFile), File.ReadAllText(macFile));
        Assert.Empty(Directory.GetFiles(Path.GetDirectoryName(macFile)!, "*.copying"));

        // the Mac's turn grows its copy; kept, then the PC's own copy is shorter, so the PC brings the Mac's in
        File.AppendAllText(macFile, "{\"type\":\"user\",\"on\":\"mac\"}\n");
        Assert.Equal(SessionCarry.Outcome.Appended, SessionCarry.Keep(macProjects, macCwd, sid, agent)); // only the new line, WOR-0324
        Assert.Equal(SessionCarry.Outcome.Copied, SessionCarry.Bring(pcProjects, pcCwd, sid, agent));
        Assert.Contains("\"on\":\"mac\"", File.ReadAllText(pcFile));
    }

    [Fact]
    public void A_longer_local_copy_is_left_alone()
    {
        var projects = Path.Combine(Folder("home"), ".claude", "projects");
        var cwd = Folder("repo");
        var agent = Folder("agent");
        const string sid = "s-long";
        Directory.CreateDirectory(Path.Combine(agent, "session"));
        File.WriteAllText(Path.Combine(agent, "session", sid + ".jsonl"), "short\n");
        var local = SessionCarry.ConversationFile(projects, cwd, sid);
        Directory.CreateDirectory(Path.GetDirectoryName(local)!);
        File.WriteAllText(local, "a longer conversation\n");

        Assert.Equal(SessionCarry.Outcome.KeptLocal, SessionCarry.Bring(projects, cwd, sid, agent));
        Assert.Equal("a longer conversation\n", File.ReadAllText(local));

        File.WriteAllText(local, "short\n"); // as long: also stays
        Assert.Equal(SessionCarry.Outcome.KeptLocal, SessionCarry.Bring(projects, cwd, sid, agent));
    }

    [Fact]
    public void Nothing_saved_or_nothing_written_copies_nothing()
    {
        var projects = Path.Combine(Folder("home"), ".claude", "projects");
        var cwd = Folder("repo");
        var agent = Path.Combine(_dir, "agent");
        Assert.Equal(SessionCarry.Outcome.NoneSaved, SessionCarry.Bring(projects, cwd, "s-none", agent));
        Assert.Equal(SessionCarry.Outcome.Nothing, SessionCarry.Keep(projects, cwd, "s-none", agent));
        Assert.False(Directory.Exists(agent), "no folder made for nothing");
        Assert.False(Directory.Exists(projects));
    }

    [Fact]
    public void Keeping_a_new_session_drops_the_old_one_and_finds_a_conversation_under_another_key()
    {
        var projects = Path.Combine(Folder("home"), ".claude", "projects");
        var cwd = Folder("repo");
        var agent = Folder("agent");
        Directory.CreateDirectory(Path.Combine(agent, "session"));
        File.WriteAllText(Path.Combine(agent, "session", "s-old.jsonl"), "old\n");
        // Claude resolved the folder some other way than Darg spells it: found by its session id anyway
        var elsewhere = Path.Combine(projects, "C--somewhere-else", "s-new.jsonl");
        Directory.CreateDirectory(Path.GetDirectoryName(elsewhere)!);
        File.WriteAllText(elsewhere, "new\n");

        Assert.Equal(SessionCarry.Outcome.Copied, SessionCarry.Keep(projects, cwd, "s-new", agent));
        Assert.Equal(["s-new.jsonl"], Directory.GetFiles(Path.Combine(agent, "session")).Select(f => Path.GetFileName(f)!).ToArray());
    }

    /// <summary>Conversation lines <paramref name="from"/> on, <paramref name="count"/> of them, about 1 KB each.</summary>
    static string Lines(int from, int count, string tag) =>
        string.Concat(Enumerable.Range(from, count).Select(i => $"{{\"type\":\"assistant\",\"n\":{i},\"on\":\"{tag}\",\"text\":\"{new string('x', 1000)}\"}}\n"));

    [Fact]
    public void A_turn_that_adds_a_few_KB_to_a_4_MB_conversation_appends_only_those_and_the_other_machine_still_resumes_it_whole()
    {
        var pcProjects = Path.Combine(Folder("pc-home"), ".claude", "projects");
        var macProjects = Path.Combine(Folder("mac-home"), ".claude", "projects");
        var pcCwd = Folder("pc-repo");
        var macCwd = Folder("mac-repo");
        var agent = Folder("agent");
        const string sid = "s-big";
        var file = SessionCarry.ConversationFile(pcProjects, pcCwd, sid);
        Directory.CreateDirectory(Path.GetDirectoryName(file)!);
        File.WriteAllText(file, Lines(0, 4000, "pc")); // ~4 MB
        Assert.True(new FileInfo(file).Length > 4_000_000);
        Assert.Equal(SessionCarry.Outcome.Copied, SessionCarry.Keep(pcProjects, pcCwd, sid, agent)); // first: whole
        var saved = Path.Combine(agent, "session", sid + ".jsonl");

        for (var turn = 0; turn < 3; turn++)
        {
            File.AppendAllText(file, Lines(4000 + turn * 3, 3, "pc")); // a turn: ~3 KB
            var before = new FileInfo(saved).Length;
            // a reader holding the kept copy without delete sharing: a whole copy's rename over it would fail on
            // Windows, so this passing shows the copy was added to in place, not written again
            using (new FileStream(saved, FileMode.Open, FileAccess.Read, FileShare.ReadWrite))
                Assert.Equal(SessionCarry.Outcome.Appended, SessionCarry.Keep(pcProjects, pcCwd, sid, agent));
            Assert.InRange(new FileInfo(saved).Length - before, 3000, 3200);
            Assert.Equal(File.ReadAllBytes(file), File.ReadAllBytes(saved));
        }
        Assert.Equal(SessionCarry.Outcome.Nothing, SessionCarry.Keep(pcProjects, pcCwd, sid, agent));
        Assert.Empty(Directory.GetFiles(Path.Combine(agent, "session"), "*.copying"));

        // the other machine's resume reads the whole conversation, every appended turn in it
        Assert.Equal(SessionCarry.Outcome.Copied, SessionCarry.Bring(macProjects, macCwd, sid, agent));
        Assert.Equal(File.ReadAllBytes(file), File.ReadAllBytes(SessionCarry.ConversationFile(macProjects, macCwd, sid)));
    }

    [Fact]
    public void A_conversation_that_shrank_or_changed_before_the_kept_part_ends_is_copied_whole()
    {
        var projects = Path.Combine(Folder("home"), ".claude", "projects");
        var cwd = Folder("repo");
        var agent = Folder("agent");
        const string sid = "s-changed";
        var file = SessionCarry.ConversationFile(projects, cwd, sid);
        Directory.CreateDirectory(Path.GetDirectoryName(file)!);
        File.WriteAllText(file, Lines(0, 300, "a"));
        SessionCarry.Keep(projects, cwd, sid, agent);
        var saved = Path.Combine(agent, "session", sid + ".jsonl");

        // longer, but a line well inside what was kept changed: copied whole
        File.WriteAllText(file, Lines(0, 100, "a") + Lines(100, 1, "b") + Lines(101, 210, "a"));
        Assert.Equal(SessionCarry.Outcome.Copied, SessionCarry.Keep(projects, cwd, sid, agent));
        Assert.Equal(File.ReadAllBytes(file), File.ReadAllBytes(saved));

        // only the last kept byte but one differs: still caught
        var bytes = File.ReadAllBytes(file);
        bytes[^2] = (byte)'y';
        File.WriteAllBytes(file, [.. bytes, .. System.Text.Encoding.UTF8.GetBytes(Lines(400, 2, "a"))]);
        Assert.Equal(SessionCarry.Outcome.Copied, SessionCarry.Keep(projects, cwd, sid, agent));
        Assert.Equal(File.ReadAllBytes(file), File.ReadAllBytes(saved));

        // shorter (written afresh): copied whole
        File.WriteAllText(file, Lines(0, 5, "c"));
        Assert.Equal(SessionCarry.Outcome.Copied, SessionCarry.Keep(projects, cwd, sid, agent));
        Assert.Equal(File.ReadAllBytes(file), File.ReadAllBytes(saved));

        // and from there it grows: appended again
        File.AppendAllText(file, Lines(5, 1, "c"));
        Assert.Equal(SessionCarry.Outcome.Appended, SessionCarry.Keep(projects, cwd, sid, agent));
        Assert.Equal(File.ReadAllBytes(file), File.ReadAllBytes(saved));
    }

    [Fact]
    public async Task Keeping_later_skips_a_forgotten_agent_and_bringing_waits_for_it()
    {
        var projects = Path.Combine(Folder("home"), ".claude", "projects");
        var cwd = Folder("repo");
        var file = SessionCarry.ConversationFile(projects, cwd, "s-bg");
        Directory.CreateDirectory(Path.GetDirectoryName(file)!);
        File.WriteAllText(file, "turn one\n");

        var gone = Path.Combine(_dir, "gone-agent");
        Assert.Equal(SessionCarry.Outcome.Nothing, await SessionCarry.KeepLater(projects, cwd, "s-bg", gone, () => false));
        Assert.False(Directory.Exists(gone), "a forgotten agent's folder isn't made again");

        // forgotten while its copy was made: the folder the copy made goes again
        var forgetting = Path.Combine(_dir, "forgetting");
        var asked = 0;
        await SessionCarry.KeepLater(projects, cwd, "s-bg", forgetting, () => ++asked == 1);
        Assert.False(Directory.Exists(forgetting));

        var agent = Folder("agent");
        var kept = SessionCarry.KeepLater(projects, cwd, "s-bg", agent, () => true);
        var brought = SessionCarry.BringLater(Path.Combine(Folder("other-home"), "projects"), Folder("other-repo"), "s-bg", agent);
        Assert.Equal(SessionCarry.Outcome.Copied, await kept);
        Assert.Equal(SessionCarry.Outcome.Copied, await brought); // in order: it found what the keep wrote
    }

    [Fact]
    public void The_real_path_is_what_claude_keys_a_junction_and_a_folder_in_the_wrong_case_by()
    {
        var real = SessionCarry.RealPath(Folder("Real-Folder")); // the temp folder may be a short (8.3) name
        Assert.EndsWith(Path.DirectorySeparatorChar + "Real-Folder", real);
        Assert.Equal(real, SessionCarry.RealPath(real + Path.DirectorySeparatorChar));
        if (!OperatingSystem.IsWindows()) return;
        Assert.Equal(real, SessionCarry.RealPath(real.ToUpperInvariant()));
        Assert.Equal(real, SessionCarry.RealPath(char.ToLowerInvariant(real[0]) + real[1..]));
        var link = Path.Combine(_dir, "link-folder");
        var mk = System.Diagnostics.Process.Start(new System.Diagnostics.ProcessStartInfo("cmd", $"/c mklink /J \"{link}\" \"{real}\"")
            { UseShellExecute = false, CreateNoWindow = true, RedirectStandardOutput = true })!;
        mk.WaitForExit();
        Assert.Equal(real, SessionCarry.RealPath(link));
        Assert.Equal(SessionCarry.Key(real), SessionCarry.Key(link));
        Directory.Delete(link); // the junction, not its target
    }
}
