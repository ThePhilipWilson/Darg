namespace Darg.Core;

/// <summary>Where a repo's <c>darg</c> branch is pushed (DAR-0003; the .darg-on-its-own-branch plan's "Where it pushes"),
/// decided once per round by <see cref="For"/>: a repo with no remote commits only; a private GitHub repo pushes to origin;
/// a public one pushes only to a private <c>&lt;owner&gt;/&lt;repo&gt;-darg</c>, made with <c>gh repo create --private</c>
/// as the project's account the first time and added as the remote <see cref="Name"/> in origin's URL form (an SSH host
/// alias carries over, so the same key signs in); a repo whose visibility can't be read pushes nowhere unless the person
/// has said it is private (the plan's visibility Question). Visibility is read through gh with the project's account's
/// token for that call only (<see cref="GitHub.Visibility"/>), read again once the last read is over 10 minutes old, so a
/// repo that has gone public since its <c>darg</c> branch went to origin stops pushing there and says so. Every call runs
/// git or gh, so off the UI thread. Card branches of a public repo go to the same remote (<see cref="CardTravel"/>).</summary>
public static class DargRemote
{
    /// <summary>The remote a public repo's private <c>&lt;repo&gt;-darg</c> repo is added as.</summary>
    public const string Name = "darg";

    /// <summary>The branch Darg keeps <c>.darg</c> on.</summary>
    public const string Branch = "darg";

    /// <summary>What a public repo's private repo is called after it: <c>Darg</c> gives <c>Darg-darg</c>.</summary>
    public const string Suffix = "-darg";

    /// <summary>Where the branch goes: <see cref="Remote"/> (origin or <see cref="Name"/>), or null for nowhere. <see
    /// cref="Note"/> is the status line's: why nothing is pushed, or what was done to make the remote (else "").</summary>
    public sealed record Target(string? Remote, string Note)
    {
        public bool Pushes => Remote is not null;
    }

    /// <summary>What a push did, as the status line says it.</summary>
    public sealed record Pushed(bool Done, string Note);

    /// <summary>Decide where <paramref name="repo"/>'s <c>darg</c> branch goes. For a public GitHub repo this may make the
    /// private <c>-darg</c> repo and add it as a remote; nothing else is changed.</summary>
    /// <param name="repo">Any folder of the repo (its main checkout, or the <c>.darg</c> worktree: they share remotes).</param>
    /// <param name="account">The project's gh account; null signs in as gh's active account, never switching it.</param>
    /// <param name="markedPrivate">The person has said the repo is private (the visibility Question's override): a repo
    /// whose visibility can't be read pushes to origin. GitHub saying it is public still wins.</param>
    /// <param name="now">The tests' clock, for the 10 minutes a visibility read is kept.</param>
    public static Target For(string repo, string? account, bool markedPrivate = false, DateTime? now = null) =>
        Decide(repo, account, markedPrivate, now, make: true);

    /// <summary>Where <see cref="For"/> would send the branch, deciding the same way but making and adding nothing (the
    /// first Sync now's confirm, DAR-0006): a public repo's <c>-darg</c> repo that isn't there yet, or isn't a remote yet,
    /// comes back as <see cref="Name"/> with a <see cref="Target.Note"/> saying it would be made or added.</summary>
    public static Target Preview(string repo, string? account, bool markedPrivate = false, DateTime? now = null) =>
        Decide(repo, account, markedPrivate, now, make: false);

    static Target Decide(string repo, string? account, bool markedPrivate, DateTime? now, bool make)
    {
        var remotes = CardTravel.Git(repo, "remote").Output.Split('\n', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries);
        if (remotes.Length == 0) return new(null, "The repo has no remote, so its darg branch is committed here only.");
        if (!remotes.Contains("origin")) return new(null, "The repo has no origin, so Darg can't tell where its darg branch may go and commits it here only.");
        // origin's URL as configured, not as insteadOf rewrites it: that names the GitHub repo and its form
        var originUrl = ConfiguredUrl(repo, "origin");
        if (GitHub.ParseRemote(originUrl) is not { } gh)
            return markedPrivate ? new("origin", "")
                : new(null, $"Darg can't tell whether {Host(originUrl)} keeps this repo private, so its darg branch is committed here only.");
        var (owner, name) = gh;
        if (account is { Length: > 0 } && GitHub.Token(account) is null)
            return markedPrivate ? new("origin", "")
                : new(null, $"gh has no login for {account}, so Darg can't tell whether {owner}/{name} is private and its darg branch is committed here only.");
        return GitHub.Visibility(owner, name, account, now) switch
        {
            RepoVisibility.Private => new("origin", ""),
            RepoVisibility.Public => Public(repo, account, originUrl, owner, name, remotes, now, make),
            _ when markedPrivate => new("origin", ""),
            _ => new(null, $"Darg couldn't read whether {owner}/{name} is private as {AccountName(account)}, so its darg branch is committed here only."),
        };
    }

    /// <summary>Push <paramref name="repo"/>'s <c>darg</c> branch where <paramref name="target"/> says (decided now when
    /// not given). An HTTPS remote signs in with the project's account's token for this call only, an SSH one with its own
    /// key; never prompts.</summary>
    public static Pushed Push(string repo, string? account, Target? target = null, bool markedPrivate = false, DateTime? now = null)
    {
        target ??= For(repo, account, markedPrivate, now);
        if (target.Remote is not { } remote) return new(false, target.Note);
        if (CardTravel.Git(repo, "rev-parse", "--verify", "--quiet", $"refs/heads/{Branch}").Code != 0)
            return new(false, "The repo has no darg branch to push.");
        var push = CardTravel.GitAs(repo, remote, account, "push", "--porcelain", remote, $"refs/heads/{Branch}:refs/heads/{Branch}");
        var said = target.Note.Length > 0 ? target.Note + " " : "";
        return push.Code == 0
            ? new(true, $"{said}Pushed the darg branch to {remote}.")
            : new(false, $"{said}Couldn't push the darg branch to {remote}: {CardTravel.FirstLine(push.Output)}");
    }

    /// <summary>The private repo's URL in origin's form: the last part of the path gets <see cref="Suffix"/> before any
    /// <c>.git</c>, so <c>git@github.com-alias:Owner/Repo.git</c> gives <c>git@github.com-alias:Owner/Repo-darg.git</c> and
    /// <c>https://github.com/Owner/Repo</c> gives <c>https://github.com/Owner/Repo-darg</c>. Null for a URL with no path.</summary>
    public static string? UrlFor(string originUrl)
    {
        var url = originUrl.Trim().TrimEnd('/');
        var cut = url.LastIndexOfAny(['/', ':']);
        if (cut < 0 || cut == url.Length - 1) return null;
        var last = url[(cut + 1)..];
        var git = last.EndsWith(".git", StringComparison.OrdinalIgnoreCase) ? last[^4..] : "";
        return url[..(cut + 1)] + last[..^git.Length] + Suffix + git;
    }

    /// <summary>A public repo: its private <c>-darg</c> repo, made and added the first time; never origin.</summary>
    static Target Public(string repo, string? account, string originUrl, string owner, string name, string[] remotes, DateTime? now, bool make = true)
    {
        if (OnOrigin(repo, account))
            return new(null, $"{owner}/{name} is public now and its darg branch is on origin, so Darg has stopped pushing it: "
                + $"move the branch to the private {owner}/{name}{Suffix} and delete origin's darg branch.");
        if (remotes.Contains(Name))
        {
            var url = ConfiguredUrl(repo, Name);
            if (GitHub.ParseRemote(url) is not { } d)
                return new(null, $"{owner}/{name} is public and Darg can't tell whether its {Name} remote ({Host(url)}) is private, so its darg branch is committed here only.");
            return GitHub.Visibility(d.Owner, d.Name, account, now) switch
            {
                RepoVisibility.Private => new(Name, ""),
                RepoVisibility.Public => new(null, $"{owner}/{name} is public and so is {d.Owner}/{d.Name}, its {Name} remote, so its darg branch is committed here only."),
                _ => new(null, $"{owner}/{name} is public and Darg couldn't read whether {d.Owner}/{d.Name}, its {Name} remote, is private as {AccountName(account)}, so its darg branch is committed here only."),
            };
        }
        var darg = name + Suffix;
        var made = false;
        switch (GitHub.Visibility(owner, darg, account, now))
        {
            case RepoVisibility.Private: break;
            case RepoVisibility.Public:
                return new(null, $"{owner}/{name} is public and {owner}/{darg} is public too, so Darg pushes its darg branch nowhere: make {owner}/{darg} private.");
            case RepoVisibility.Missing when !make:
                return new(Name, $"Makes the private {owner}/{darg} for the darg branch.");
            case RepoVisibility.Missing:
                var (code, said) = GitHub.Run(null, GitHub.Token(account), "gh", "repo", "create", $"{owner}/{darg}", "--private",
                    "--description", $"Darg's working files for {owner}/{name}");
                if (code != 0) return new(null, $"{owner}/{name} is public and Darg couldn't make the private {owner}/{darg}: {CardTravel.FirstLine(said)}");
                GitHub.Saw(owner, darg, account, RepoVisibility.Private, now);
                made = true;
                break;
            default:
                return new(null, $"{owner}/{name} is public and Darg couldn't read whether {owner}/{darg} exists as {AccountName(account)}, so its darg branch is committed here only.");
        }
        if (UrlFor(originUrl) is not { } dargUrl) return new(null, $"Darg couldn't make a URL for {owner}/{darg} from origin's {originUrl}.");
        if (!make) return new(Name, $"Adds the private {owner}/{darg} as the {Name} remote.");
        var add = CardTravel.Git(repo, "remote", "add", Name, dargUrl);
        if (add.Code != 0) return new(null, $"Couldn't add {owner}/{darg} as the {Name} remote: {CardTravel.FirstLine(add.Output)}");
        return new(Name, made ? $"Made the private {owner}/{darg} for the darg branch." : $"Added the private {owner}/{darg} as the {Name} remote.");
    }

    /// <summary>origin has a darg branch: as it says, or as the last fetch left it when it can't be asked.</summary>
    static bool OnOrigin(string repo, string? account)
    {
        var asked = CardTravel.GitAs(repo, "origin", account, "ls-remote", "--heads", "origin", $"refs/heads/{Branch}");
        if (asked.Code == 0) return asked.Output.Trim().Length > 0;
        return CardTravel.Git(repo, "rev-parse", "--verify", "--quiet", $"refs/remotes/origin/{Branch}").Code == 0;
    }

    static string ConfiguredUrl(string repo, string remote) => CardTravel.Git(repo, "config", "--get", $"remote.{remote}.url").Output.Trim();

    /// <summary>The host a remote URL names, for saying where it is.</summary>
    static string Host(string url)
    {
        if (Uri.TryCreate(url, UriKind.Absolute, out var u) && u.Host.Length > 0) return u.Host;
        if (Path.IsPathRooted(url)) return "a folder on this machine";
        var at = url.IndexOf('@');
        var colon = url.IndexOf(':', at + 1);
        return colon > at + 1 ? url[(at + 1)..colon] : "its host";
    }

    static string AccountName(string? account) => account is { Length: > 0 } ? account : "gh's active account";
}
