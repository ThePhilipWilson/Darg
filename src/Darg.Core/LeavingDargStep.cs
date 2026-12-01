using System.Diagnostics;
using System.Text;

namespace Darg.Core;

/// <summary>What the leaving check's <c>.darg</c> push did: whether the branch reached its remote, a sentence for the status
/// line (why nothing was pushed, or git's reason in a line), and <c>.darg</c> read again afterwards, so the findings that
/// are left come from <see cref="After"/>.</summary>
public sealed record LeavingDargPushed(bool Done, string Note, LeavingDarg After);

/// <summary>The leaving check's <c>.darg</c> line (LEA-0003): reads the project's <c>.darg</c> with plain git on its worktree
/// (changes not committed, commits on its branch no remote has) and pushes it. Until auto-sync lands, which owns committing
/// and pushing the <c>darg</c> branch, <see cref="Push"/> does it itself; once it does, the caller hands its push-now in and
/// this only reports. A plain <c>.darg</c> folder (not yet on its branch) is "not synced yet": no git runs in it, because
/// git there would read the code repo around it. Every call runs git, so off the UI thread.</summary>
public static class LeavingDargStep
{
    /// <summary>The branch <c>.darg</c> is kept on, used when its worktree's HEAD names none.</summary>
    public const string Branch = "darg";

    /// <summary>How long a push may take before the check calls it offline.</summary>
    public static readonly TimeSpan PushWait = TimeSpan.FromSeconds(60);

    /// <summary><c>.darg</c> as the check needs it. A folder that isn't the worktree (plain, or missing) reads as not synced,
    /// with nothing else known.</summary>
    public static LeavingDarg Read(string folder)
    {
        if (!ProjectData.IsSynced(folder)) return new LeavingDarg(folder, Synced: false);
        var status = Repo.Status(folder);
        var branch = BranchOf(status);
        return new LeavingDarg(folder, Synced: true, status.Changed.Count, Repo.Unpushed(folder, branch) ?? 0, RemoteFor(folder, branch) is not null);
    }

    /// <summary>The remote the <c>.darg</c> branch goes to, and the branch there: its upstream if it has one, else a remote
    /// that already holds a branch of its name (<c>darg</c> first, then <c>origin</c>, as the .darg-on-its-own-branch plan
    /// pushes it without setting an upstream). Null when it has never gone anywhere: the check never picks a remote for it,
    /// since a public repo's origin must never get it.</summary>
    public static (string Remote, string Branch)? RemoteFor(string folder, string? branch = null)
    {
        if (!ProjectData.IsSynced(folder)) return null;
        branch ??= BranchOf(Repo.Status(folder));
        var remote = Git(folder, "config", "--get", $"branch.{branch}.remote").Output.Trim();
        var merge = Git(folder, "config", "--get", $"branch.{branch}.merge").Output.Trim();
        if (remote.Length > 0 && remote != "." && merge.StartsWith("refs/heads/", StringComparison.Ordinal))
            return (remote, merge["refs/heads/".Length..]);
        var remotes = Repo.Remotes(folder);
        foreach (var r in remotes.OrderBy(r => r == DargRemoteName ? 0 : r == "origin" ? 1 : 2))
            if (Git(folder, "rev-parse", "--verify", "--quiet", $"refs/remotes/{r}/{branch}").Code == 0)
                return (r, branch);
        return null;
    }

    /// <summary>The remote a public repo's private <c>-darg</c> repo is added as (the .darg-on-its-own-branch plan).</summary>
    const string DargRemoteName = "darg";

    /// <summary>Gets <c>.darg</c> to its remote: with <paramref name="pushNow"/> (auto-sync's push-now, once it exists) that
    /// does the committing and pushing and this only reads the result; else, when the branch has a remote, it commits every
    /// change with <see cref="Message"/> and pushes the branch there, never forced. Nothing happens for a plain folder or a
    /// branch with no remote. A failed or slow push is a note, not an exception.</summary>
    /// <param name="account">The project's gh account, whose token signs in an HTTPS remote for this call only.</param>
    public static LeavingDargPushed Push(string folder, string? account = null, Func<string, (bool Done, string Note)>? pushNow = null)
    {
        var before = Read(folder);
        if (!before.Synced) return new(false, ".darg isn't synced yet, so there is no branch to push.", before);
        if (pushNow is not null)
        {
            var (done, note) = pushNow(folder);
            return new(done, note, Read(folder));
        }
        var branch = BranchOf(Repo.Status(folder));
        if (RemoteFor(folder, branch) is not { } target)
            return new(false, ".darg's branch has never been pushed anywhere, so Darg won't pick a remote for it.", before);
        if (before.Changed == 0 && before.Unpushed == 0) return new(true, "", before);

        if (before.Changed > 0)
        {
            var add = Git(folder, "add", "-A");
            var commit = add.Code == 0 ? Git(folder, "commit", "-q", "-m", Message(before.Changed)) : add;
            if (commit.Code != 0) return new(false, $"Couldn't commit .darg: {FirstLine(commit.Output)}", Read(folder));
        }
        var push = GitAs(folder, target.Remote, account, PushWait, "push", "--porcelain", target.Remote, $"refs/heads/{branch}:refs/heads/{target.Branch}");
        var after = Read(folder);
        return push.Code == 0
            ? new(true, $"Pushed .darg to {target.Remote}.", after)
            : new(false, push.Code == -2 ? $"Pushing .darg to {target.Remote} took too long: offline?" : $"Couldn't push .darg to {target.Remote}: {FirstLine(push.Output)}", after);
    }

    /// <summary>The commit message for <paramref name="changes"/> files: counts only, never a file name or a title, so no name
    /// from the never-commit list can reach a commit (a card's title is in its file name).</summary>
    public static string Message(int changes) => $"Darg: {changes} {(changes == 1 ? "change" : "changes")} to .darg, committed before leaving this machine";

    static string BranchOf(RepoStatus status) => status.Detached || status.Branch.Length == 0 ? Branch : status.Branch;

    static string FirstLine(string said) =>
        said.Split('\n', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries)
            .FirstOrDefault(l => !l.StartsWith("hint:", StringComparison.Ordinal)) ?? "git gave no reason";

    /// <summary>A git call that talks to <paramref name="remote"/>, as <see cref="CardTravel"/> pushes: never prompts, and an
    /// HTTPS remote signs in with the project's account's token for this call only.</summary>
    static (int Code, string Output) GitAs(string folder, string remote, string? account, TimeSpan wait, params string[] args)
    {
        var url = Git(folder, "remote", "get-url", remote).Output.Trim();
        var env = new Dictionary<string, string> { ["GIT_TERMINAL_PROMPT"] = "0" };
        if (url.StartsWith("https://", StringComparison.OrdinalIgnoreCase) && GitHub.Token(account) is { } token)
        {
            env["LEAVING_PUSH_TOKEN"] = token;
            args = ["-c", "credential.helper=", "-c", "credential.helper=!f() { echo username=x-access-token; echo \"password=$LEAVING_PUSH_TOKEN\"; }; f", .. args];
        }
        return Git(folder, env, wait, args);
    }

    static (int Code, string Output) Git(string folder, params string[] args) => Git(folder, null, TimeSpan.FromSeconds(30), args);

    /// <summary>git in <paramref name="folder"/>: its output, or on failure what it said on stderr then stdout; -2 when it
    /// took longer than <paramref name="wait"/> (killed), -1 when there is no git.</summary>
    static (int Code, string Output) Git(string folder, IReadOnlyDictionary<string, string>? env, TimeSpan wait, params string[] args)
    {
        var psi = new ProcessStartInfo("git")
        {
            WorkingDirectory = folder, RedirectStandardOutput = true, RedirectStandardError = true, UseShellExecute = false, CreateNoWindow = true,
            StandardOutputEncoding = Encoding.UTF8, StandardErrorEncoding = Encoding.UTF8,
        };
        psi.ArgumentList.Add("-c"); psi.ArgumentList.Add("core.quotepath=off");
        foreach (var a in args) psi.ArgumentList.Add(a);
        if (env is not null) foreach (var (k, v) in env) psi.Environment[k] = v;
        try
        {
            using var p = Process.Start(psi)!;
            var output = p.StandardOutput.ReadToEndAsync();
            var error = p.StandardError.ReadToEndAsync();
            if (!p.WaitForExit(wait)) { try { p.Kill(entireProcessTree: true); } catch (InvalidOperationException) { } return (-2, "git took too long"); }
            return (p.ExitCode, p.ExitCode == 0 ? output.Result : error.Result + output.Result);
        }
        catch (System.ComponentModel.Win32Exception) { return (-1, "git isn't installed or isn't on PATH"); }
    }
}
