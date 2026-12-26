using Darg.Core;
using Xunit;

namespace Darg.Core.Tests;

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
        var path = @"D:\GitHub\ThePhilipWilson\Darg\.claude\worktrees\age-0005\.shots\resume-spike\long-" + new string('x', 50) + @"\" + new string('y', 86);
        Assert.Equal(220, path.Length);
        var key = SessionCarry.KeyOf(path);
        Assert.Equal(207, key.Length);
        Assert.Equal(path.Replace('\\', '-').Replace(':', '-').Replace('.', '-').Replace('_', '-')[..200] + "-bl9e7p", key);
    }

    [Fact]
    public void A_conversation_is_kept_appended_and_brought_in_with_no_disk()
    {
        var files = new MemoryFileStore();
        const string projects = @"C:\home\.claude\projects";
        const string agent = @"C:\darg\agents\a1";
        var file = SessionCarry.ConversationFile(projects, @"C:\repo", "s1");
        files.WriteAllText(file, "one\n");
        Assert.Equal(SessionCarry.Outcome.Copied, SessionCarry.Keep(files, projects, @"C:\repo", "s1", agent));
        Assert.Equal(SessionCarry.Outcome.Nothing, SessionCarry.Keep(files, projects, @"C:\repo", "s1", agent));
        files.AppendAllText(file, "two\n");
        Assert.Equal(SessionCarry.Outcome.Appended, SessionCarry.Keep(files, projects, @"C:\repo", "s1", agent));
        Assert.Equal("one\ntwo\n", files.Text(Path.Combine(SessionCarry.SessionFolder(agent), "s1.jsonl")));
        Assert.Equal(SessionCarry.Outcome.KeptLocal, SessionCarry.Bring(files, projects, @"C:\repo", "s1", agent));
        Assert.Equal(SessionCarry.Outcome.Copied, SessionCarry.Bring(files, projects, @"C:\other", "s1", agent));
        Assert.Equal("one\ntwo\n", files.Text(SessionCarry.ConversationFile(projects, @"C:\other", "s1")));
    }
    [Fact]
    public void A_session_kept_on_one_machine_is_brought_in_under_the_other_machines_key_before_resume()
    {
        var pcProjects = Path.Combine(Folder("pc-home"), ".claude", "projects");
        var macProjects = Path.Combine(Folder("mac-home"), ".claude", "projects");
        var pcCwd = Folder(@"pc\GitHub\Darg");
        var macCwd = Folder("mac code/Darg");
        var agent = Path.Combine(Folder("darg"), "agents", "a1");
        const string sid = "4f1c-session";

        var pcFile = SessionCarry.ConversationFile(pcProjects, pcCwd, sid);
        Assert.Equal(Path.Combine(pcProjects, SessionCarry.Key(pcCwd), sid + ".jsonl"), pcFile);
        Directory.CreateDirectory(Path.GetDirectoryName(pcFile)!);
        File.WriteAllText(pcFile, "{\"type\":\"user\"}\n{\"type\":\"assistant\"}\n");
        Assert.Equal(SessionCarry.Outcome.Copied, SessionCarry.Keep(DiskFileStore.Instance, pcProjects, pcCwd, sid, agent));
        var saved = Path.Combine(agent, "session", sid + ".jsonl");
        Assert.Equal(File.ReadAllText(pcFile), File.ReadAllText(saved));
        Assert.Equal(SessionCarry.Outcome.Nothing, SessionCarry.Keep(DiskFileStore.Instance, pcProjects, pcCwd, sid, agent));

        var macFile = SessionCarry.ConversationFile(macProjects, macCwd, sid);
        Assert.NotEqual(Path.GetFileName(Path.GetDirectoryName(pcFile)), Path.GetFileName(Path.GetDirectoryName(macFile)));
        Assert.Equal(SessionCarry.Outcome.Copied, SessionCarry.Bring(DiskFileStore.Instance, macProjects, macCwd, sid, agent));
        Assert.Equal(File.ReadAllText(pcFile), File.ReadAllText(macFile));
        Assert.Empty(Directory.GetFiles(Path.GetDirectoryName(macFile)!, "*.copying"));

        File.AppendAllText(macFile, "{\"type\":\"user\",\"on\":\"mac\"}\n");
        Assert.Equal(SessionCarry.Outcome.Appended, SessionCarry.Keep(DiskFileStore.Instance, macProjects, macCwd, sid, agent));
        Assert.Equal(SessionCarry.Outcome.Copied, SessionCarry.Bring(DiskFileStore.Instance, pcProjects, pcCwd, sid, agent));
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

        Assert.Equal(SessionCarry.Outcome.KeptLocal, SessionCarry.Bring(DiskFileStore.Instance, projects, cwd, sid, agent));
        Assert.Equal("a longer conversation\n", File.ReadAllText(local));

        File.WriteAllText(local, "short\n");
        Assert.Equal(SessionCarry.Outcome.KeptLocal, SessionCarry.Bring(DiskFileStore.Instance, projects, cwd, sid, agent));
    }

    [Fact]
    public void Nothing_saved_or_nothing_written_copies_nothing()
    {
        var projects = Path.Combine(Folder("home"), ".claude", "projects");
        var cwd = Folder("repo");
        var agent = Path.Combine(_dir, "agent");
        Assert.Equal(SessionCarry.Outcome.NoneSaved, SessionCarry.Bring(DiskFileStore.Instance, projects, cwd, "s-none", agent));
        Assert.Equal(SessionCarry.Outcome.Nothing, SessionCarry.Keep(DiskFileStore.Instance, projects, cwd, "s-none", agent));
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
        var elsewhere = Path.Combine(projects, "C--somewhere-else", "s-new.jsonl");
        Directory.CreateDirectory(Path.GetDirectoryName(elsewhere)!);
        File.WriteAllText(elsewhere, "new\n");

        Assert.Equal(SessionCarry.Outcome.Copied, SessionCarry.Keep(DiskFileStore.Instance, projects, cwd, "s-new", agent));
        Assert.Equal(["s-new.jsonl"], Directory.GetFiles(Path.Combine(agent, "session")).Select(f => Path.GetFileName(f)!).ToArray());
    }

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
        File.WriteAllText(file, Lines(0, 4000, "pc"));
        Assert.True(new FileInfo(file).Length > 4_000_000);
        Assert.Equal(SessionCarry.Outcome.Copied, SessionCarry.Keep(DiskFileStore.Instance, pcProjects, pcCwd, sid, agent));
        var saved = Path.Combine(agent, "session", sid + ".jsonl");

        for (var turn = 0; turn < 3; turn++)
        {
            File.AppendAllText(file, Lines(4000 + turn * 3, 3, "pc"));
            var before = new FileInfo(saved).Length;
            using (new FileStream(saved, FileMode.Open, FileAccess.Read, FileShare.ReadWrite))
                Assert.Equal(SessionCarry.Outcome.Appended, SessionCarry.Keep(DiskFileStore.Instance, pcProjects, pcCwd, sid, agent));
            Assert.InRange(new FileInfo(saved).Length - before, 3000, 3200);
            Assert.Equal(File.ReadAllBytes(file), File.ReadAllBytes(saved));
        }
        Assert.Equal(SessionCarry.Outcome.Nothing, SessionCarry.Keep(DiskFileStore.Instance, pcProjects, pcCwd, sid, agent));
        Assert.Empty(Directory.GetFiles(Path.Combine(agent, "session"), "*.copying"));

        Assert.Equal(SessionCarry.Outcome.Copied, SessionCarry.Bring(DiskFileStore.Instance, macProjects, macCwd, sid, agent));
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
        SessionCarry.Keep(DiskFileStore.Instance, projects, cwd, sid, agent);
        var saved = Path.Combine(agent, "session", sid + ".jsonl");

        File.WriteAllText(file, Lines(0, 100, "a") + Lines(100, 1, "b") + Lines(101, 210, "a"));
        Assert.Equal(SessionCarry.Outcome.Copied, SessionCarry.Keep(DiskFileStore.Instance, projects, cwd, sid, agent));
        Assert.Equal(File.ReadAllBytes(file), File.ReadAllBytes(saved));

        var bytes = File.ReadAllBytes(file);
        bytes[^2] = (byte)'y';
        File.WriteAllBytes(file, [.. bytes, .. System.Text.Encoding.UTF8.GetBytes(Lines(400, 2, "a"))]);
        Assert.Equal(SessionCarry.Outcome.Copied, SessionCarry.Keep(DiskFileStore.Instance, projects, cwd, sid, agent));
        Assert.Equal(File.ReadAllBytes(file), File.ReadAllBytes(saved));

        File.WriteAllText(file, Lines(0, 5, "c"));
        Assert.Equal(SessionCarry.Outcome.Copied, SessionCarry.Keep(DiskFileStore.Instance, projects, cwd, sid, agent));
        Assert.Equal(File.ReadAllBytes(file), File.ReadAllBytes(saved));

        File.AppendAllText(file, Lines(5, 1, "c"));
        Assert.Equal(SessionCarry.Outcome.Appended, SessionCarry.Keep(DiskFileStore.Instance, projects, cwd, sid, agent));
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
        Assert.Equal(SessionCarry.Outcome.Nothing, await SessionCarry.KeepLater(DiskFileStore.Instance, projects, cwd, "s-bg", gone, () => false));
        Assert.False(Directory.Exists(gone), "a forgotten agent's folder isn't made again");

        var forgetting = Path.Combine(_dir, "forgetting");
        var asked = 0;
        await SessionCarry.KeepLater(DiskFileStore.Instance, projects, cwd, "s-bg", forgetting, () => ++asked == 1);
        Assert.False(Directory.Exists(forgetting));

        var agent = Folder("agent");
        var kept = SessionCarry.KeepLater(DiskFileStore.Instance, projects, cwd, "s-bg", agent, () => true);
        var brought = SessionCarry.BringLater(DiskFileStore.Instance, Path.Combine(Folder("other-home"), "projects"), Folder("other-repo"), "s-bg", agent);
        Assert.Equal(SessionCarry.Outcome.Copied, await kept);
        Assert.Equal(SessionCarry.Outcome.Copied, await brought);
    }

    [Fact]
    public void The_real_path_is_what_claude_keys_a_junction_and_a_folder_in_the_wrong_case_by()
    {
        var real = SessionCarry.RealPath(Folder("Real-Folder"));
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
        Directory.Delete(link);
    }
}
