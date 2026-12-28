#pragma warning disable RS0030, SEAM001 // contract test of SessionCarry's copies on the real disk (shared reads, junctions, the other machine's key), which is the thing under test
using Darg.Core;
using Darg.Core.Platform.Adapters;
using Xunit;

namespace Darg.Core.Tests;

public class SessionCarryDiskContractTests : IDisposable
{
    readonly string _dir = Path.Combine(Path.GetTempPath(), "darg-sessioncarry-" + Guid.NewGuid().ToString("N"));

    public void Dispose()
    {
        try { Directory.Delete(_dir, true); } catch (IOException) { }
    }

    string Folder(string name) => Directory.CreateDirectory(Path.Combine(_dir, name)).FullName;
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
