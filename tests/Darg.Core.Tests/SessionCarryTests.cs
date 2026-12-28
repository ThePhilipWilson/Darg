using Darg.Core;
using Xunit;

namespace Darg.Core.Tests;

public class SessionCarryTests
{
    readonly MemoryFileStore _fs = new();
    readonly string _dir = Path.GetFullPath("/mem/sessioncarry");

    string Folder(string name)
    {
        var path = Path.Combine(_dir, name);
        _fs.CreateDirectory(path);
        return path;
    }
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
    public void A_longer_local_copy_is_left_alone()
    {
        var projects = Path.Combine(Folder("home"), ".claude", "projects");
        var cwd = Folder("repo");
        var agent = Folder("agent");
        const string sid = "s-long";
        _fs.CreateDirectory(Path.Combine(agent, "session"));
        _fs.WriteAllText(Path.Combine(agent, "session", sid + ".jsonl"), "short\n");
        var local = SessionCarry.ConversationFile(projects, cwd, sid);
        _fs.CreateDirectory(Path.GetDirectoryName(local)!);
        _fs.WriteAllText(local, "a longer conversation\n");

        Assert.Equal(SessionCarry.Outcome.KeptLocal, SessionCarry.Bring(_fs, projects, cwd, sid, agent));
        Assert.Equal("a longer conversation\n", _fs.ReadAllText(local));

        _fs.WriteAllText(local, "short\n");
        Assert.Equal(SessionCarry.Outcome.KeptLocal, SessionCarry.Bring(_fs, projects, cwd, sid, agent));
    }

    [Fact]
    public void Nothing_saved_or_nothing_written_copies_nothing()
    {
        var projects = Path.Combine(Folder("home"), ".claude", "projects");
        var cwd = Folder("repo");
        var agent = Path.Combine(_dir, "agent");
        Assert.Equal(SessionCarry.Outcome.NoneSaved, SessionCarry.Bring(_fs, projects, cwd, "s-none", agent));
        Assert.Equal(SessionCarry.Outcome.Nothing, SessionCarry.Keep(_fs, projects, cwd, "s-none", agent));
        Assert.False(_fs.DirectoryExists(agent), "no folder made for nothing");
        Assert.False(_fs.DirectoryExists(projects));
    }

    [Fact]
    public void Keeping_a_new_session_drops_the_old_one_and_finds_a_conversation_under_another_key()
    {
        var projects = Path.Combine(Folder("home"), ".claude", "projects");
        var cwd = Folder("repo");
        var agent = Folder("agent");
        _fs.CreateDirectory(Path.Combine(agent, "session"));
        _fs.WriteAllText(Path.Combine(agent, "session", "s-old.jsonl"), "old\n");
        var elsewhere = Path.Combine(projects, "C--somewhere-else", "s-new.jsonl");
        _fs.CreateDirectory(Path.GetDirectoryName(elsewhere)!);
        _fs.WriteAllText(elsewhere, "new\n");

        Assert.Equal(SessionCarry.Outcome.Copied, SessionCarry.Keep(_fs, projects, cwd, "s-new", agent));
        Assert.Equal(["s-new.jsonl"], _fs.Files(Path.Combine(agent, "session")).Select(f => Path.GetFileName(f)!).ToArray());
    }

    static string Lines(int from, int count, string tag) =>
        string.Concat(Enumerable.Range(from, count).Select(i => $"{{\"type\":\"assistant\",\"n\":{i},\"on\":\"{tag}\",\"text\":\"{new string('x', 1000)}\"}}\n"));

    [Fact]
    public void A_conversation_that_shrank_or_changed_before_the_kept_part_ends_is_copied_whole()
    {
        var projects = Path.Combine(Folder("home"), ".claude", "projects");
        var cwd = Folder("repo");
        var agent = Folder("agent");
        const string sid = "s-changed";
        var file = SessionCarry.ConversationFile(projects, cwd, sid);
        _fs.CreateDirectory(Path.GetDirectoryName(file)!);
        _fs.WriteAllText(file, Lines(0, 300, "a"));
        SessionCarry.Keep(_fs, projects, cwd, sid, agent);
        var saved = Path.Combine(agent, "session", sid + ".jsonl");

        _fs.WriteAllText(file, Lines(0, 100, "a") + Lines(100, 1, "b") + Lines(101, 210, "a"));
        Assert.Equal(SessionCarry.Outcome.Copied, SessionCarry.Keep(_fs, projects, cwd, sid, agent));
        Assert.Equal(_fs.ReadAllBytes(file), _fs.ReadAllBytes(saved));

        var bytes = _fs.ReadAllBytes(file);
        bytes[^2] = (byte)'y';
        _fs.WriteAllBytes(file, [.. bytes, .. System.Text.Encoding.UTF8.GetBytes(Lines(400, 2, "a"))]);
        Assert.Equal(SessionCarry.Outcome.Copied, SessionCarry.Keep(_fs, projects, cwd, sid, agent));
        Assert.Equal(_fs.ReadAllBytes(file), _fs.ReadAllBytes(saved));

        _fs.WriteAllText(file, Lines(0, 5, "c"));
        Assert.Equal(SessionCarry.Outcome.Copied, SessionCarry.Keep(_fs, projects, cwd, sid, agent));
        Assert.Equal(_fs.ReadAllBytes(file), _fs.ReadAllBytes(saved));

        _fs.AppendAllText(file, Lines(5, 1, "c"));
        Assert.Equal(SessionCarry.Outcome.Appended, SessionCarry.Keep(_fs, projects, cwd, sid, agent));
        Assert.Equal(_fs.ReadAllBytes(file), _fs.ReadAllBytes(saved));
    }

    [Fact]
    public async Task Keeping_later_skips_a_forgotten_agent_and_bringing_waits_for_it()
    {
        var projects = Path.Combine(Folder("home"), ".claude", "projects");
        var cwd = Folder("repo");
        var file = SessionCarry.ConversationFile(projects, cwd, "s-bg");
        _fs.CreateDirectory(Path.GetDirectoryName(file)!);
        _fs.WriteAllText(file, "turn one\n");

        var gone = Path.Combine(_dir, "gone-agent");
        Assert.Equal(SessionCarry.Outcome.Nothing, await SessionCarry.KeepLater(_fs, projects, cwd, "s-bg", gone, () => false));
        Assert.False(_fs.DirectoryExists(gone), "a forgotten agent's folder isn't made again");

        var forgetting = Path.Combine(_dir, "forgetting");
        var asked = 0;
        await SessionCarry.KeepLater(_fs, projects, cwd, "s-bg", forgetting, () => ++asked == 1);
        Assert.False(_fs.DirectoryExists(forgetting));

        var agent = Folder("agent");
        var kept = SessionCarry.KeepLater(_fs, projects, cwd, "s-bg", agent, () => true);
        var brought = SessionCarry.BringLater(_fs, Path.Combine(Folder("other-home"), "projects"), Folder("other-repo"), "s-bg", agent);
        Assert.Equal(SessionCarry.Outcome.Copied, await kept);
        Assert.Equal(SessionCarry.Outcome.Copied, await brought);
    }
}
