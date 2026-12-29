using Darg.Core;
using Darg.Core.Git;

namespace Darg.Core.Tests;

/// <summary>What Attach decides, pinned with a scripted git and a <see cref="MemoryFileStore"/>: no git process, no disk.
/// Real worktrees, branches and renames stay in <see cref="DargBranchTests"/>.</summary>
public sealed class DargBranchOnMemoryTests
{
    static readonly string Repo = Path.GetFullPath("/br-mem/Repo");
    static readonly string Darg = Path.Combine(Repo, ".darg");
    static readonly string Aside = Path.Combine(Repo, DargBranch.Aside);

    readonly MemoryFileStore _files = new();

    /// <summary>Answers each git command from a script of the test's own; every call is kept in <see cref="Calls"/>.</summary>
    sealed class ScriptedGit(Func<string[], GitOutput?> script, bool repo = true) : IGit
    {
        public readonly List<string> Calls = [];
        public bool IsRepo(string root) => repo;

        public GitOutput Run(string dir, IReadOnlyList<string> args, TimeSpan timeout, IReadOnlyDictionary<string, string>? env = null, string? input = null)
        {
            Calls.Add(string.Join(' ', args));
            return script([.. args]) ?? GitOutput.Text(0, "");
        }

        public bool Ran(string command) => Calls.Any(c => c.StartsWith(command, StringComparison.Ordinal));
    }

    static bool Is(string[] args, params string[] start) => args.Length >= start.Length && args.Take(start.Length).SequenceEqual(start);

    MemoryFileStore Repository()
    {
        _files.WriteAllText(Path.Combine(Repo, ".git", "HEAD"), "ref: refs/heads/main");
        return _files;
    }

    /// <summary>A git that has no darg branch yet and makes one, adding the worktree as git does: a .git file in the folder.</summary>
    ScriptedGit NewBranch(Func<string[], GitOutput?>? also = null) => new(a =>
    {
        if (also?.Invoke(a) is { } said) return said;
        if (Is(a, "rev-parse", "--verify")) return GitOutput.Text(1, "");
        if (Is(a, "mktree")) return GitOutput.Text(0, "tree1\n");
        if (Is(a, "commit-tree")) return GitOutput.Text(0, "commit1\n");
        if (Is(a, "worktree", "add")) { _files.WriteAllText(Path.Combine(Darg, ".git"), "gitdir: ../.git/worktrees/darg"); return null; }
        if (Is(a, "diff", "--cached")) return GitOutput.Text(1, "");
        return null;
    });

    [Fact]
    public void A_folder_git_doesnt_know_is_refused_and_nothing_is_touched()
    {
        Repository().WriteAllText(Path.Combine(Darg, "reports", "r.md"), "a report");
        var git = new ScriptedGit(_ => null, repo: false);

        var result = DargBranch.Attach(_files, Repo, project: "Proj", git: new GitClient(git));

        Assert.False(result.Ok);
        Assert.Contains("isn't a git repo", result.Message);
        Assert.Empty(git.Calls);
        Assert.Equal("a report", _files.Text(Path.Combine(Darg, "reports", "r.md")));
    }

    [Fact]
    public void A_branch_that_tracks_darg_is_refused_with_the_command_that_fixes_it_and_nothing_moves()
    {
        Repository().WriteAllText(Path.Combine(Darg, "reports", "r.md"), "a report");
        var git = new ScriptedGit(a =>
            Is(a, "ls-tree") ? GitOutput.Text(0, ".darg/tasks/a.md\0.darg/tasks/b.md\0") :
            Is(a, "rev-parse", "--abbrev-ref") ? GitOutput.Text(0, "main\n") : null);

        var result = DargBranch.Attach(_files, Repo, git: new GitClient(git));

        Assert.False(result.Ok);
        Assert.Contains("The checked-out branch main tracks 2 files under .darg/", result.Message);
        Assert.Contains("git rm -r --cached .darg", result.Message);
        Assert.False(git.Ran("worktree") || git.Ran("branch"));
        Assert.False(_files.DirectoryExists(Aside));
        Assert.Equal("a report", _files.Text(Path.Combine(Darg, "reports", "r.md")));
    }

    [Fact]
    public void A_file_staged_but_not_committed_counts_as_tracked_and_one_file_is_worded_singly()
    {
        Repository();
        var git = new ScriptedGit(a => Is(a, "ls-files") ? GitOutput.Text(0, ".darg/tasks/x.md\0") : Is(a, "rev-parse", "--abbrev-ref") ? GitOutput.Text(0, "HEAD\n") : null);

        var tracked = DargBranch.TrackedBy(Repo, new GitClient(git));

        Assert.NotNull(tracked);
        Assert.StartsWith("The checked-out commit tracks 1 file under .darg/", tracked);
        Assert.Null(DargBranch.TrackedBy(Repo, new GitClient(new ScriptedGit(_ => null))));
    }

    [Fact]
    public void A_darg_that_is_a_checkout_of_another_branch_is_left_as_it_is()
    {
        Repository().WriteAllText(Path.Combine(Darg, ".git"), "gitdir: elsewhere");
        var git = new ScriptedGit(a => Is(a, "rev-parse", "--abbrev-ref", "HEAD") ? GitOutput.Text(0, "main\n") : null);

        var result = DargBranch.Attach(_files, Repo, git: new GitClient(git));

        Assert.False(result.Ok);
        Assert.Contains("already a git checkout, but not of the darg branch", result.Message);
        Assert.False(git.Ran("worktree") || git.Ran("branch"));
    }

    [Theory]
    [InlineData("darg\n", true)]
    [InlineData("main\n", false)]
    public void IsAttached_asks_the_folders_own_head(string head, bool attached)
    {
        _files.WriteAllText(Path.Combine(Darg, ".git"), "gitdir: x");
        var git = new GitClient(new ScriptedGit(_ => GitOutput.Text(0, head)));

        Assert.Equal(attached, DargBranch.IsAttached(_files, Repo, git));
    }

    [Fact]
    public void A_folder_with_no_git_file_is_not_attached_and_git_isnt_asked()
    {
        var git = new ScriptedGit(_ => null);

        Assert.False(DargBranch.IsAttached(_files, Repo, new GitClient(git)));
        Assert.Empty(git.Calls);
    }

    [Fact]
    public void Both_the_folder_and_the_aside_there_from_an_earlier_stop_is_refused_before_a_branch_is_made()
    {
        Repository().WriteAllText(Path.Combine(Darg, "a.md"), "a");
        _files.WriteAllText(Path.Combine(Aside, "b.md"), "b");
        var git = NewBranch();

        var result = DargBranch.Attach(_files, Repo, git: new GitClient(git));

        Assert.False(result.Ok);
        Assert.Contains("Both", result.Message);
        Assert.Contains(DargBranch.Aside, result.Message);
        Assert.False(git.Ran("branch") || git.Ran("worktree"));
        Assert.Equal("a", _files.Text(Path.Combine(Darg, "a.md")));
        Assert.Equal("b", _files.Text(Path.Combine(Aside, "b.md")));
    }

    [Fact]
    public void A_plain_darg_goes_aside_the_worktree_is_added_and_every_file_comes_back_with_a_counted_commit()
    {
        Repository();
        _files.WriteAllText(Path.Combine(Darg, "tasks", "Main", "items", "WOR-0001 - First.md"), "# WOR-0001\n");
        _files.WriteAllText(Path.Combine(Darg, "reports", "r.md"), "a report");
        var git = NewBranch();

        var result = DargBranch.Attach(_files, Repo, machine: new MachineMark("pc-id", "PC", "windows"), project: "Proj", git: new GitClient(git));

        Assert.True(result.Ok, result.Message);
        Assert.Equal((2, 0, 0, 0), (result.Moved, result.Same, result.Kept, result.Left));
        Assert.Equal("# WOR-0001\n", _files.Text(Path.Combine(Darg, "tasks", "Main", "items", "WOR-0001 - First.md")));
        Assert.Equal("a report", _files.Text(Path.Combine(Darg, "reports", "r.md")));
        Assert.Equal(DargBranch.Attributes, _files.Text(Path.Combine(Darg, ".gitattributes")));
        Assert.False(_files.DirectoryExists(Aside));
        Assert.Contains("commit -q -m Darg: brought in this machine's .darg, 2 files", git.Calls);
        Assert.Contains("worktree add .darg darg", git.Calls);
        Assert.True(git.Calls.IndexOf("branch --quiet darg commit1") < git.Calls.IndexOf("worktree add .darg darg"));
        Assert.DoesNotContain(git.Calls, c => c.StartsWith("branch -D", StringComparison.Ordinal));

        var exclude = _files.Text(Path.Combine(Repo, ".git", "info", "exclude"))!;
        Assert.Contains(".darg/", exclude);
        Assert.Contains(DargBranch.Aside + "/", exclude);
    }

    [Fact]
    public void A_repo_with_no_darg_folder_yet_just_gets_the_worktree_and_a_gitattributes_commit()
    {
        Repository();
        var git = NewBranch();

        var result = DargBranch.Attach(_files, Repo, git: new GitClient(git));

        Assert.True(result.Ok, result.Message);
        Assert.Equal(0, result.Moved);
        Assert.Contains("commit -q -m Darg: .gitattributes", git.Calls);
    }

    [Fact]
    public void A_failed_worktree_add_puts_the_files_back_and_drops_the_branch_it_made()
    {
        Repository().WriteAllText(Path.Combine(Darg, "reports", "r.md"), "a report");
        var git = NewBranch(a => Is(a, "worktree", "add") ? GitOutput.Text(128, "", "fatal: nope") : null);

        var result = DargBranch.Attach(_files, Repo, project: "Proj", git: new GitClient(git));

        Assert.False(result.Ok);
        Assert.Contains("git worktree add .darg darg failed, so Proj's .darg is as it was: fatal: nope", result.Message);
        Assert.Equal("a report", _files.Text(Path.Combine(Darg, "reports", "r.md")));
        Assert.False(_files.DirectoryExists(Aside));
        Assert.Contains("branch -D darg", git.Calls);
    }

    [Fact]
    public void A_branch_that_already_exists_is_used_not_made_and_not_dropped_when_the_worktree_fails()
    {
        Repository().WriteAllText(Path.Combine(Darg, "a.md"), "a");
        var git = new ScriptedGit(a => Is(a, "worktree", "add") ? GitOutput.Text(128, "", "fatal: busy") : null);

        var result = DargBranch.Attach(_files, Repo, git: new GitClient(git));

        Assert.False(result.Ok);
        Assert.False(git.Ran("mktree") || git.Ran("commit-tree") || git.Ran("branch"));
        Assert.Equal("a", _files.Text(Path.Combine(Darg, "a.md")));
    }

    [Fact]
    public void A_remote_with_a_darg_branch_starts_the_local_one_from_it()
    {
        Repository();
        var git = NewBranch(a => Is(a, "fetch") ? GitOutput.Text(0, "") : null);

        var result = DargBranch.Attach(_files, Repo, remote: "origin", git: new GitClient(git));

        Assert.True(result.Ok, result.Message);
        Assert.Contains("It started from origin's darg.", result.Message);
        Assert.Contains("fetch --quiet origin +refs/heads/darg:refs/remotes/origin/darg", git.Calls);
        Assert.Contains("branch --quiet darg refs/remotes/origin/darg", git.Calls);
        Assert.False(git.Ran("mktree"));
    }

    [Fact]
    public void A_remote_with_no_darg_branch_gets_a_new_orphan_and_says_so()
    {
        Repository();
        var git = NewBranch(a => Is(a, "fetch") ? GitOutput.Text(128, "", "fatal: couldn't find remote ref refs/heads/darg") : null);

        var result = DargBranch.Attach(_files, Repo, remote: "origin", git: new GitClient(git));

        Assert.True(result.Ok, result.Message);
        Assert.Contains("Its origin remote has no darg branch yet", result.Message);
        Assert.True(git.Ran("mktree") && git.Ran("commit-tree"));
    }

    [Fact]
    public void A_remote_that_cant_be_reached_still_attaches_with_a_new_branch_and_says_why()
    {
        Repository();
        var git = NewBranch(a => Is(a, "fetch") ? GitOutput.Text(128, "", "fatal: unable to access\nmore") : null);

        var result = DargBranch.Attach(_files, Repo, remote: "origin", git: new GitClient(git));

        Assert.True(result.Ok, result.Message);
        Assert.Contains("origin couldn't be reached (fatal: unable to access)", result.Message);
    }

    [Theory]
    [InlineData("mktree", "git mktree failed")]
    [InlineData("commit-tree", "git commit-tree failed, so no darg branch was made")]
    [InlineData("branch", "git branch darg failed")]
    public void A_git_step_that_fails_making_the_branch_refuses_and_moves_nothing(string step, string said)
    {
        Repository().WriteAllText(Path.Combine(Darg, "a.md"), "a");
        var git = NewBranch(a => Is(a, step) ? GitOutput.Text(1, "", "boom") : null);

        var result = DargBranch.Attach(_files, Repo, git: new GitClient(git));

        Assert.False(result.Ok);
        Assert.Contains(said, result.Message);
        Assert.False(git.Ran("worktree"));
        Assert.Equal("a", _files.Text(Path.Combine(Darg, "a.md")));
        Assert.False(_files.DirectoryExists(Aside));
    }

    [Fact]
    public void A_commit_that_fails_is_said_in_the_message_for_the_next_sync_to_do()
    {
        Repository();
        var git = NewBranch(a => Is(a, "commit", "-q") ? GitOutput.Text(1, "", "no identity") : null);

        var result = DargBranch.Attach(_files, Repo, git: new GitClient(git));

        Assert.True(result.Ok, result.Message);
        Assert.Contains("It couldn't be committed yet (no identity); the next sync commits it.", result.Message);
    }

    [Fact]
    public void A_second_attach_makes_no_branch_moves_nothing_and_commits_nothing()
    {
        Repository().WriteAllText(Path.Combine(Darg, ".git"), "gitdir: x");
        _files.WriteAllText(Path.Combine(Darg, ".gitattributes"), DargBranch.Attributes);
        var git = new ScriptedGit(a => Is(a, "rev-parse", "--abbrev-ref", "HEAD") ? GitOutput.Text(0, "darg\n") : null);

        var result = DargBranch.Attach(_files, Repo, git: new GitClient(git));

        Assert.True(result.Ok, result.Message);
        Assert.Equal(0, result.Moved + result.Same + result.Kept + result.Left);
        Assert.False(git.Ran("branch") || git.Ran("worktree") || git.Ran("commit"));
    }
}
