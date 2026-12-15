namespace Darg.Core.Projects;

/// <summary>What an agent may do with git in a folder: commit and push freely, commit only, ask first, or not touch it.</summary>
public enum CommitRule { Push, Commit, Ask, Never }

/// <summary>Commit and push rules per folder (WOR-0039): one repo's are not another's. Darg's own repo is
/// committed and pushed freely while the live site needs Philip's OK each time, so one line for every agent
/// ("Never commit or push") was wrong for both. A project's <see cref="ProjectConfig.Commits"/> maps a folder
/// (a repo, or the vault its boards live in) to a rule; the rule for a folder is the nearest one at or above it.
/// In project.json (PRO-0003) a folder is named so it reads the same on every machine: a repo's folder name, <c>docs</c> or
/// <c>boards</c>, optionally with a path inside it; instance.json's full paths still work and are converted on a split.</summary>
public static class Commits
{
    /// <summary>A rule's name as instance.json and the Setup box write it.</summary>
    public static string Name(CommitRule r) => r.ToString().ToLowerInvariant();

    public static CommitRule? Parse(string? s) =>
        Enum.TryParse<CommitRule>(s?.Trim(), ignoreCase: true, out var r) && Enum.IsDefined(r) && !int.TryParse(s, out _) ? r : null;

    /// <summary>The key for the project's docs folder in a portable rule (PRO-0003).</summary>
    public const string DocsKey = "docs";
    /// <summary>The key for the project's boards folder in a portable rule (PRO-0003).</summary>
    public const string BoardsKey = "boards";

    /// <summary>The rule for a folder: the deepest folder in the project's rules that holds it, or null when none does.
    /// A rule's key is resolved against this machine's paths first (<see cref="Resolve"/>), so a project.json written on
    /// another machine names the same folders here.</summary>
    public static CommitRule? For(ProjectConfig p, string? folder)
    {
        if (p.Commits is not { Count: > 0 } || string.IsNullOrWhiteSpace(folder)) return null;
        var target = Norm(folder);
        return p.Commits
            .Select(kv => (Folder: Resolve(p, kv.Key) is { } f ? Norm(f) : null, Rule: Parse(kv.Value)))
            .Where(x => x.Folder is not null && x.Rule is not null
                && (target == x.Folder || target.StartsWith(x.Folder + "/", StringComparison.OrdinalIgnoreCase)))
            .OrderByDescending(x => x.Folder!.Length)
            .Select(x => x.Rule).FirstOrDefault();
    }

    /// <summary>The folder on this machine a rule's key names (PRO-0003): a full path is itself (instance.json's keys, and a
    /// key that couldn't be made portable); <c>docs</c> and <c>boards</c> are the project's docs and boards folders; anything
    /// else is a repo's folder name. Any of the three may go on to a folder inside it (<c>Site/public</c>). Null when it names
    /// nothing the project has (a repo it doesn't list, docs or boards it hasn't set).</summary>
    public static string? Resolve(ProjectConfig p, string key)
    {
        key = key.Trim();
        if (key.Length == 0) return null;
        if (Path.IsPathRooted(key)) return key;
        var parts = key.Replace('\\', '/').Trim('/').Split('/', 2);
        var head = parts[0];
        var root =
            string.Equals(head, DocsKey, StringComparison.OrdinalIgnoreCase) ? p.Docs
            : string.Equals(head, BoardsKey, StringComparison.OrdinalIgnoreCase) ? p.Boards
            : p.Repos.FirstOrDefault(r => !string.IsNullOrWhiteSpace(r)
                && string.Equals(ProjectConfig.RepoName(r), head, StringComparison.OrdinalIgnoreCase));
        if (string.IsNullOrWhiteSpace(root)) return null;
        return parts.Length > 1 && parts[1].Length > 0 ? Path.Combine(root, parts[1]) : root;
    }

    /// <summary>A rule's key as project.json keeps it (PRO-0003): a full path becomes the name of the deepest of the project's
    /// repos, docs and boards folders holding it (<c>docs</c>, <c>boards</c> or the repo's folder name), plus the rest of the
    /// path under it, so it reads the same on a machine with other paths. Null for a path none of them holds; a key that is
    /// already a name comes back as it is.</summary>
    public static string? Portable(ProjectConfig p, string key)
    {
        key = key.Trim();
        if (!Path.IsPathRooted(key)) return key;
        var target = Norm(key);
        var roots = new List<(string Name, string Folder)>();
        if (!string.IsNullOrWhiteSpace(p.Docs)) roots.Add((DocsKey, Norm(p.Docs)));
        if (!string.IsNullOrWhiteSpace(p.Boards)) roots.Add((BoardsKey, Norm(p.Boards)));
        // a repo whose folder is named docs or boards can't be named so (those words mean the project's folders): its rule
        // stays a full path
        foreach (var r in p.Repos.Where(r => !string.IsNullOrWhiteSpace(r)))
            if (ProjectConfig.RepoName(r) is var name && !IsReserved(name)) roots.Add((name, Norm(r)));
        // deepest first; on a tie docs and boards go before a repo, as Resolve reads them first (OrderBy is stable)
        foreach (var (name, folder) in roots.OrderByDescending(x => x.Folder.Length))
        {
            if (target == folder) return name;
            if (target.StartsWith(folder + "/", StringComparison.Ordinal))
                return name + "/" + Slashed(key)[(folder.Length + 1)..];
        }
        return null;
    }

    /// <summary>What a project's rules become in project.json (PRO-0003): each full-path key made a name where one holds it
    /// (<see cref="Portable"/>); one that can't be is kept as written, so no rule is lost, and <see cref="Unmatched"/> lists it.</summary>
    public static Dictionary<string, string> ForFile(ProjectConfig p)
    {
        var rules = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        foreach (var (key, rule) in p.Commits ?? [])
        {
            var k = Portable(p, key) ?? key;
            // a path and a name for the same folder: the name's rule, as typed in that form, wins
            if (!rules.ContainsKey(k) || !Path.IsPathRooted(key.Trim())) rules[k] = rule;
        }
        return rules;
    }

    /// <summary>The rules' keys that name no folder of the project as a portable key would: a name for no repo, docs or boards
    /// folder it has here, or a full path none of those holds. Each is kept as written; this is the list to show.</summary>
    public static List<string> Unmatched(ProjectConfig p) =>
        (p.Commits ?? []).Keys.Where(k => Path.IsPathRooted(k.Trim()) ? Portable(p, k) is null : Resolve(p, k) is null).ToList();

    static bool IsReserved(string name) =>
        string.Equals(name, DocsKey, StringComparison.OrdinalIgnoreCase) || string.Equals(name, BoardsKey, StringComparison.OrdinalIgnoreCase);

    /// <summary>A path with forward slashes and no trailing one, in its own case.</summary>
    static string Slashed(string folder)
    {
        try { folder = Path.GetFullPath(folder); } catch (Exception swallowed) when (swallowed is System.ArgumentException or System.NotSupportedException or System.IO.IOException or System.UnauthorizedAccessException) { }
        return folder.Replace('\\', '/').TrimEnd('/');
    }

    static string Norm(string folder)
    {
        try { folder = Path.GetFullPath(folder); } catch (Exception swallowed) when (swallowed is System.ArgumentException or System.NotSupportedException or System.IO.IOException or System.UnauthorizedAccessException) { }
        return folder.Replace('\\', '/').TrimEnd('/').ToLowerInvariant();
    }

    /// <summary>The rule as an instruction to an agent, for the work in <paramref name="folder"/>.</summary>
    public static string Describe(CommitRule rule, string folder) => rule switch
    {
        CommitRule.Push => $"In {folder}, commit your work and push it without asking.",
        CommitRule.Commit => $"In {folder}, commit your work without asking, but never push.",
        CommitRule.Ask => $"In {folder}, ask with AskUserQuestion before each commit and each push, saying what it holds; do neither without a yes.",
        _ => $"In {folder}, never commit or push.",
    };

    /// <summary>Every rule a project sets, one instruction each, deepest folder last so it reads as the exception. Each names
    /// the folder its key resolves to here (<see cref="Resolve"/>; a full-path key as written); a key naming nothing here is
    /// left out.</summary>
    public static IEnumerable<string> Describe(ProjectConfig p) =>
        (p.Commits ?? []).Select(kv => (Folder: Path.IsPathRooted(kv.Key.Trim()) ? kv.Key
                : Resolve(p, kv.Key) is { } f ? Slashed(f) : null, Rule: Parse(kv.Value)))
            .Where(x => x.Folder is not null && x.Rule is not null)
            .OrderBy(x => Norm(x.Folder!).Length).Select(x => Describe(x.Rule!.Value, x.Folder!));

    /// <summary>The Setup box's text: "rule folder" per line (rule first, so a drive letter's colon needs no escaping).</summary>
    public static string Render(Dictionary<string, string>? commits) =>
        string.Join(Environment.NewLine, (commits ?? []).Select(kv => $"{(Parse(kv.Value) is { } r ? Name(r) : kv.Value)} {kv.Key}"));

    /// <summary>The Setup box back into rules. A line that doesn't start with a rule is taken as a folder with
    /// rule "ask", the safe reading of a typo or a forgotten rule; a rule with no folder is dropped.</summary>
    public static Dictionary<string, string>? ParseText(string text)
    {
        var map = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        foreach (var line in text.Split('\n', StringSplitOptions.TrimEntries | StringSplitOptions.RemoveEmptyEntries))
        {
            var sp = line.IndexOfAny([' ', '\t']);
            var rule = Parse(sp > 0 ? line[..sp] : line);
            if (rule is null) map[line] = Name(CommitRule.Ask);
            else if (sp > 0) map[line[(sp + 1)..].Trim()] = Name(rule.Value);
        }
        return map.Count > 0 ? map : null;
    }
}
