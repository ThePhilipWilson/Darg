using System.Text.Json;
using Darg.Core;

namespace Darg.Core.Tests;

/// <summary>WOR-0338: on a machine short of memory a git process can die before it runs (Windows' 0xC0000142, its DLLs
/// failing to load) and say nothing. A round read that as an answer: its commit failed with a blank reason ("can't push:
/// couldn't commit:"), and the mass-delete guard took a dead <c>git diff</c> for "nothing deleted". Here git is a fake that
/// dies on cue (rules in <c>die.json</c> beside it) and runs the real git otherwise.</summary>
public sealed class SyncRoundGitDiesTests : IDisposable
{
    readonly TwoMachines _m = new();
    readonly string _dir = Directory.CreateTempSubdirectory("darg-gitdies-").FullName;
    readonly string _git;

    TwoMachines.Side Pc => _m.Pc;

    public SyncRoundGitDiesTests() => _git = MakeGit(_dir);

    public void Dispose()
    {
        _m.Dispose();
        try { Directory.Delete(_dir, recursive: true); } catch (Exception e) when (e is IOException or UnauthorizedAccessException) { }
    }

    /// <summary>The fake dies <paramref name="times"/> times on <paramref name="command"/> when every one of
    /// <paramref name="with"/> is among its arguments.</summary>
    void Die(string command, int times, params string[] with) =>
        File.WriteAllText(Path.Combine(_dir, "die.json"), JsonSerializer.Serialize(new[] { new { cmd = command, times, with } }));

    List<string> Calls(string command) =>
        File.Exists(Path.Combine(_dir, "calls.log")) ? File.ReadAllLines(Path.Combine(_dir, "calls.log")).Where(l => l == command).ToList() : [];

    [Fact]
    public void A_git_add_that_dies_once_is_run_again_and_the_round_goes()
    {
        Pc.Write(TwoMachines.Side.Card("SYN-0001", "Made here"), "a card");
        Die("add", 1);

        SyncResult r;
        using (SyncRound.UseGit(_git)) r = Pc.Round();

        Assert.Equal(SyncKind.Synced, r.State.Kind);
        Assert.True(r.Pushed, r.State.Text);
        Assert.Equal(2, Calls("add").Count);
        Assert.NotNull(_m.OnRemote(TwoMachines.Side.Card("SYN-0001", "Made here")));
    }

    /// <summary>WOR-0446: a commit spike outlasts one second, so a step is run again after each of the start-failure pauses.</summary>
    [Fact]
    public void A_git_add_that_dies_three_times_is_still_run_again_and_the_round_goes()
    {
        Pc.Write(TwoMachines.Side.Card("SYN-0001", "Made here"), "a card");
        Die("add", 3);

        SyncResult r;
        using (SyncRound.UseGit(_git)) r = Pc.Round();

        Assert.True(r.Pushed, r.State.Text);
        Assert.Equal(4, Calls("add").Count);
    }

    [Fact]
    public void A_git_commit_that_keeps_dying_says_which_step_and_its_exit_code()
    {
        Pc.Write(TwoMachines.Side.Card("SYN-0001", "Made here"), "a card");
        Die("commit", 5);

        SyncResult r;
        using (SyncRound.UseGit(_git)) r = Pc.Round();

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
        Die(command, 1);

        SyncResult r;
        using (GitRunner.UseGit(_git)) using (SyncRound.UseGit(_git)) r = Pc.Round();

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
        Die("diff", 5, "--find-renames", "HEAD"); // the guard's read of what the stage deletes

        SyncResult r;
        using (SyncRound.UseGit(_git)) r = Pc.Round();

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

    /// <summary>A git.cmd running a Python fake: dies with 0xC0000142 and no output as die.json says (counting down its
    /// times), logs each subcommand to calls.log, else runs the real git with the same arguments.</summary>
    internal static string MakeGit(string dir)
    {
        var python = Environment.GetEnvironmentVariable("DARG_TEST_PYTHON") ?? (OperatingSystem.IsWindows() ? "python" : "python3");
        File.WriteAllText(Path.Combine(dir, "die.json"), "[]");
        var script = Path.Combine(dir, "fake_git.py");
        File.WriteAllText(script, """
            import json, os, subprocess, sys
            here = os.path.dirname(os.path.abspath(__file__))
            args = sys.argv[1:]
            rest = list(args)
            while rest[:1] == ["-c"]:
                rest = rest[2:]
            while rest and rest[0].startswith("--literal"):
                rest = rest[1:]
            cmd = rest[0] if rest else ""
            with open(os.path.join(here, "calls.log"), "a") as f:
                f.write(cmd + "\n")
            rules_file = os.path.join(here, "die.json")
            with open(rules_file) as f:
                rules = json.load(f)
            for rule in rules:
                if rule["cmd"] == cmd and rule["times"] > 0 and all(a in rest for a in rule.get("with", [])):
                    rule["times"] -= 1
                    with open(rules_file, "w") as f:
                        json.dump(rules, f)
                    sys.exit(-1073741502)
            sys.exit(subprocess.run(["git"] + args).returncode)
            """);
        if (OperatingSystem.IsWindows())
        {
            var cmd = Path.Combine(dir, "git.cmd");
            File.WriteAllText(cmd, $"@\"{python}\" \"{script}\" %*\r\n");
            return cmd;
        }
        var sh = Path.Combine(dir, "git");
        File.WriteAllText(sh, $"#!/bin/sh\nexec \"{python}\" \"{script}\" \"$@\"\n");
        File.SetUnixFileMode(sh, UnixFileMode.UserRead | UnixFileMode.UserWrite | UnixFileMode.UserExecute);
        return sh;
    }
}
