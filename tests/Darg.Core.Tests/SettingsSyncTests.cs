using Darg.Core;

namespace Darg.Core.Tests;

/// <summary>PER-0009: the settings repo's commit messages say what changed, by what it is, and go through the Auto-sync
/// engine's never-commit check (<see cref="SyncRound.Refuses"/>), which turns down any word Darg's messages aren't made of.</summary>
public sealed class SettingsSyncTests : SyncTestBase
{
    // a stand-in for a name that must never be committed: the real ones stay out of this repo too
    const string Name = "Alpha";

    [Fact]
    public void A_commit_message_holding_a_name_is_refused_by_the_engine_and_nothing_is_committed()
    {
        Pc.Write("flows/alpha-art.md", "# Alpha art\n");
        var before = Pc.Git("rev-parse", "HEAD").Trim();

        var r = Pc.Round(q => q with { Describe = _ => $"Darg settings: theme, {Name} art flow" });

        Assert.Equal(SyncKind.CantPush, r.State.Kind);
        Assert.Null(r.Committed);
        Assert.Contains("refused the commit", r.State.Reason);
        Assert.DoesNotContain(Name, r.State.Reason, StringComparison.OrdinalIgnoreCase); // the refusal never repeats it
        Assert.Equal(before, Pc.Git("rev-parse", "HEAD").Trim());
        Assert.False(r.Pushed);

        // the same change with a message Darg makes goes
        var ok = Pc.Round(q => q with { Describe = changes => SettingsSync.Message(Pc.Darg, changes) });
        Assert.Equal(SyncKind.Synced, ok.State.Kind);
        Assert.Equal("Darg settings: 1 flow", ok.Committed);
    }

    [Theory]
    [InlineData("Darg settings: theme, Alpha")]
    [InlineData("Darg settings: 2 flows, from-alpha.md")]
    [InlineData("Darg: 1 new card Beta")]
    [InlineData("Darg settings: theme; gamma")]
    [InlineData("Darg settings: C:/Users/someone/flows")]
    public void The_check_refuses_any_word_it_does_not_know(string message) =>
        Assert.NotNull(SyncRound.Refuses(message));

    [Theory]
    [InlineData("Darg: 2 new cards, 1 new note, 1 new report")]
    [InlineData("Darg: 3 mistake logs changed, 1 conflict copy deleted, 2 conflict copies changed")]
    [InlineData("Darg: merged the other machine's changes, 2 conflicts kept both sides")]
    [InlineData("Darg: nothing changed")]
    [InlineData("Darg settings: connected, 4 files")]
    [InlineData("Darg settings: theme, Optimise tokens, idle close, installed rebuild, model profiles, 2 flows, phone notifications, project list, last open, 1 chat, conflict record, 1 conflict copy, 3 files")]
    public void The_check_passes_every_message_Darg_makes(string message) =>
        Assert.Null(SyncRound.Refuses(message));

    [Fact]
    public void Every_dotdarg_message_passes_the_check()
    {
        var paths = new[]
        {
            TwoMachines.Side.Card("SYN-0001", "x"), "tasks/Main/board.json", "notes/n.md", "reports/r.md", "mistakes/mistake_log.md",
            "artifacts/a/page.html", "agents/a1/agent.json", "chats/c1/chat.json", "flows/f.md", "sync/conflicts.json", "x.mine.md", "other.txt",
        };
        foreach (var status in new[] { 'A', 'M', 'D' })
        {
            Assert.Null(SyncRound.Refuses(SyncRound.Message(paths.Select(p => (status, p)))));
            Assert.Null(SyncRound.Refuses(SyncRound.Message(paths.Concat(paths.Select(p => p.Replace("1", "2"))).Select(p => (status, p)))));
        }
    }

    [Fact]
    public void The_message_names_which_settings_changed_and_counts_the_rest_without_names()
    {
        var f = Pc.Darg;
        Pc.Write("settings.json", """{ "theme": "dark", "optimiseTokens": false, "idleCloseMinutes": 10 }""");
        Pc.Round();
        Pc.Write("settings.json", """{ "theme": "girlypop", "optimiseTokens": false, "idleCloseMinutes": 10 }""");
        Assert.Equal("Darg settings: theme", SettingsSync.Message(f, [('M', "settings.json")]));
        Pc.Round(); // read against the last commit, so the theme is the same from here

        Pc.Write("settings.json", """{ "theme": "girlypop", "optimiseTokens": true, "idleCloseMinutes": 0, "newThing": 1 }""");
        Assert.Equal("Darg settings: Optimise tokens, idle close, other settings",
            SettingsSync.Message(f, [('M', "settings.json")]));

        var message = SettingsSync.Message(f,
        [
            ('A', "flows/alpha-art.md"), ('M', "flows/beta sweep.md"), ('A', "flows/.starters"), ('M', "profiles.md"), ('M', "ntfy.json"),
            ('M', "projects.json"), ('M', "last-open.json"), ('A', "chats/abc/chat.json"), ('A', "chats/abc/previews/p.png"),
            ('M', "sync/conflicts.json"), ('A', "profiles.mine.md"), ('A', "gamma.txt"),
        ]);
        Assert.Equal("Darg settings: model profiles, 2 flows, phone notifications, project list, last open, 1 chat, conflict record, 1 conflict copy, 1 file", message);
        foreach (var word in new[] { "alpha", "beta", "gamma", "abc" }) Assert.DoesNotContain(word, message, StringComparison.OrdinalIgnoreCase);
        Assert.Null(SyncRound.Refuses(message));
        Assert.Equal("Darg settings: flow starters", SettingsSync.Message(f, [('M', "flows/.starters")]));
        Assert.Equal("Darg settings: theme, Optimise tokens, idle close, other settings", SettingsSync.Message(f, [('A', "settings.json")]));
        Assert.Equal("Darg settings: settings file", SettingsSync.Message(f, [('D', "settings.json")]));
    }
}
