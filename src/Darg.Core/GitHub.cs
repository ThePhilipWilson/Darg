using System.Collections.Concurrent;
using System.Diagnostics;
using System.Text;
using System.Text.Json.Nodes;
using System.Text.RegularExpressions;
using Darg.Core.Platform;

namespace Darg.Core.Git;

/// <summary>A pull request or issue (a GitLab merge request too). The init-only parts come from GitHub's
/// GraphQL list and stay empty where a source doesn't give them.</summary>
public sealed record HubItem(int Number, string Title, string Author, string Url, DateTime Updated, IReadOnlyList<string> Labels, string Body)
{
    public bool Draft { get; init; }
    /// <summary>The checks on its newest commit: SUCCESS, FAILURE, PENDING, ERROR, EXPECTED, or "" for none.</summary>
    public string Checks { get; init; } = "";
    /// <summary>APPROVED, CHANGES_REQUESTED, REVIEW_REQUIRED, or "".</summary>
    public string Review { get; init; } = "";
    public string Head { get; init; } = "";
    public string Base { get; init; } = "";
    public int Additions { get; init; }
    public int Deletions { get; init; }
    public int Comments { get; init; }
    public IReadOnlyList<string> Assignees { get; init; } = [];
}

public sealed record HubRun(string Name, string Branch, string Status, string Conclusion, string Url, DateTime Updated)
{
    /// <summary>One word for the run: running, success, failure, cancelled…</summary>
    public string State => Status == "completed" ? (Conclusion.Length > 0 ? Conclusion : "done") : Status;
    public long Id { get; init; }
    /// <summary>What GitHub titles the run with: the commit's or PR's headline.</summary>
    public string Title { get; init; } = "";
    public string Event { get; init; } = "";
    public int Number { get; init; }
    public DateTime Started { get; init; }
    public string Sha { get; init; } = "";
    /// <summary>How long it ran (to now while it still runs); zero when unknown.</summary>
    public TimeSpan Took => Started == default || Updated == DateTime.MinValue ? TimeSpan.Zero
        : (Status == "completed" ? Updated : DateTime.UtcNow) - Started;
}

public sealed record HubCommit(string Sha, string Message, string Author, DateTime Date, string Checks, string Url)
{
    public string Short => Sha.Length > 7 ? Sha[..7] : Sha;
    public string Headline => Message.Split('\n')[0];
}
public sealed record HubBranch(string Name, HubCommit? Tip, int Pull, bool Default);
public sealed record HubAsset(string Name, long Size, int Downloads, string Url);
public sealed record HubRelease(string Tag, string Name, string Author, DateTime Date, bool Draft, bool Prerelease, string Body, string Url, IReadOnlyList<HubAsset> Assets);
/// <summary>A notification thread on the repo. <see cref="Subject"/> is the API address of what it's about
/// (a pull or issue), empty for a CI run's.</summary>
public sealed record HubNotice(string Id, string Title, string Type, string Reason, DateTime Updated, bool Unread, string Subject)
{
    /// <summary>The pull request or issue number the notice is about, when it's one.</summary>
    public int Number => Regex.Match(Subject, @"/(?:pulls|issues)/(\d+)$") is { Success: true } m ? int.Parse(m.Groups[1].Value) : 0;
}

public sealed record HubRepo(string Owner, string Name, IReadOnlyList<HubItem> Pulls, IReadOnlyList<HubItem> Issues, IReadOnlyList<HubRun> Runs, string Error)
{
    public string Full => $"{Owner}/{Name}";
    /// <summary>The repo's folder here.</summary>
    public string Folder { get; init; } = "";
    public bool IsGitLab { get; init; }
    public string Description { get; init; } = "";
    public string Url { get; init; } = "";
    public bool Private { get; init; }
    public string DefaultBranch { get; init; } = "";
    /// <summary>All open, where the lists hold only the newest.</summary>
    public int PullCount { get; init; }
    public int IssueCount { get; init; }
    public int BranchCount { get; init; }
    public int ReleaseCount { get; init; }
    public IReadOnlyList<HubCommit> Commits { get; init; } = [];
    public IReadOnlyList<HubBranch> Branches { get; init; } = [];
    public IReadOnlyList<HubRelease> Releases { get; init; } = [];
    public IReadOnlyList<HubNotice> Notices { get; init; } = [];
}

/// <summary>GitHub for a project, through the gh CLI. Each project names the gh account it signs in as
/// (work, home, game): that account's token is passed to gh for the call only, so the person's active gh
/// account is never switched and accounts never mix. Reads, apart from marking a notification read.
/// GH_PATH names another gh (the integration tests' fake).</summary>
public static class GitHub
{
    static readonly ConcurrentDictionary<string, string> Tokens = new(StringComparer.OrdinalIgnoreCase);

    /// <summary>owner/name from a repo's origin, when it's on github.com (ssh or https form).</summary>
    public static (string Owner, string Name)? ParseRemote(string url)
    {
        var m = Regex.Match(url.Trim(), @"github\.com(?:-[^:/\s]+)?[:/]+([^/\s]+)/([^/\s]+?)(?:\.git)?/?$", RegexOptions.IgnoreCase);
        return m.Success ? (m.Groups[1].Value, m.Groups[2].Value) : null;
    }

    public static (string Owner, string Name)? RepoOf(string repoPath)
    {
        var (code, output) = Run(repoPath, null, "git", "remote", "get-url", "origin");
        return code == 0 ? ParseRemote(output) : null;
    }

    /// <summary>One GraphQL call for everything listed but runs and notifications. Pull requests and issues carry
    /// their body, which a card made from one is given.</summary>
    public const string RepoQuery = """
        query($owner:String!,$name:String!){repository(owner:$owner,name:$name){
          description url isPrivate
          defaultBranchRef{ name target{ ... on Commit{ history(first:30){ nodes{ oid messageHeadline messageBody committedDate url author{ name user{login} } statusCheckRollup{state} } } } } }
          pullRequests(states:OPEN,first:30,orderBy:{field:UPDATED_AT,direction:DESC}){ totalCount nodes{ number title url body isDraft updatedAt headRefName baseRefName additions deletions reviewDecision author{login} labels(first:10){nodes{name}} comments{totalCount} assignees(first:5){nodes{login}} commits(last:1){nodes{commit{statusCheckRollup{state}}}} } }
          issues(states:OPEN,first:50,orderBy:{field:UPDATED_AT,direction:DESC}){ totalCount nodes{ number title url body updatedAt author{login} labels(first:10){nodes{name}} comments{totalCount} assignees(first:5){nodes{login}} } }
          releases(first:20,orderBy:{field:CREATED_AT,direction:DESC}){ totalCount nodes{ tagName name url isDraft isPrerelease publishedAt createdAt author{login} description releaseAssets(first:30){nodes{name downloadCount size downloadUrl}} } }
          refs(refPrefix:"refs/heads/",first:50,orderBy:{field:TAG_COMMIT_DATE,direction:DESC}){ totalCount nodes{ name target{ ... on Commit{ oid messageHeadline messageBody committedDate url author{name user{login}} statusCheckRollup{state} } } associatedPullRequests(first:1,states:OPEN){nodes{number}} } }
        }}
        """;

    public static HubRepo Load(string repoPath, string? account)
    {
        var repo = RepoOf(repoPath);
        if (repo is null)
        {
            // not GitHub: GitLab, if the origin is there
            var (code, origin) = Run(repoPath, null, "git", "remote", "get-url", "origin");
            if (code == 0 && GitLab.ParseRemote(origin) is { } lab) return GitLab.Load(repoPath, lab.Host, lab.Path) with { Folder = repoPath, IsGitLab = true };
            return new HubRepo("", Path.GetFileName(repoPath), [], [], [], "Its origin isn't on GitHub or GitLab.") { Folder = repoPath };
        }
        var (owner, name) = repo.Value;
        var gh = Gh.For(account);
        if (gh is null) return new HubRepo(owner, name, [], [], [], $"gh has no login for {account}: run gh auth login and pick that account.") { Folder = repoPath };
        var graph = gh.Graph(RepoQuery, ("owner", owner), ("name", name));
        var runs = gh.Get($"repos/{owner}/{name}/actions/runs?per_page=30")?["workflow_runs"] as JsonArray ?? [];
        // no & in a path: a gh that is a .cmd (the tests' fake) would have cmd split the line there
        var notices = gh.Get($"repos/{owner}/{name}/notifications?all=true", quiet: true) as JsonArray ?? [];
        return Parse(owner, name, graph?["repository"], runs, notices, gh.Error) with { Folder = repoPath };
    }

    /// <summary>The repo from the GraphQL answer's repository, the runs endpoint's workflow_runs and the
    /// notifications list (unread first).</summary>
    public static HubRepo Parse(string owner, string name, JsonNode? r, JsonArray runs, JsonArray notices, string error)
    {
        var pulls = Nodes(r?["pullRequests"]).Select(GraphItem).ToList();
        var issues = Nodes(r?["issues"]).Select(GraphItem).ToList();
        var def = (string?)r?["defaultBranchRef"]?["name"] ?? "";
        var commits = Nodes(r?["defaultBranchRef"]?["target"]?["history"]).Select(Commit).ToList();
        var branches = Nodes(r?["refs"]).Select(b => new HubBranch((string?)b?["name"] ?? "", b?["target"] is JsonObject t ? Commit(t) : null,
            (int?)Nodes(b?["associatedPullRequests"]).FirstOrDefault()?["number"] ?? 0, (string?)b?["name"] == def))
            .OrderByDescending(b => b.Default).ThenByDescending(b => b.Tip?.Date).ToList();
        var releases = Nodes(r?["releases"]).Select(n => new HubRelease((string?)n?["tagName"] ?? "", (string?)n?["name"] ?? "", (string?)n?["author"]?["login"] ?? "",
            Date(n?["publishedAt"]) is var p && p != DateTime.MinValue ? p : Date(n?["createdAt"]), (bool?)n?["isDraft"] ?? false, (bool?)n?["isPrerelease"] ?? false,
            (string?)n?["description"] ?? "", (string?)n?["url"] ?? "",
            Nodes(n?["releaseAssets"]).Select(a => new HubAsset((string?)a?["name"] ?? "", (long?)a?["size"] ?? 0, (int?)a?["downloadCount"] ?? 0, (string?)a?["downloadUrl"] ?? "")).ToList())).ToList();
        return new HubRepo(owner, name, pulls, issues, runs.Select(RunOf).ToList(), error)
        {
            Description = (string?)r?["description"] ?? "",
            Url = (string?)r?["url"] ?? $"https://github.com/{owner}/{name}",
            Private = (bool?)r?["isPrivate"] ?? false,
            DefaultBranch = def,
            PullCount = (int?)r?["pullRequests"]?["totalCount"] ?? pulls.Count,
            IssueCount = (int?)r?["issues"]?["totalCount"] ?? issues.Count,
            BranchCount = (int?)r?["refs"]?["totalCount"] ?? branches.Count,
            ReleaseCount = (int?)r?["releases"]?["totalCount"] ?? releases.Count,
            Commits = commits, Branches = branches, Releases = releases,
            Notices = notices.Select(n => new HubNotice((string?)n?["id"] ?? "", (string?)n?["subject"]?["title"] ?? "", (string?)n?["subject"]?["type"] ?? "",
                    (string?)n?["reason"] ?? "", Date(n?["updated_at"]), (bool?)n?["unread"] ?? false, (string?)n?["subject"]?["url"] ?? ""))
                .OrderByDescending(n => n.Unread).ThenByDescending(n => n.Updated).ToList(),
        };
    }

    internal static IEnumerable<JsonNode?> Nodes(JsonNode? connection) => connection?["nodes"] as JsonArray ?? [];

    /// <summary>A pull request or issue from the GraphQL list.</summary>
    public static HubItem GraphItem(JsonNode? n) => new(
        (int?)n?["number"] ?? 0, (string?)n?["title"] ?? "", (string?)n?["author"]?["login"] ?? "", (string?)n?["url"] ?? "",
        Date(n?["updatedAt"]), Nodes(n?["labels"]).Select(l => (string?)l?["name"]).OfType<string>().ToList(), (string?)n?["body"] ?? "")
    {
        Draft = (bool?)n?["isDraft"] ?? false,
        Checks = (string?)Nodes(n?["commits"]).FirstOrDefault()?["commit"]?["statusCheckRollup"]?["state"] ?? "",
        Review = (string?)n?["reviewDecision"] ?? "",
        Head = (string?)n?["headRefName"] ?? "", Base = (string?)n?["baseRefName"] ?? "",
        Additions = (int?)n?["additions"] ?? 0, Deletions = (int?)n?["deletions"] ?? 0,
        Comments = (int?)n?["comments"]?["totalCount"] ?? 0,
        Assignees = Nodes(n?["assignees"]).Select(a => (string?)a?["login"]).OfType<string>().ToList(),
    };

    /// <summary>A pull request or issue from the REST API.</summary>
    public static HubItem Item(JsonNode? n) => new(
        (int?)n?["number"] ?? 0, (string?)n?["title"] ?? "", (string?)n?["user"]?["login"] ?? "", (string?)n?["html_url"] ?? "",
        Date(n?["updated_at"]), (n?["labels"] as JsonArray ?? []).Select(l => (string?)l?["name"]).OfType<string>().ToList(),
        (string?)n?["body"] ?? "");

    public static HubCommit Commit(JsonNode? c)
    {
        var head = (string?)c?["messageHeadline"] ?? "";
        var body = (string?)c?["messageBody"] ?? "";
        return new HubCommit((string?)c?["oid"] ?? "", body.Length > 0 ? head + "\n\n" + body : head,
            (string?)c?["author"]?["user"]?["login"] ?? (string?)c?["author"]?["name"] ?? "", Date(c?["committedDate"]),
            (string?)c?["statusCheckRollup"]?["state"] ?? "", (string?)c?["url"] ?? "");
    }

    /// <summary>A workflow run from the REST API.</summary>
    public static HubRun RunOf(JsonNode? r) => new(
        (string?)r?["name"] ?? "", (string?)r?["head_branch"] ?? "", (string?)r?["status"] ?? "", (string?)r?["conclusion"] ?? "",
        (string?)r?["html_url"] ?? "", Date(r?["updated_at"]))
    {
        Id = (long?)r?["id"] ?? 0, Title = (string?)r?["display_title"] ?? "", Event = (string?)r?["event"] ?? "",
        Number = (int?)r?["run_number"] ?? 0, Started = Date(r?["run_started_at"]) is var s && s != DateTime.MinValue ? s : default,
        Sha = (string?)r?["head_sha"] ?? "",
    };

    /// <summary>A date from the API as UTC (MinValue when missing).</summary>
    internal static DateTime Date(JsonNode? n) =>
        DateTime.TryParse((string?)n, null, System.Globalization.DateTimeStyles.AdjustToUniversal | System.Globalization.DateTimeStyles.AssumeUniversal, out var d)
            ? DateTime.SpecifyKind(d, DateTimeKind.Utc) : DateTime.MinValue;

    /// <summary>Mark a notification thread read. Null when it worked, else what gh said.</summary>
    public static string? MarkRead(string? account, string threadId)
    {
        if (Gh.For(account) is not { } gh) return $"gh has no login for {account}.";
        gh.Call("api", "-X", "PATCH", $"notifications/threads/{threadId}");
        return gh.Error.Length > 0 ? gh.Error : null;
    }

    /// <summary>The account's token (<c>gh auth token --user</c>, kept for the run), for a git call to sign in with; null
    /// with no account named or no login for it.</summary>
    /// <summary>The account's gh token, kept once read. A read that found none isn't kept (WOR-0338): a <c>gh auth token</c>
    /// that failed once on a loaded machine read as "no login" until Darg restarted.</summary>
    internal static string? Token(string? account)
    {
        if (account is not { Length: > 0 }) return null;
        if (Tokens.TryGetValue(account, out var kept)) return kept;
        return TokenFor(account) is { } token ? Tokens[account] = token : null;
    }

    static string? TokenFor(string account)
    {
        var (code, output) = RunTillItRuns(null, null, "gh", "auth", "token", "--user", account);
        return code == 0 && output.Trim().Length > 0 ? output.Trim() : null;
    }

    /// <summary>A gh that never answered (WOR-0382): ended with an exit code outside 0 to 255 having said nothing, as Windows'
    /// 0xC0000142 when it can't start a process on a machine short of memory, or killed at <see cref="Run"/>'s 30 s. Its
    /// "failure" says nothing about the repo or the login.</summary>
    internal static bool NeverAnswered((int Code, string Output) r) =>
        (r.Code == -1 && r.Output == TimedOut) || ((r.Code < 0 || r.Code > 255) && r.Output.Trim().Length == 0);

    /// <summary>How many more times a read gh <see cref="NeverAnswered"/> is run, <see cref="NeverAnsweredPause"/> apart, and
    /// within <see cref="NeverAnsweredFor"/> of the first start.</summary>
    public const int NeverAnsweredTries = 4;
    public static readonly TimeSpan NeverAnsweredPause = TimeSpan.FromSeconds(1);
    public static readonly TimeSpan NeverAnsweredFor = TimeSpan.FromSeconds(45);

    /// <summary><see cref="Run"/> for a read, run again while gh <see cref="NeverAnswered"/>: a read is safe to run twice, and
    /// a gh that died before running, or hung on a loaded machine, was taken for gh's answer (WOR-0382: the visibility retry
    /// test got no remote once in ten loaded runs, its one scripted failure followed by gh calls that never ran).</summary>
    internal static (int Code, string Output) RunTillItRuns(string? cwd, string? token, string exe, params string[] args)
    {
        var started = DateTime.UtcNow;
        var r = Run(cwd, token, exe, args);
        for (var i = 0; i < NeverAnsweredTries && NeverAnswered(r) && DateTime.UtcNow - started < NeverAnsweredFor; i++)
        {
            Thread.Sleep(NeverAnsweredPause);
            r = Run(cwd, token, exe, args);
        }
        return r;
    }

    const string TimedOut = "timed out";

    /// <summary>Clones <paramref name="url"/> into <paramref name="target"/> with <c>gh repo clone</c> (PER-0004), signed in as
    /// <paramref name="account"/>: its token (<c>gh auth token --user</c>) goes in <c>GH_TOKEN</c> for this call only, so gh's
    /// active account is never switched. A remote that isn't on github.com is cloned with git instead
    /// (<see cref="Repo.Clone"/>, which signs in the same way). Refused before anything runs for a target that is there and not
    /// empty; a failed clone leaves nothing behind. Blocking: call it off the UI thread. Null when it cloned, else what went
    /// wrong in gh's own words (the caller says which account it tried).</summary>
    public static string? Clone(string url, string target, string? account, TimeSpan wait, IFileStore files)
    {
        if (string.IsNullOrWhiteSpace(url)) return "There is no remote to clone it from.";
        if (ParseRemote(url) is not { } repo) return Repo.Clone(url, target, account, wait);
        string? token = null;
        if (account is { Length: > 0 } && (token = Token(account)) is null) return $"gh has no login for {account}, so nothing was cloned as it.";
        target = Path.GetFullPath(target).TrimEnd('\\', '/');
        var parent = Path.GetDirectoryName(target);
        if (parent is null || !files.DirectoryExists(parent)) return $"{parent ?? target} isn't there.";
        var existed = files.DirectoryExists(target) || files.Exists(target);
        if (files.Exists(target) || (files.DirectoryExists(target) && !files.IsEmpty(target)))
            return $"{target.Replace('\\', '/')} is already there, so nothing was cloned into it.";
        var (code, output) = RunWait(wait, parent, token, "gh", "repo", "clone", $"{repo.Owner}/{repo.Name}", target);
        if (code == 0 && Repo.IsGit(target)) return null;
        if (!existed) Repo.DeleteAll(target);
        var said = string.Join(Environment.NewLine, output.Split('\n', StringSplitOptions.TrimEntries | StringSplitOptions.RemoveEmptyEntries)
            .Where(l => !l.StartsWith("Cloning into ", StringComparison.Ordinal)));
        if (code == -1 && said == "timed out") said = $"gh took over {(int)wait.TotalMinutes} minutes.";
        if (said.Contains("Could not resolve to a Repository") || said.Contains("404"))
            said += " If the repo is private, set this project's GitHub account in Setup.";
        return said.Length > 0 ? said : $"gh repo clone ended with code {code}.";
    }

    /// <summary>The gh accounts this machine is logged in to (for Setup's choices).</summary>
    public static List<string> Accounts()
    {
        var (_, output) = Run(null, null, "gh", "auth", "status");
        return Regex.Matches(output, @"account (\S+)").Select(m => m.Groups[1].Value).Distinct().ToList();
    }

    /// <summary>gh calls as one account, keeping the first thing that went wrong.</summary>
    internal sealed class Gh
    {
        readonly string? _token;
        readonly string? _account;
        public string Error { get; private set; } = "";
        Gh(string? token, string? account) { _token = token; _account = account; }

        /// <summary>Null when the account is named but gh has no login for it.</summary>
        public static Gh? For(string? account)
        {
            var token = Token(account);
            return account is { Length: > 0 } && token is null ? null : new Gh(token, account);
        }

        public string? Call(params string[] args) => Call(false, args);

        string? Call(bool quiet, params string[] args)
        {
            var (code, output) = Run(null, _token, "gh", args);
            if (code == 0) return output;
            if (!quiet && Error.Length == 0)
            {
                var said = output.Trim().Split('\n')[0];
                // GitHub answers 404 (GraphQL: "Could not resolve to a Repository") for a private repo the account can't see, not 403
                Error = said.Contains("404") || said.Contains("Could not resolve to a Repository")
                    ? $"Not found as {_account ?? "gh's active account"}: if the repo is private, set this project's GitHub account in Setup." : said;
            }
            return null;
        }

        public JsonNode? Get(string path, bool quiet = false) => Parse(Call(quiet, "api", path));

        /// <summary>A REST path's text as it comes (a job's log).</summary>
        public string? Text(string path) => Call(true, "api", path);

        /// <summary>A GraphQL query's data. Variables go as strings (-f), numbers as -F.</summary>
        public JsonNode? Graph(string query, params (string Name, object Value)[] vars)
        {
            // one line: GraphQL doesn't mind, and a gh that is a .cmd (the tests' fake) would lose everything past a newline
            var args = new List<string> { "api", "graphql", "-f", "query=" + Regex.Replace(query, @"\s+", " ").Trim() };
            foreach (var (n, v) in vars) { args.Add(v is int ? "-F" : "-f"); args.Add($"{n}={v}"); }
            var output = Call(false, [.. args]);
            if (output is null) return null;
            var node = Parse(output);
            if (node?["errors"] is JsonArray { Count: > 0 } errs && Error.Length == 0) Error = (string?)errs[0]?["message"] ?? "GitHub refused the query.";
            return node?["data"];
        }

        static JsonNode? Parse(string? s)
        {
            if (s is null) return null;
            try { return JsonNode.Parse(s); } catch (System.Text.Json.JsonException) { return null; }
        }
    }

    static readonly ConcurrentDictionary<string, (RepoVisibility Seen, DateTime At)> Seen = new(StringComparer.OrdinalIgnoreCase);

    /// <summary>How long a repo's visibility is taken as read before it is read again.</summary>
    public static readonly TimeSpan VisibilityKept = TimeSpan.FromMinutes(10);

    /// <summary>Whether <paramref name="owner"/>/<paramref name="name"/> is private, as <paramref name="account"/> sees it
    /// (<c>gh repo view --json visibility</c> with its token), kept <see cref="VisibilityKept"/>. Missing when GitHub has no
    /// such repo the account can see (a private one it can't see answers the same); Unknown when gh has no login for the
    /// account or can't say. <paramref name="now"/> is the tests' clock.
    /// An Unknown is tried again after each of <see cref="VisibilityRetries"/> and never kept (WOR-0338): a gh that failed once,
    /// slow to start or out of memory on a loaded machine, answered Unknown, and keeping that for 10 minutes stopped every
    /// round's push for 10 minutes (and failed every sync test after it in that process).</summary>
    public static RepoVisibility Visibility(string owner, string name, string? account, DateTime? now = null)
    {
        var at = now ?? DateTime.UtcNow;
        var key = $"{owner}/{name}|{account}";
        if (Seen.TryGetValue(key, out var s) && at >= s.At && at - s.At < VisibilityKept) return s.Seen;
        var seen = ReadVisibility(owner, name, account);
        foreach (var pause in VisibilityRetries)
        {
            if (seen != RepoVisibility.Unknown) break;
            Thread.Sleep(pause);
            seen = ReadVisibility(owner, name, account);
        }
        if (seen == RepoVisibility.Unknown) Seen.TryRemove(key, out _);
        else Seen[key] = (seen, at);
        return seen;
    }

    /// <summary>The pauses before each further try of a visibility read gh couldn't answer.</summary>
    public static readonly TimeSpan[] VisibilityRetries = [TimeSpan.FromMilliseconds(500), TimeSpan.FromSeconds(2)];

    /// <summary>A visibility known without asking (a repo just made private), kept as a read would be.</summary>
    internal static void Saw(string owner, string name, string? account, RepoVisibility seen, DateTime? now = null) =>
        Seen[$"{owner}/{name}|{account}"] = (seen, now ?? DateTime.UtcNow);

    static RepoVisibility ReadVisibility(string owner, string name, string? account)
    {
        var token = Token(account);
        if (account is { Length: > 0 } && token is null) return RepoVisibility.Unknown;
        var (code, output) = RunTillItRuns(null, token, "gh", "repo", "view", $"{owner}/{name}", "--json", "visibility", "--jq", ".visibility");
        if (code != 0)
            return output.Contains("Could not resolve to a Repository", StringComparison.OrdinalIgnoreCase) ? RepoVisibility.Missing : RepoVisibility.Unknown;
        return output.Trim().ToUpperInvariant() switch
        {
            "PRIVATE" or "INTERNAL" => RepoVisibility.Private,
            "PUBLIC" => RepoVisibility.Public,
            _ => RepoVisibility.Unknown,
        };
    }

    sealed record GhStandIn(string Path, IReadOnlyDictionary<string, string> Env);
    static readonly AsyncLocal<GhStandIn?> StandIn = new();

    /// <summary>Run every gh call made from here on in this async flow with <paramref name="path"/> instead, given
    /// <paramref name="env"/> too: a unit test's fake (tools/perf/fake_gh.py). Unlike GH_PATH, the tests running beside it
    /// don't see it. Disposing puts back what was there.</summary>
    public static IDisposable UseGh(string path, IReadOnlyDictionary<string, string>? env = null)
    {
        var before = StandIn.Value;
        StandIn.Value = new GhStandIn(path, env ?? new Dictionary<string, string>());
        return new PutBack(() => StandIn.Value = before);
    }

    sealed class PutBack(Action undo) : IDisposable
    {
        public void Dispose() => undo();
    }

    internal static (int Code, string Output) Run(string? cwd, string? token, string exe, params string[] args) =>
        RunWait(TimeSpan.FromSeconds(30), cwd, token, exe, args);

    /// <summary><see cref="Run"/> ended (with whatever it started) after <paramref name="wait"/>, not 30 seconds.</summary>
    internal static (int Code, string Output) RunWait(TimeSpan wait, string? cwd, string? token, string exe, params string[] args)
    {
        var standIn = exe == "gh" ? StandIn.Value : null;
        if (standIn is not null) exe = standIn.Path;
        else if (exe == "gh" && Environment.GetEnvironmentVariable("GH_PATH") is { Length: > 0 } fake) exe = fake;
        var psi = new ProcessStartInfo(exe)
        {
            RedirectStandardOutput = true, RedirectStandardError = true, UseShellExecute = false, CreateNoWindow = true,
            StandardOutputEncoding = Encoding.UTF8, StandardErrorEncoding = Encoding.UTF8,
        };
        if (cwd is not null) psi.WorkingDirectory = cwd;
        foreach (var a in args) psi.ArgumentList.Add(a);
        if (token is not null) psi.Environment["GH_TOKEN"] = token;
        psi.Environment["GH_PROMPT_DISABLED"] = "1";
        if (standIn is not null) foreach (var (k, v) in standIn.Env) psi.Environment[k] = v;
        try
        {
            using var p = Process.Start(psi)!;
            var (output, err) = Pipes.ReadBoth(p, "gh"); // WOR-0331: on threads of their own, not the pool's
            if (!p.WaitForExit(wait)) { try { p.Kill(entireProcessTree: true); } catch (InvalidOperationException) { } return (-1, TimedOut); }
            return (p.ExitCode, p.ExitCode == 0 ? output.Result : err.Result + output.Result);
        }
        catch (System.ComponentModel.Win32Exception) { return (-1, $"{exe} isn't installed or isn't on PATH."); }
    }
}
