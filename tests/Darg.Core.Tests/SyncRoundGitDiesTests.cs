using Darg.Core;

namespace Darg.Core.Tests;

/// <summary>WOR-0338: on a machine short of memory a git process can die before it runs (Windows' 0xC0000142, its DLLs
/// failing to load) and say nothing. A round read that as an answer: its commit failed with a blank reason ("can't push:
/// couldn't commit:"), and the mass-delete guard took a dead <c>git diff</c> for "nothing deleted". Here git is a <see cref="FaultyGit"/>: it
/// dies on cue and runs the real git otherwise.</summary>
public sealed class SyncRoundGitDiesTests : IDisposable
{
    readonly TwoMachines _m = new();
    readonly FaultyGit _git = new();

    TwoMachines.Side Pc => _m.Pc;

    public void Dispose()
    {
        _m.Dispose();
    }

    [Fact]
    public void A_git_add_that_dies_once_is_run_again_and_the_round_goes()
    {
        Pc.Write(TwoMachines.Side.Card("SYN-0001", "Made here"), "a card");
        _git.Die("add", 1);

        SyncResult r;
        r = Pc.Round(with: q => q with { Git = _git });

        Assert.Equal(SyncKind.Synced, r.State.Kind);
        Assert.True(r.Pushed, r.State.Text);
        Assert.Equal(2, _git.Calls("add"));
        Assert.NotNull(_m.OnRemote(TwoMachines.Side.Card("SYN-0001", "Made here")));
    }

    /// <summary>WOR-0446: a commit spike outlasts one second, so a step is run again after each of the start-failure pauses.</summary>
    [Fact]
    public void A_git_add_that_dies_three_times_is_still_run_again_and_the_round_goes()
    {
        Pc.Write(TwoMachines.Side.Card("SYN-0001", "Made here"), "a card");
        _git.Die("add", 3);

        SyncResult r;
        r = Pc.Round(with: q => q with { Git = _git });

        Assert.True(r.Pushed, r.State.Text);
        Assert.Equal(4, _git.Calls("add"));
    }

    [Fact]
    public void A_git_commit_that_keeps_dying_says_which_step_and_its_exit_code()
    {
        Pc.Write(TwoMachines.Side.Card("SYN-0001", "Made here"), "a card");
        _git.Die("commit", 5);

        SyncResult r;
        r = Pc.Round(with: q => q with { Git = _git });

        Assert.Equal(SyncKind.CantPush, r.State.Kind);
        Assert.Contains("couldn't commit: git commit exited 0xC0000142", r.State.Text);
        Assert.Contains("DLLs failed to load", r.State.Text);
        Assert.Null(_m.OnRemote(TwoMachines.Side.Card("SYN-0001", "Made here")));
    }

    /// <summary>WOR-0449: a fetch or push whose git died at its start read as the end of the round (CantPush with a blank
    /// reason, or Offline once a hung start was ended at its time limit); it is now run again after a pause.</summary>
    [Theory]
    [InlineData("fetch")]
    [InlineData("push")]
    public void A_fetch_or_push_that_dies_once_is_run_again_and_the_round_goes(string command)
    {
        Pc.Write(TwoMachines.Side.Card("SYN-0001", "Made here"), "a card");
        Assert.Equal(SyncKind.Synced, Pc.Round().State.Kind); // the remote has the branch, so the next round fetches
        Pc.Write(TwoMachines.Side.Card("SYN-0002", "And this"), "a card");
        _git.Die(command, 1);

        SyncResult r;
        r = Pc.Round(with: q => q with { Git = _git });

        Assert.Equal(SyncKind.Synced, r.State.Kind);
        Assert.True(r.Pushed, r.State.Text);
        Assert.NotNull(_m.OnRemote(TwoMachines.Side.Card("SYN-0002", "And this")));
    }

    [Fact]
    public void A_mass_delete_is_never_committed_when_the_guards_git_diff_dies()
    {
        var cards = Enumerable.Range(1, 12).Select(i => TwoMachines.Side.Card($"SYN-{i:0000}", $"Card {i}")).ToList();
        foreach (var c in cards) Pc.Write(c, "a card");
        Assert.Equal(SyncKind.Synced, Pc.Round().State.Kind);
        var head = Pc.Git("rev-parse", "HEAD").Trim();
        foreach (var c in cards) Pc.Delete(c);
        _git.Die("diff", 5, "--find-renames", "HEAD"); // the guard's read of what the stage deletes

        SyncResult r;
        r = Pc.Round(with: q => q with { Git = _git });

        Assert.Equal(SyncKind.CantPush, r.State.Kind);
        Assert.Contains("couldn't read what the stage deletes", r.State.Text);
        Assert.Equal(head, Pc.Git("rev-parse", "HEAD").Trim()); // nothing committed
        Assert.All(cards, c => Assert.NotNull(_m.OnRemote(c)));
    }

    [Theory]
    [InlineData(1, "1")]
    [InlineData(128, "128")]
    [InlineData(-1073741502, "0xC0000142 (Windows couldn't start it")]
    [InlineData(-1073741801, "0xC0000017 (out of memory)")]
    public void Exit_codes_read_as_people_look_them_up(int code, string starts) => Assert.StartsWith(starts, SyncRound.ExitText(code));
}
