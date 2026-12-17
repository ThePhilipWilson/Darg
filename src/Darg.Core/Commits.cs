namespace Darg.Core.Projects;

public enum CommitRule { Push, Commit, Ask, Never }

public static class Commits
{
    public static string Name(CommitRule r) => r.ToString().ToLowerInvariant();

    public static CommitRule? Parse(string? s) =>
        Enum.TryParse<CommitRule>(s?.Trim(), ignoreCase: true, out var r) && Enum.IsDefined(r) && !int.TryParse(s, out _) ? r : null;

    public const string DocsKey = "docs";
    public const string BoardsKey = "boards";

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

    public static string? Portable(ProjectConfig p, string key)
    {
        key = key.Trim();
        if (!Path.IsPathRooted(key)) return key;
        var target = Norm(key);
        var roots = new List<(string Name, string Folder)>();
        if (!string.IsNullOrWhiteSpace(p.Docs)) roots.Add((DocsKey, Norm(p.Docs)));
        if (!string.IsNullOrWhiteSpace(p.Boards)) roots.Add((BoardsKey, Norm(p.Boards)));
        foreach (var r in p.Repos.Where(r => !string.IsNullOrWhiteSpace(r)))
            if (ProjectConfig.RepoName(r) is var name && !IsReserved(name)) roots.Add((name, Norm(r)));
        foreach (var (name, folder) in roots.OrderByDescending(x => x.Folder.Length))
        {
            if (target == folder) return name;
            if (target.StartsWith(folder + "/", StringComparison.Ordinal))
                return name + "/" + Slashed(key)[(folder.Length + 1)..];
        }
        return null;
    }

    public static Dictionary<string, string> ForFile(ProjectConfig p)
    {
        var rules = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        foreach (var (key, rule) in p.Commits ?? [])
        {
            var k = Portable(p, key) ?? key;
            if (!rules.ContainsKey(k) || !Path.IsPathRooted(key.Trim())) rules[k] = rule;
        }
        return rules;
    }

    public static List<string> Unmatched(ProjectConfig p) =>
        (p.Commits ?? []).Keys.Where(k => Path.IsPathRooted(k.Trim()) ? Portable(p, k) is null : Resolve(p, k) is null).ToList();

    static bool IsReserved(string name) =>
        string.Equals(name, DocsKey, StringComparison.OrdinalIgnoreCase) || string.Equals(name, BoardsKey, StringComparison.OrdinalIgnoreCase);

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

    public static string Describe(CommitRule rule, string folder) => rule switch
    {
        CommitRule.Push => $"In {folder}, commit your work and push it without asking.",
        CommitRule.Commit => $"In {folder}, commit your work without asking, but never push.",
        CommitRule.Ask => $"In {folder}, ask with AskUserQuestion before each commit and each push, saying what it holds; do neither without a yes.",
        _ => $"In {folder}, never commit or push.",
    };

    public static IEnumerable<string> Describe(ProjectConfig p) =>
        (p.Commits ?? []).Select(kv => (Folder: Path.IsPathRooted(kv.Key.Trim()) ? kv.Key
                : Resolve(p, kv.Key) is { } f ? Slashed(f) : null, Rule: Parse(kv.Value)))
            .Where(x => x.Folder is not null && x.Rule is not null)
            .OrderBy(x => Norm(x.Folder!).Length).Select(x => Describe(x.Rule!.Value, x.Folder!));

    public static string Render(Dictionary<string, string>? commits) =>
        string.Join(Environment.NewLine, (commits ?? []).Select(kv => $"{(Parse(kv.Value) is { } r ? Name(r) : kv.Value)} {kv.Key}"));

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
