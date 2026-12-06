using System.Text;
using Darg.Core;

namespace Darg.Core.Tests;

/// <summary>WOR-0343: an agent's conversation copy (<see cref="SessionCarry"/>'s <c>session/*.jsonl</c>) stays out of the
/// rounds Auto-sync runs on every change until it has been still for <see cref="SyncRound.ConversationQuiet"/>, so each turn
/// no longer sends a fresh whole copy to the remote; a round asked for (Sync now, closing) commits it at once, and the other
/// machine still resumes from it.</summary>
public sealed class ConversationSyncTests : SyncTestBase, IDisposable
{
    const string Sid = "5e1d-session";
    static readonly string Conversation = $"agents/a1/session/{Sid}.jsonl";

    readonly string _home = Path.Combine(Path.GetTempPath(), "darg-convsync-" + Guid.NewGuid().ToString("N"));

    void IDisposable.Dispose()
    {
        Dispose();
        try { Directory.Delete(_home, true); } catch (Exception e) when (e is IOException or UnauthorizedAccessException) { }
    }

    SyncResult HeldRound(TwoMachines.Side side) =>
        side.Round(r => r with { HoldConversations = SyncRound.ConversationQuiet });

    /// <summary>Claude's own conversation file on the PC, grown by a turn, then kept into the agent's folder as a turn's end does.</summary>
    void Turn(string projects, string cwd, int turn)
    {
        var file = SessionCarry.ConversationFile(projects, cwd, Sid);
        Directory.CreateDirectory(Path.GetDirectoryName(file)!);
        if (turn == 0) File.WriteAllText(file, Lines(1_000_000, 'a'));
        else File.AppendAllText(file, Lines(10_000, (char)('a' + turn)));
        // WOR-0324: the first turn copies it whole, later ones append what it grew by
        Assert.Equal(turn == 0 ? SessionCarry.Outcome.Copied : SessionCarry.Outcome.Appended,
            SessionCarry.Keep(projects, cwd, Sid, Pc.PathOf("agents/a1")));
    }

    static string Lines(int bytes, char c)
    {
        var line = "{\"type\":\"assistant\",\"text\":\"" + new string(c, 98) + "\"}\n"; // 128 bytes
        var sb = new StringBuilder(bytes + line.Length);
        while (sb.Length < bytes) sb.Append(line);
        return sb.ToString();
    }

    /// <summary>Every blob on the remote under an agent's <c>session/</c>, with its size.</summary>
    long ConversationBlobBytes()
    {
        var objects = TwoMachines.Git(_m.Remote, "rev-list", "--objects", "--all")
            .Split('\n', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries)
            .Select(l => l.Split(' ', 2)).Where(p => p.Length == 2 && SyncRound.IsConversation(p[1])).Select(p => p[0]).ToList();
        return objects.Sum(o => long.Parse(TwoMachines.Git(_m.Remote, "cat-file", "-s", o).Trim()));
    }

    void Age(TwoMachines.Side side, string path, TimeSpan by) =>
        File.SetLastWriteTimeUtc(side.PathOf(path), DateTime.UtcNow - by);

    [Fact]
    public void Three_turns_of_a_1_MB_conversation_send_one_copy_not_three()
    {
        // the probe in docs/agent-cost.md: before, each turn's round pushed a whole new blob (1.00, 1.01, 1.02 MB)
        var projects = Path.Combine(_home, "pc", ".claude", "projects");
        var cwd = Directory.CreateDirectory(Path.Combine(_home, "pc", "code")).FullName;
        Pc.Write("agents/a1/agent.json", "{\"id\":\"a1\"}");
        for (var turn = 0; turn < 3; turn++)
        {
            Turn(projects, cwd, turn);
            Pc.Write("agents/a1/agent.json", $"{{\"id\":\"a1\",\"turn\":{turn}}}"); // the record is saved every turn too
            var r = HeldRound(Pc);
            Assert.Equal(SyncKind.Synced, r.State.Kind);
            Assert.Contains("agent", r.Committed ?? "");
        }
        Assert.Equal(0, ConversationBlobBytes());
        Assert.Contains("\"turn\":2", _m.OnRemote("agents/a1/agent.json")); // the record went each turn

        // once it has been still for the quiet time, the next round (the timer's) commits it, once
        Age(Pc, Conversation, SyncRound.ConversationQuiet + TimeSpan.FromMinutes(1));
        var later = HeldRound(Pc);
        Assert.Equal(SyncKind.Synced, later.State.Kind);
        var sent = ConversationBlobBytes();
        Assert.Equal(new FileInfo(Pc.PathOf(Conversation)).Length, sent);
        Assert.True(sent < 1_100_000, $"{sent} bytes of conversation blobs on the remote");

        // and the Mac resumes from it
        Assert.Equal(SyncKind.Synced, Mac.Round().State.Kind);
        var macProjects = Path.Combine(_home, "mac", ".claude", "projects");
        var macCwd = Directory.CreateDirectory(Path.Combine(_home, "mac", "code")).FullName;
        Assert.Equal(SessionCarry.Outcome.Copied, SessionCarry.Bring(macProjects, macCwd, Sid, Mac.PathOf("agents/a1")));
        Assert.Equal(File.ReadAllText(SessionCarry.ConversationFile(projects, cwd, Sid)),
            File.ReadAllText(SessionCarry.ConversationFile(macProjects, macCwd, Sid)));
    }

    [Fact]
    public void A_round_asked_for_commits_a_fresh_conversation_at_once()
    {
        Pc.Write(Conversation, Lines(4_000, 'x'));
        Assert.Equal(SyncKind.Synced, HeldRound(Pc).State.Kind);
        Assert.Null(_m.OnRemote(Conversation));

        // Sync now, closing, the leaving check: no hold
        var r = Pc.Round();
        Assert.Equal(SyncKind.Synced, r.State.Kind);
        Assert.Equal(Lines(4_000, 'x'), _m.OnRemote(Conversation));
        Assert.Equal("Darg: 1 new agent", r.Committed);
    }

    [Fact]
    public void A_held_conversation_changed_again_stays_held_and_a_deleted_one_goes()
    {
        Pc.Write(Conversation, Lines(2_000, 'a'));
        Pc.Write("chats/c1/session/9.jsonl", Lines(2_000, 'b'));
        Assert.Equal(SyncKind.Synced, Pc.Round().State.Kind); // both on the remote

        Pc.Write(Conversation, Lines(3_000, 'a'));
        Pc.Write("chats/c1/session/9.jsonl", Lines(3_000, 'b'));
        var held = HeldRound(Pc);
        Assert.Null(held.Committed);
        Assert.Equal(Lines(2_000, 'a'), _m.OnRemote(Conversation));
        Assert.Equal(Lines(2_000, 'b'), _m.OnRemote("chats/c1/session/9.jsonl"));

        // its agent forgotten: the copy's deletion isn't held
        Pc.Delete(Conversation);
        var gone = HeldRound(Pc);
        Assert.Equal("Darg: 1 agent deleted", gone.Committed);
        Assert.Null(_m.OnRemote(Conversation));
        Assert.Equal(Lines(2_000, 'b'), _m.OnRemote("chats/c1/session/9.jsonl"));
    }

    [Fact]
    public void A_held_conversation_the_other_machine_changed_too_is_kept_both_ways_not_a_failed_merge()
    {
        // an agent taken over on the Mac: both machines wrote its conversation; the PC's is held when the Mac's arrives
        Pc.Write(Conversation, Lines(2_000, 'a'));
        Assert.Equal(SyncKind.Synced, Pc.Round().State.Kind);
        Assert.Equal(SyncKind.Synced, Mac.Round().State.Kind);
        Mac.Write(Conversation, Lines(2_000, 'a') + Lines(500, 'm'));
        Assert.Equal(SyncKind.Synced, Mac.Round().State.Kind);
        Pc.Write(Conversation, Lines(2_000, 'a') + Lines(500, 'p'));

        var r = HeldRound(Pc);

        Assert.NotEqual(SyncKind.CantPush, r.State.Kind);
        Assert.NotEqual(SyncKind.Offline, r.State.Kind);
        Assert.Contains(Lines(500, 'm'), Pc.Read(Conversation));
        Assert.Contains(Lines(500, 'p'), File.ReadAllText(Pc.PathOf(MineCopy.For(Conversation))));
    }

    [Fact]
    public void Only_session_jsonl_files_in_an_agent_or_chat_folder_are_conversations()
    {
        Assert.True(SyncRound.IsConversation("agents/a1/session/s.jsonl"));
        Assert.True(SyncRound.IsConversation(@"chats\c1\session\s.jsonl"));
        Assert.False(SyncRound.IsConversation("agents/a1/agent.json"));
        Assert.False(SyncRound.IsConversation("agents/a1/session/notes.md"));
        Assert.False(SyncRound.IsConversation("agents/a1/previews/session/s.jsonl"));
        Assert.False(SyncRound.IsConversation("tasks/Main/session/s.jsonl"));
        Assert.False(SyncRound.IsConversation("reports/session/a/s.jsonl"));
    }
}
