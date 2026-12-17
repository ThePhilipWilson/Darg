using System.Text.RegularExpressions;

namespace Darg.Core.Tests;

public sealed class DocsTests
{
    static string Root()
    {
        var d = new DirectoryInfo(AppContext.BaseDirectory);
        while (d is not null && !File.Exists(Path.Combine(d.FullName, "Darg.sln"))) d = d.Parent;
        return d?.FullName ?? throw new InvalidOperationException("not run from inside the Darg repo");
    }

    static string Docs() => Path.Combine(Root(), "docs");

    static IEnumerable<string> CurrentDocs() => Directory.GetFiles(Docs(), "*.md")
        .Where(f => Path.GetFileName(f) is not ("PLAN.md" or "MORNING.md" or "PHONE-PLAN.md"));

    static string Source(string under, params string[] patterns)
    {
        string[] skip = ["bin", "obj", ".claude", ".shots", "docs", ".darg"];
        IEnumerable<string> Walk(string dir) => patterns.SelectMany(p => Directory.GetFiles(dir, p))
            .Concat(Directory.GetDirectories(dir).Where(d => !skip.Contains(Path.GetFileName(d))).SelectMany(Walk));
        return string.Concat(Walk(Path.Combine(Root(), under)).Select(File.ReadAllText));
    }

    [Fact]
    public void Every_button_label_the_docs_name_is_in_the_app()
    {
        var src = Source("src", "*.axaml", "*.cs");
        var label = new Regex(@"(?:🔔|✓|↩|🧪|▶|✦|📋|⧉|⟳|✎|✗|🎨) [A-Z][\w'-]*");
        var bad = CurrentDocs()
            .SelectMany(md => label.Matches(File.ReadAllText(md)).Select(m => (doc: Path.GetFileName(md), text: m.Value)))
            .Where(x => !src.Contains(x.text)).Select(x => $"{x.doc}: {x.text}").Distinct().ToList();
        Assert.True(bad.Count == 0, "labels the app doesn't show: " + string.Join(", ", bad));
    }

    [Fact]
    public void Every_environment_variable_the_docs_name_is_read_somewhere()
    {
        var src = Source("", "*.cs", "*.ps1", "*.csproj", "*.props", "*.targets", "*.py");
        var name = new Regex(@"\b(?:DARG|WORKBENCH)_[A-Z][A-Z_]*[A-Z]\b");
        var bad = CurrentDocs()
            .SelectMany(md => name.Matches(File.ReadAllText(md)).Select(m => (doc: Path.GetFileName(md), text: m.Value)))
            .Where(x => !(x.text.StartsWith("WORKBENCH_") ? src.Contains("Env(env, \"DARG_" + x.text["WORKBENCH_".Length..] + "\")") : src.Contains(x.text)))
            .Select(x => $"{x.doc}: {x.text}").Distinct().ToList();
        Assert.True(bad.Count == 0, "named in the docs but read nowhere: " + string.Join(", ", bad));
    }

    [Fact]
    public void Every_environment_variable_the_code_reads_is_in_getting_started()
    {
        var src = string.Concat(new[] { "src", "tests", "tools" }.Select(d => Source(d, "*.cs", "*.ps1", "*.py", "*.csproj", "*.props", "*.targets", "*.axaml")));
        var doc = File.ReadAllText(Path.Combine(Docs(), "getting-started.md"));
        var name = new Regex(@"\bDARG_[A-Z][A-Z_0-9]*[A-Z0-9]\b");
        string[] invented = ["DARG_SOMETHING_NEW"];
        string[] families = ["DARG_LIVE_", "DARG_ANDROID_KEYSTORE_"];
        var missing = name.Matches(src).Select(m => m.Value).Distinct()
            .Where(n => !invented.Contains(n) && !doc.Contains(n))
            .Where(n => !families.Any(f => n.StartsWith(f) && doc.Contains("`_" + n[f.Length..] + "`")))
            .OrderBy(n => n).ToList();
        Assert.True(missing.Count == 0, "read by the code but not in getting-started.md's table: " + string.Join(", ", missing));
    }

    static readonly Regex Link =new(@"\]\(([^)\s]+)\)", RegexOptions.Compiled);
    static readonly Regex WholeLink = new(@"\[[^\]]*\]\([^)]*\)", RegexOptions.Compiled);
    static readonly Regex CodeSpan = new(@"`[^`\n]*`", RegexOptions.Compiled);
    static readonly Regex Scheme = new(@"^[a-zA-Z][a-zA-Z0-9+.-]+:", RegexOptions.Compiled);

    static IEnumerable<string> AllDocs() => Directory.GetFiles(Docs(), "*.md");

    static IEnumerable<(int line, string text)> OutsideFences(string md)
    {
        var inFence = false;
        var lines = File.ReadAllLines(md);
        for (var i = 0; i < lines.Length; i++)
        {
            if (lines[i].TrimStart().StartsWith("```")) { inFence = !inFence; continue; }
            if (!inFence) yield return (i + 1, lines[i]);
        }
    }

    static string Prose(string md) => string.Join("\n", OutsideFences(md).Select(l => CodeSpan.Replace(l.text, "")));

    static HashSet<string> Anchors(string md)
    {
        var seen = new Dictionary<string, int>();
        var anchors = new HashSet<string>();
        foreach (var (_, text) in OutsideFences(md))
        {
            var h = Regex.Match(text, @"^#{1,6}\s+(.+?)\s*#*\s*$");
            if (!h.Success) continue;
            var slug = string.Concat(h.Groups[1].Value.ToLowerInvariant()
                .Where(c => char.IsLetterOrDigit(c) || c is ' ' or '-' or '_')).Replace(' ', '-');
            var n = seen.GetValueOrDefault(slug);
            seen[slug] = n + 1;
            anchors.Add(n == 0 ? slug : $"{slug}-{n}");
        }
        return anchors;
    }

    [Fact]
    public void Every_relative_link_in_the_docs_points_at_a_file_and_heading_that_exist()
    {
        var bad = new List<string>();
        foreach (var md in AllDocs())
            foreach (Match m in Link.Matches(Prose(md)))
            {
                var target = m.Groups[1].Value;
                if (Scheme.IsMatch(target)) continue;
                var parts = target.Split('#', 2);
                var file = parts[0].Length == 0 ? md : Path.GetFullPath(Path.Combine(Path.GetDirectoryName(md)!, Uri.UnescapeDataString(parts[0])));
                if (!File.Exists(file) && !Directory.Exists(file)) { bad.Add($"{Path.GetFileName(md)} -> {target}"); continue; }
                if (parts.Length == 2 && file.EndsWith(".md", StringComparison.OrdinalIgnoreCase) && !Anchors(file).Contains(parts[1]))
                    bad.Add($"{Path.GetFileName(md)} -> {target} (no such heading)");
            }
        Assert.True(bad.Count == 0, "links to nothing: " + string.Join(", ", bad));
    }

    [Fact]
    public void Every_doc_named_in_the_docs_is_a_link()
    {
        var names = Directory.GetFiles(Docs()).Select(Path.GetFileName)
            .Where(n => n is not null && n != "README.md" && (n.EndsWith(".md") || n.EndsWith(".html"))).ToList();
        var bad = new List<string>();
        foreach (var md in AllDocs())
        {
            var text = string.Join("\n", OutsideFences(md).Select(l => WholeLink.Replace(l.text, "")));
            foreach (var name in names)
                if (Regex.IsMatch(text, $@"(?<![\w/-]){Regex.Escape(name!)}"))
                    bad.Add($"{Path.GetFileName(md)}: {name}");
        }
        Assert.True(bad.Count == 0, "named but not linked: " + string.Join(", ", bad));
    }

    [Fact]
    public void Every_doc_follows_the_shared_formatting()
    {
        var bad = new List<string>();
        foreach (var md in AllDocs())
        {
            var doc = Path.GetFileName(md);
            var lines = OutsideFences(md).ToList();
            var first = lines.FirstOrDefault(l => l.text.Trim().Length > 0);
            if (!first.text?.StartsWith("# ") ?? true) bad.Add($"{doc}: doesn't open with a # title");
            var titles = lines.Count(l => l.text.StartsWith("# "));
            if (titles != 1) bad.Add($"{doc}: {titles} # titles");
            var intro = lines.SkipWhile(l => l != first).Skip(1).FirstOrDefault(l => l.text.Trim().Length > 0);
            if (intro.text is null || intro.text.StartsWith('#')) bad.Add($"{doc}: no intro paragraph under the title");
            foreach (var (line, text) in lines)
                if (Regex.IsMatch(text, @"^\s*\*\*[^*]+\*\*:?\s*$")) bad.Add($"{doc}:{line}: a bold line used as a heading");
            var fence = false;
            foreach (var (text, i) in File.ReadAllLines(md).Select((t, i) => (t, i + 1)))
            {
                if (!text.TrimStart().StartsWith("```")) continue;
                if (!fence && text.TrimStart().TrimStart('`').Trim().Length == 0) bad.Add($"{doc}:{i}: a fenced block with no language");
                fence = !fence;
            }
            foreach (Match m in Regex.Matches(Prose(md), @"\b[A-Z]{2,5}-\d{3,5}\s*(?:to|and|or|,|/|-|–)\s*\d{3,5}\b"))
                bad.Add($"{doc}: \"{m.Value}\" shortens a card id");
        }
        Assert.True(bad.Count == 0, "formatting: " + string.Join("; ", bad));
    }

    [Fact]
    public void The_index_lists_every_doc()
    {
        var index = File.ReadAllText(Path.Combine(Docs(), "README.md"));
        var missing = Directory.GetFiles(Docs(), "*.*")
            .Select(Path.GetFileName).Where(n => n is not null && n != "README.md" && (n.EndsWith(".md") || n.EndsWith(".html")))
            .Where(n => !index.Contains($"]({n})")).ToList();
        Assert.True(missing.Count == 0, "not in docs/README.md: " + string.Join(", ", missing));
        var plans = Directory.GetFiles(Path.Combine(Docs(), "design"), "*.md").Select(f => "design/" + Path.GetFileName(f))
            .Where(n => !index.Contains($"]({n})")).ToList();
        Assert.True(plans.Count == 0, "plans not in docs/README.md: " + string.Join(", ", plans));
    }

    [Fact]
    public void Shared_project_settings_are_said_to_live_in_project_json_and_the_guide_lists_its_fields()
    {
        var shared = new Regex(@"`(?:preview|commits|commands|features|github)`[^.\n]{0,40}\bin `?instance\.json", RegexOptions.IgnoreCase);
        var files = CurrentDocs().Append(Path.Combine(Root(), "CLAUDE.md"));
        var bad = files.SelectMany(f => shared.Matches(File.ReadAllText(f)).Select(m => $"{Path.GetFileName(f)}: {m.Value}")).ToList();
        Assert.True(bad.Count == 0, "shared settings said to live in instance.json: " + string.Join("; ", bad));

        var guide = File.ReadAllText(Path.Combine(Docs(), "guide.md"));
        var section = guide[guide.IndexOf("### Project file", StringComparison.Ordinal)..];
        var missing = new[] { "version", "id", "name", "color", "commands", "commits", "preview", "github", "features", "repos" }
            .Where(k => !section.Contains($"`{k}`")).ToList();
        Assert.True(missing.Count == 0, "guide.md's Project file section lacks: " + string.Join(", ", missing));
    }

    [Fact]
    public void The_android_plan_parses_with_every_card_and_its_blockers()
    {
        var plan = PlanDoc.Load(Path.Combine(Docs(), "design", "android.md"), DiskFileStore.Instance);
        Assert.Equal("feature", plan.Kind);
        Assert.Equal("Android", plan.Board);
        Assert.True(plan.Questions.Count >= 5, $"{plan.Questions.Count} questions");
        Assert.All(plan.Questions, q => Assert.False(q.Open, q.Question));
        var first = plan.Questions.Take(5).ToList();
        Assert.Equal(["AND-0001", "AND-0002", "AND-0003", "AND-0003"], first.Where(q => q.ByAgent).Select(q => q.DecidedCard));
        Assert.False(plan.Questions.Single(q => q.Pick == "ntfy").ByAgent);
        Assert.Equal(["Thin client, Avalonia on Android", "Tailscale", "ntfy", "Under `D:\\Android`", "`uk.co.philipwilson.darg`"],
            first.Select(q => q.Pick));
        Assert.All(plan.Questions.Where(q => q.ByAgent), q => Assert.Matches(@"^AND-\d{4}$", q.DecidedCard ?? ""));
        Assert.All(plan.Cards, c => Assert.DoesNotContain("](", c.Description + " " + c.Where + " " + c.Done));
        Assert.Equal(Enumerable.Range(1, 11).Select(n => $"AND-{n:0000}"), plan.Cards.Select(c => c.Id).OrderBy(i => i));
        Assert.All(plan.Cards, c => Assert.True(c.Ready, c.Id + " scores " + string.Join("|", c.Score.Missing)));
        Assert.Empty(plan.UnknownBlockers());
        string Blocked(string id) => string.Join(",", plan.Cards.Single(c => c.Id == id).BlockedBy);
        foreach (var id in new[] { "AND-0004", "AND-0005", "AND-0007", "AND-0008", "AND-0010" }) Assert.Equal("AND-0003", Blocked(id));
        Assert.Equal("AND-0004,AND-0005", Blocked("AND-0009"));
        Assert.Equal("AND-0002,AND-0003", Blocked("AND-0011"));
    }
}
