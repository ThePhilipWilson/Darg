using System.Globalization;
using System.Text;
using System.Text.RegularExpressions;
using Darg.Core.Git;

namespace Darg.Core.Boards;

public sealed record WeakeningFinding(string Kind, string File, string Detail)
{
    public override string ToString() => $"{Kind} ({File}): {Detail}";
}

public static class TestWeakening
{
    const int MaxDiffChars = 2_000_000;
    const int MaxListed = 20;
    static readonly TimeSpan GitTimeout = TimeSpan.FromSeconds(5);

    static readonly Regex DiffHeader = new(@"^diff --git a/.+ b/(?<p>.+)$", RegexOptions.Compiled);
    static readonly Regex TestPath = new(@"(^|/)(tests?|__tests__)/|Tests?\.\w+$|\.(test|spec)\.|(^|/)tools/test[^/]*\.ps1$", RegexOptions.Compiled | RegexOptions.IgnoreCase);
    static readonly Regex TestMark = new(@"\[\s*(Fact|Theory|AvaloniaFact|AvaloniaTheory|Test|TestCase|TestMethod|DataTestMethod|InlineData)\b|^\s*(async\s+)?def\s+test_|^\s*(it|test)\(\s*['""`]", RegexOptions.Compiled);
    static readonly Regex SkipMark = new(@"\bSkip\s*=|\[\s*Ignore\b|\bAssert\.Skip\b|\bSkip\.(If|Unless)\b|\b(xit|xdescribe|xtest)\b|\b(it|test|describe)\.skip\b|pytest\.mark\.skip|\bSet-ItResult\b.*-Skipped|\bIt\b.*\s-Skip\b", RegexOptions.Compiled);
    static readonly Regex AssertMark = new(@"\bAssert\w*\.\w+|\.Should\(|\bexpect\(|^\s*assert\s|\bShould\s+-", RegexOptions.Compiled);
    static readonly Regex TimeoutWord = new(@"timeout|time_out|deadline|wait|until|retr(y|ies)|attempts|delay", RegexOptions.Compiled | RegexOptions.IgnoreCase);
    static readonly Regex Number = new(@"\d+(\.\d+)?", RegexOptions.Compiled);
    static readonly Regex CountLine = new(@"^#\s*count\s+(?<r>\w+):\s*(?<n>\d+)", RegexOptions.Compiled);

    sealed class FileDiff(string path)
    {
        public string Path { get; } = path;
        public List<string> Removed { get; } = [];
        public List<string> Added { get; } = [];
        public List<(string Old, string New)> Pairs { get; } = [];
    }

    static List<FileDiff> Parse(string diff)
    {
        var files = new List<FileDiff>();
        FileDiff? cur = null;
        var inHunk = false;
        List<string> gone = [], came = [];

        void Close()
        {
            for (var i = 0; cur is not null && i < Math.Min(gone.Count, came.Count); i++) cur.Pairs.Add((gone[i], came[i]));
            gone = []; came = [];
        }

        foreach (var raw in diff.Replace("\r\n", "\n").Split('\n'))
        {
            if (DiffHeader.Match(raw) is { Success: true } h)
            {
                Close();
                cur = new FileDiff(h.Groups["p"].Value.Trim());
                files.Add(cur);
                inHunk = false;
                continue;
            }
            if (cur is null) continue;
            if (raw.StartsWith("@@", StringComparison.Ordinal)) { Close(); inHunk = true; continue; }
            if (!inHunk) continue;
            if (raw.StartsWith('-')) { if (came.Count > 0) Close(); gone.Add(raw[1..]); cur.Removed.Add(raw[1..]); }
            else if (raw.StartsWith('+')) { came.Add(raw[1..]); cur.Added.Add(raw[1..]); }
            else Close();
        }
        Close();
        return files;
    }

    static int Count(IEnumerable<string> lines, Regex r) => lines.Count(l => r.IsMatch(l));

    public static IReadOnlyList<WeakeningFinding> Find(string diff)
    {
        var found = new List<WeakeningFinding>();
        var files = Parse(diff);
        var tests = files.Where(f => TestPath.IsMatch(f.Path)).ToList();

        var lostTests = tests.Select(f => (f.Path, Net: Count(f.Removed, TestMark) - Count(f.Added, TestMark))).ToList();
        var lostTotal = lostTests.Sum(t => t.Net);
        if (lostTotal > 0)
            foreach (var (path, net) in lostTests.Where(t => t.Net > 0))
                found.Add(new("Tests removed", path, $"{net} fewer test attribute or data row{(net == 1 ? "" : "s")} than before ({lostTotal} fewer across the diff)"));

        foreach (var f in tests)
        {
            var skipped = Count(f.Added, SkipMark) - Count(f.Removed, SkipMark);
            if (skipped > 0) found.Add(new("Test skipped", f.Path, $"{skipped} skip or ignore marker{(skipped == 1 ? "" : "s")} added"));
        }

        foreach (var f in tests)
        {
            if (Count(f.Removed, TestMark) > Count(f.Added, TestMark)) continue;
            var lost = Count(f.Removed, AssertMark) - Count(f.Added, AssertMark);
            if (lost > 0) found.Add(new("Asserts removed", f.Path, $"{lost} fewer assertion{(lost == 1 ? "" : "s")} than before"));
        }

        foreach (var f in tests)
            foreach (var (was, now) in f.Pairs)
                if (Raised(was, now) is { } change)
                    found.Add(new("Timeout raised", f.Path, $"{change} in `{now.Trim()}`"));

        var raised = new SortedDictionary<string, int>(StringComparer.Ordinal);
        var where = new Dictionary<string, string>();
        foreach (var f in files.Where(f => f.Path.EndsWith(".editorconfig", StringComparison.Ordinal)))
        {
            foreach (var l in f.Added) if (CountLine.Match(l) is { Success: true } m) Bump(f.Path, m, 1);
            foreach (var l in f.Removed) if (CountLine.Match(l) is { Success: true } m) Bump(f.Path, m, -1);
        }
        foreach (var (rule, n) in raised.Where(r => r.Value > 0))
            found.Add(new("Baseline raised", where[rule], $"{rule} count up by {n}; the banned-call and static-hook baselines may only go down"));
        return found;

        void Bump(string path, Match m, int sign)
        {
            var rule = m.Groups["r"].Value;
            raised[rule] = raised.GetValueOrDefault(rule) + sign * int.Parse(m.Groups["n"].Value, CultureInfo.InvariantCulture);
            where.TryAdd(rule, path);
        }
    }

    static string? Raised(string was, string now)
    {
        if (!TimeoutWord.IsMatch(now) && !TimeoutWord.IsMatch(was)) return null;
        var a = Number.Matches(was);
        var b = Number.Matches(now);
        if (a.Count == 0 || a.Count != b.Count) return null;
        if (Number.Replace(was, "#").Trim() != Number.Replace(now, "#").Trim()) return null;
        for (var i = 0; i < a.Count; i++)
        {
            var x = double.Parse(a[i].Value, CultureInfo.InvariantCulture);
            var y = double.Parse(b[i].Value, CultureInfo.InvariantCulture);
            if (y > x) return $"{a[i].Value} became {b[i].Value}";
        }
        return null;
    }

    public static string Diff(GitClient git, string repo, string cardId, string branch)
    {
        var onBranch = git.Run(repo, GitTimeout, "rev-parse", "--verify", "--quiet", $"refs/heads/{branch}");
        if (onBranch.Ok)
        {
            var ahead = git.Run(repo, GitTimeout, "rev-list", "--count", $"HEAD..{branch}");
            if (ahead.Ok && int.TryParse(ahead.Output.Trim(), out var n) && n > 0)
            {
                var d = git.Run(repo, GitTimeout, "diff", "--no-color", "--no-ext-diff", "-U0", $"HEAD...{branch}");
                return d.Ok ? Cap(d.Output) : "";
            }
        }
        var log = git.Run(repo, GitTimeout, "log", "--no-merges", "-n", "200", "-i", "--fixed-strings", $"--grep={cardId}", "--format=%H%x09%s");
        if (!log.Ok) return "";
        var named = new Regex($@"(?<![A-Za-z0-9-]){Regex.Escape(cardId)}(?![0-9])", RegexOptions.IgnoreCase);
        var hashes = log.Output.Split('\n', StringSplitOptions.RemoveEmptyEntries)
            .Select(l => l.Split('\t', 2))
            .Where(p => p.Length == 2 && named.IsMatch(p[1]))
            .Select(p => p[0].Trim())
            .ToList();
        if (hashes.Count == 0) return "";
        var shown = git.Run(repo, GitTimeout, ["show", "--no-color", "--no-ext-diff", "-U0", "--format=", .. hashes]);
        return shown.Ok ? Cap(shown.Output) : "";
    }

    static string Cap(string s) => s.Length > MaxDiffChars ? s[..MaxDiffChars] : s;

    public static IReadOnlyList<WeakeningFinding> Read(GitClient git, string repo, string cardId, string branch) =>
        Find(Diff(git, repo, cardId, branch));

    public static string Section(IReadOnlyList<WeakeningFinding> findings)
    {
        if (findings.Count == 0) return "";
        var sb = new StringBuilder();
        sb.Append("Darg read this card's diff in code before starting you and found signs the tests may have been weakened to get green. ");
        sb.Append("Check each one against the card and the code: a weakening with no reason in the card is a failed QA, and the QA report must say what you decided about each. Found: ");
        sb.Append(string.Join("; ", findings.Take(MaxListed).Select(f => f.ToString())));
        sb.Append(findings.Count > MaxListed ? string.Create(CultureInfo.InvariantCulture, $"; and {findings.Count - MaxListed} more.") : ".");
        return Regex.Replace(sb.ToString(), @"[""<>&|\r\n]+", " ");
    }

    public static string ForStage(string prompt, bool checks, string section) =>
        checks && !string.IsNullOrWhiteSpace(section) ? prompt.TrimEnd() + Environment.NewLine + Environment.NewLine + section.Trim() : prompt;
}
