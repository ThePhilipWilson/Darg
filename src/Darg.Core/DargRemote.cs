namespace Darg.Core.Sync;

public static class DargRemote
{
    public const string Name = "darg";

    public const string Branch = "darg";

    public const string Suffix = "-darg";

    public sealed record Target(string? Remote, string Note)
    {
        public bool Pushes => Remote is not null;

        public string? Url { get; init; }
    }

    public sealed record Pushed(bool Done, string Note);

    public static Target For(string repo, string? account, IHubCli cli, bool markedPrivate = false, DateTime? now = null, TimeProvider? clock = null) =>
        Decide(repo, account, markedPrivate, now, make: true, cli, clock);

    public static Target Preview(string repo, string? account, IHubCli cli, bool markedPrivate = false, DateTime? now = null, TimeProvider? clock = null) =>
        Decide(repo, account, markedPrivate, now, make: false, cli, clock);

    static Target Decide(string repo, string? account, bool markedPrivate, DateTime? now, bool make, IHubCli cli, TimeProvider? clock)
    {
        var config = RemoteConfig.Read(repo);
        var target = Choose(repo, account, markedPrivate, now, make, config, cli, clock);
        return target.Remote is { } r && target.Url is null && config.Urls.TryGetValue(r, out var url) && url.Length > 0
            ? target with { Url = config.Rewrite(url) } : target;
    }

    static Target Choose(string repo, string? account, bool markedPrivate, DateTime? now, bool make, RemoteConfig config, IHubCli cli, TimeProvider? clock)
    {
        var remotes = config.Remotes;
        if (remotes.Length == 0) return new(null, "The repo has no remote, so its darg branch is committed here only.");
        if (!remotes.Contains("origin")) return new(null, "The repo has no origin, so Darg can't tell where its darg branch may go and commits it here only.");
        var originUrl = config.Urls.GetValueOrDefault("origin", "");
        if (GitHub.ParseRemote(originUrl) is not { } gh)
            return markedPrivate ? new("origin", "")
                : new(null, $"Darg can't tell whether {Host(originUrl)} keeps this repo private, so its darg branch is committed here only.");
        var (owner, name) = gh;
        if (account is { Length: > 0 } && GitHub.Token(account, cli) is null)
            return markedPrivate ? new("origin", "")
                : new(null, $"gh has no login for {account}, so Darg can't tell whether {owner}/{name} is private and its darg branch is committed here only.");
        return GitHub.Visibility(owner, name, account, cli, now, clock) switch
        {
            RepoVisibility.Private => new("origin", ""),
            RepoVisibility.Public => Public(repo, account, originUrl, owner, name, config, now, cli, make, clock),
            _ when markedPrivate => new("origin", ""),
            _ => new(null, $"Darg couldn't read whether {owner}/{name} is private as {AccountName(account)}, so its darg branch is committed here only."),
        };
    }

    public static Pushed Push(string repo, string? account, IHubCli cli, Target? target = null, bool markedPrivate = false, DateTime? now = null, TimeProvider? clock = null)
    {
        target ??= For(repo, account, cli, markedPrivate, now, clock);
        if (target.Remote is not { } remote) return new(false, target.Note);
        if (CardTravel.Git(repo, "rev-parse", "--verify", "--quiet", $"refs/heads/{Branch}").Code != 0)
            return new(false, "The repo has no darg branch to push.");
        var push = CardTravel.GitAs(repo, remote, account, cli, "push", "--porcelain", remote, $"refs/heads/{Branch}:refs/heads/{Branch}");
        var said = target.Note.Length > 0 ? target.Note + " " : "";
        return push.Code == 0
            ? new(true, $"{said}Pushed the darg branch to {remote}.")
            : new(false, $"{said}Couldn't push the darg branch to {remote}: {CardTravel.FirstLine(push.Output)}");
    }

    public static string? UrlFor(string originUrl)
    {
        var url = originUrl.Trim().TrimEnd('/');
        var cut = url.LastIndexOfAny(['/', ':']);
        if (cut < 0 || cut == url.Length - 1) return null;
        var last = url[(cut + 1)..];
        var git = last.EndsWith(".git", StringComparison.OrdinalIgnoreCase) ? last[^4..] : "";
        return url[..(cut + 1)] + last[..^git.Length] + Suffix + git;
    }

    static Target Public(string repo, string? account, string originUrl, string owner, string name, RemoteConfig config, DateTime? now, IHubCli cli, bool make = true, TimeProvider? clock = null)
    {
        if (OnOrigin(repo, account, cli))
            return new(null, $"{owner}/{name} is public now and its darg branch is on origin, so Darg has stopped pushing it: "
                + $"move the branch to the private {owner}/{name}{Suffix} and delete origin's darg branch.");
        if (config.Remotes.Contains(Name))
        {
            var url = config.Urls.GetValueOrDefault(Name, "");
            if (GitHub.ParseRemote(url) is not { } d)
                return new(null, $"{owner}/{name} is public and Darg can't tell whether its {Name} remote ({Host(url)}) is private, so its darg branch is committed here only.");
            return GitHub.Visibility(d.Owner, d.Name, account, cli, now, clock) switch
            {
                RepoVisibility.Private => new(Name, ""),
                RepoVisibility.Public => new(null, $"{owner}/{name} is public and so is {d.Owner}/{d.Name}, its {Name} remote, so its darg branch is committed here only."),
                _ => new(null, $"{owner}/{name} is public and Darg couldn't read whether {d.Owner}/{d.Name}, its {Name} remote, is private as {AccountName(account)}, so its darg branch is committed here only."),
            };
        }
        var darg = name + Suffix;
        var made = false;
        switch (GitHub.Visibility(owner, darg, account, cli, now, clock))
        {
            case RepoVisibility.Private: break;
            case RepoVisibility.Public:
                return new(null, $"{owner}/{name} is public and {owner}/{darg} is public too, so Darg pushes its darg branch nowhere: make {owner}/{darg} private.");
            case RepoVisibility.Missing when !make:
                return new(Name, $"Makes the private {owner}/{darg} for the darg branch.");
            case RepoVisibility.Missing:
                var (code, said) = GitHub.Run(cli, null, GitHub.Token(account, cli), "gh", "repo", "create", $"{owner}/{darg}", "--private",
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

    static bool OnOrigin(string repo, string? account, IHubCli cli)
    {
        var asked = CardTravel.GitAs(repo, "origin", account, cli, "ls-remote", "--heads", "origin", $"refs/heads/{Branch}");
        if (asked.Code == 0) return asked.Output.Trim().Length > 0;
        return CardTravel.Git(repo, "rev-parse", "--verify", "--quiet", $"refs/remotes/origin/{Branch}").Code == 0;
    }

    sealed record RemoteConfig(string[] Remotes, Dictionary<string, string> Urls, List<(string Base, string Prefix)> InsteadOf)
    {
        public static RemoteConfig Read(string repo)
        {
            var said = CardTravel.Git(repo, "config", "-z", "--get-regexp", @"^(remote|url)\.").Output;
            var remotes = new List<string>();
            var urls = new Dictionary<string, string>(StringComparer.Ordinal);
            var insteadOf = new List<(string, string)>();
            foreach (var entry in said.Split('\0', StringSplitOptions.RemoveEmptyEntries))
            {
                var nl = entry.IndexOf('\n');
                var key = (nl < 0 ? entry : entry[..nl]).Trim('\n', '\r');
                var value = nl < 0 ? "" : entry[(nl + 1)..];
                var dot = key.LastIndexOf('.');
                if (dot <= 0) continue;
                var variable = key[(dot + 1)..];
                if (key.StartsWith("remote.", StringComparison.OrdinalIgnoreCase) && dot > "remote.".Length)
                {
                    var name = key["remote.".Length..dot];
                    if (!remotes.Contains(name)) remotes.Add(name);
                    if (variable.Equals("url", StringComparison.OrdinalIgnoreCase)) urls.TryAdd(name, value.Trim());
                }
                else if (key.StartsWith("url.", StringComparison.OrdinalIgnoreCase) && dot > "url.".Length
                    && variable.Equals("insteadof", StringComparison.OrdinalIgnoreCase))
                    insteadOf.Add((key["url.".Length..dot], value));
            }
            return new([.. remotes], urls, insteadOf);
        }

        public string Rewrite(string url)
        {
            var best = InsteadOf.Where(r => r.Prefix.Length > 0 && url.StartsWith(r.Prefix, StringComparison.Ordinal))
                .OrderByDescending(r => r.Prefix.Length).FirstOrDefault();
            return best.Prefix is null ? url : best.Base + url[best.Prefix.Length..];
        }
    }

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
