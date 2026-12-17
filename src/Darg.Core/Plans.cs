using System.Text;
using System.Text.RegularExpressions;

namespace Darg.Core.Planning;

public sealed record PlanQuestion(string Question, IReadOnlyList<DecisionOption> Options, string Context, string Answer)
{
    public bool Open => Answer.Length == 0;
    public bool ByAgent => PlanRules.DecidedBy(Answer) is not null;
    public string? DecidedCard => PlanRules.DecidedBy(Answer)?.Card;
    public string Pick => PlanRules.Pick(Answer);
}

public static partial class PlanRules
{
    public sealed record Decided(string? Card);

    public static PlanDoc? PlanOf(IEnumerable<PlanDoc> plans, string cardId) =>
        plans.FirstOrDefault(p => p.Cards.Any(c => c.Made && c.Id.Equals(cardId, StringComparison.OrdinalIgnoreCase)));

    public static IReadOnlyList<string> Prompt(string planFile, string cardId, IFileStore files)
    {
        var rel = RepoRelative(planFile, files);
        var where = rel is null
            ? planFile.Replace(Path.DirectorySeparatorChar, '/')
            : rel + " (in your own checkout of the repo, your worktree if you work in one; not the copy in another folder)";
        return
        [
            $"This card was made from the plan {where}, intent only: the board holds progress, so never write how far along the work is into it.",
            "If you make a choice the plan did not settle (a tool, a name, an id, an approach that had other options), add it to the plan's ## Questions as a ### heading " +
            "with the options you weighed and the line `**Answer:** <your pick> (decided by agent, " + cardId + ", yyyy-MM-dd)`, in the same commit as the work. " +
            "A question the plan already answers, or a detail nobody would weigh in on, doesn't go there. If the choice is mine to make rather than yours, ask with AskUserQuestion instead.",
        ];
    }

    internal static string? RepoRelative(string file, IFileStore files)
    {
        if (string.IsNullOrEmpty(file) || !Path.IsPathRooted(file)) return null;
        for (var d = Path.GetDirectoryName(Path.GetFullPath(file)); d is not null; d = Path.GetDirectoryName(d))
            if (files.DirectoryExists(Path.Combine(d, ".git")) || files.Exists(Path.Combine(d, ".git")))
                return Path.GetRelativePath(d, file).Replace(Path.DirectorySeparatorChar, '/');
        return null;
    }

    public static Decided? DecidedBy(string answer)
    {
        var note = NoteRx().Match(answer) is { Success: true } n ? n.Value : answer;
        if (!AgentRx().IsMatch(note)) return null;
        return new Decided(IdRx().Match(note) is { Success: true } m ? m.Value.ToUpperInvariant() : null);
    }

    public static string Pick(string answer) => NoteRx().Replace(answer, "").Trim();

    [GeneratedRegex(@"\bagents?\b|\bon\s+(?:philip'?s|his|my|your)\s+behalf\b", RegexOptions.IgnoreCase)] private static partial Regex AgentRx();
    [GeneratedRegex(@"\b[A-Za-z][A-Za-z0-9]*-\d+\b")] private static partial Regex IdRx();
    [GeneratedRegex(@"\s*\([^()]*\)\s*$")] private static partial Regex NoteRx();
}

public sealed record PlanCard(string Id, string Title, string Description, string Where, string Done, IReadOnlyList<string> BlockedBy)
{
    public bool Made => Id.Length > 0;
    public TicketScore Score => TicketQuality.Score(Ticket);
    public bool Ready => Score.Green;
    public string Ticket =>
        Description + (Where.Length > 0 ? "\n\n**Where:** " + Where : "") + (Done.Length > 0 ? "\n\n**Done when:** " + Done : "");
    public string Ref => Made ? Id : Title;
    public string BlockedByText { get; init; } = "";
}

public sealed record PlanFeature(string Title, string Description, string Link)
{
    public string Idea => Description.Length > 0 ? $"{Title}: {Description}" : Title;
    public string LinkSlug
    {
        get
        {
            var target = Link.Split('#')[0].Trim();
            if (target.Length == 0 || target.Contains("://")) return "";
            return target.EndsWith(".md", StringComparison.OrdinalIgnoreCase) ? Path.GetFileNameWithoutExtension(target.Replace('\\', '/').Split('/')[^1]) : "";
        }
    }
}

public sealed partial record PlanDoc(
    string File, string Kind, string Status, string Board, string Parent, string Title, string Intro,
    IReadOnlyList<string> Goals, IReadOnlyList<string> NotDoing, IReadOnlyList<PlanQuestion> Questions,
    string Design, IReadOnlyList<PlanCard> Cards, IReadOnlyList<PlanFeature> Features)
{
    public bool IsProject => Kind.Equals("project", StringComparison.OrdinalIgnoreCase);
    public IReadOnlyList<string> Unticked { get; init; } = [];
    public IReadOnlyList<string> UntickedFeatures { get; init; } = [];
    public string PlannerSession { get; init; } = "";
    public IReadOnlyList<PlanQuestion> OpenQuestions => Questions.Where(q => q.Open).ToList();
    public IReadOnlyList<PlanCard> NotReady => Cards.Where(c => !c.Made && !c.Ready).ToList();
    public string Slug => string.IsNullOrEmpty(File) ? "" : Path.GetFileNameWithoutExtension(File);

    public PlanCard? Find(string reference) => new PlanScope([this]).Resolve(this, reference).Card;

    public IReadOnlyList<string> UnknownBlockers() =>
        Cards.SelectMany(c => c.BlockedBy).Where(r => Find(r) is null && !IdRx().IsMatch(r)).Distinct().ToList();

    public static PlanDoc Parse(string text, string file = "")
    {
        text = text.Replace("\r\n", "\n");
        var props = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        var lines = text.Split('\n').ToList();
        var body = FrontMatterEnd(lines);
        for (var i = 1; i < body - 1; i++)
            if (PropRx().Match(lines[i]) is { Success: true } p) props[p.Groups[1].Value] = p.Groups[2].Value.Trim().Trim('"', '\'');
        string P(string k) => props.TryGetValue(k, out var v) ? v : "";

        string title = "";
        var intro = new StringBuilder();
        var sections = new List<(string Name, List<string> Lines)>();
        for (var i = body; i < lines.Count; i++)
        {
            var l = lines[i];
            if (sections.Count == 0 && title.Length == 0 && TitleRx().Match(l) is { Success: true } t) { title = t.Groups[1].Value.Trim(); continue; }
            if (H2Rx().Match(l) is { Success: true } h) { sections.Add((h.Groups[1].Value.Trim(), [])); continue; }
            if (sections.Count == 0) intro.Append(l).Append('\n'); else sections[^1].Lines.Add(l);
        }
        List<string> Of(params string[] names) =>
            sections.Where(s => names.Contains(s.Name, StringComparer.OrdinalIgnoreCase)).SelectMany(s => s.Lines).ToList();

        var kind = P("kind");
        var features = Of("Features");
        return new PlanDoc(file, kind.Length > 0 ? kind.ToLowerInvariant() : features.Count > 0 ? "project" : "feature",
            P("status").Length > 0 ? P("status").ToLowerInvariant() : "draft", P("board"), P("parent"), title, intro.ToString().Trim(),
            Items(Of("Goals")), Items(Of("Not doing", "Non-goals", "Out of scope")),
            Subsections(Of("Questions")).Select(s => Question(s.Heading, s.Lines)).ToList(),
            string.Join("\n", Of("Design")).Trim(),
            OwnBlockers(Subsections(Of("Cards")).Select(s => Card(s.Heading, s.Lines)).ToList()),
            ReadFeatures(features))
        {
            Unticked = PropList(P(PlanStore.UntickedKey)), UntickedFeatures = PropList(P(PlanStore.UntickedFeaturesKey)),
            PlannerSession = P(PlanStore.PlannerKey),
        };
    }

    public static List<string> PropList(string value)
    {
        value = value.Trim();
        if (value.Length == 0) return [];
        if (value.StartsWith('['))
        {
            try
            {
                if (System.Text.Json.JsonSerializer.Deserialize<List<string>>(value) is { } list)
                    return list.Select(v => v.Trim()).Where(v => v.Length > 0).ToList();
            }
            catch (System.Text.Json.JsonException) { }
            value = value.Trim('[', ']');
        }
        return value.Split(',').Select(v => v.Trim().Trim('"', '\'').Trim()).Where(v => v.Length > 0).ToList();
    }

    public static PlanDoc Load(string file, IFileStore files) => Parse(files.ReadAllText(file), file);

    internal static int FrontMatterEnd(List<string> lines)
    {
        if (lines.Count == 0 || lines[0].Trim() != "---") return 0;
        for (var i = 1; i < lines.Count; i++) if (lines[i].Trim() == "---") return i + 1;
        return 0;
    }

    static List<string> Items(List<string> lines) =>
        lines.Select(l => BulletRx().Replace(l, "").Trim()).Where(l => l.Length > 0).ToList();

    internal static List<(string Heading, List<string> Lines)> Subsections(List<string> lines)
    {
        var result = new List<(string, List<string>)>();
        foreach (var l in lines)
        {
            if (H3Rx().Match(l) is { Success: true } h) result.Add((h.Groups[1].Value.Trim().Trim('*').Trim(), []));
            else if (result.Count > 0) result[^1].Item2.Add(l);
        }
        return result;
    }

    static PlanQuestion Question(string heading, List<string> lines)
    {
        string answer = "";
        var rest = new List<string>();
        foreach (var l in lines)
            if (AnswerRx().Match(l) is { Success: true } a) answer = a.Groups[1].Value.Trim();
            else rest.Add(l);
        var d = CardDecision.Parse("**Question:** " + heading + "\n" + string.Join("\n", rest));
        return new PlanQuestion(heading, d.Options, d.Context, answer);
    }

    static readonly string[] Labels = ["Where", "Done when", "Blocked by"];

    static PlanCard Card(string heading, List<string> lines)
    {
        var id = "";
        var title = heading;
        if (IdHeadingRx().Match(heading) is { Success: true } m) { id = m.Groups[1].Value.ToUpperInvariant(); title = m.Groups[2].Value.Trim(); }
        var desc = new List<string>();
        var fields = Labels.ToDictionary(l => l, _ => new List<string>(), StringComparer.OrdinalIgnoreCase);
        List<string>? current = null;
        foreach (var l in lines)
        {
            if (LabelRx().Match(l) is { Success: true } f
                && Labels.FirstOrDefault(x => x.Equals(Regex.Replace(f.Groups[1].Value.Trim(), @"\s+", " "), StringComparison.OrdinalIgnoreCase)) is { } name)
            {
                current = fields[name];
                if (f.Groups[2].Value.Trim().Length > 0) current.Add(f.Groups[2].Value.Trim());
            }
            else if (l.Trim().Length == 0) current = null;
            else (current ?? desc).Add(l.Trim());
        }
        return new PlanCard(id, title, string.Join("\n", desc).Trim(), string.Join(" ", fields["Where"]), string.Join(" ", fields["Done when"]), [])
        {
            BlockedByText = string.Join(", ", fields["Blocked by"]),
        };
    }

    static List<PlanCard> OwnBlockers(List<PlanCard> cards)
    {
        var names = new HashSet<string>(cards.SelectMany(c => c.Made ? new[] { c.Title, c.Id } : [c.Title]).Select(PlanScope.Clean), StringComparer.OrdinalIgnoreCase);
        return cards.Select(c => c with { BlockedBy = PlanScope.Split(c.BlockedByText, s => names.Contains(PlanScope.Clean(s))) }).ToList();
    }

    static List<PlanFeature> ReadFeatures(List<string> lines)
    {
        var headed = Subsections(lines);
        if (headed.Count > 0)
            return headed.Select(s => Feature(s.Heading, string.Join(" ", s.Lines.Select(b => b.Trim()).Where(b => b.Length > 0)))).ToList();
        return lines.Where(l => BulletRx().IsMatch(l)).Select(l => Feature(BulletRx().Replace(l, "").Trim(), "")).ToList();
    }

    static PlanFeature Feature(string text, string description)
    {
        var (head, rest) = SplitFeature(text);
        var link = "";
        if (LinkRx().Match(head) is { Success: true } m) { link = m.Groups[2].Value; head = head.Replace(m.Value, m.Groups[1].Value); }
        return new PlanFeature(head.Trim().Trim('*').Trim(), (rest.Trim() + " " + description).Trim(), link);
    }

    internal static (string Head, string After) SplitFeature(string text)
    {
        var masked = LinkRx().Replace(text, m => new string('\u0001', m.Length));
        var cut = Regex.Match(masked, @"\s*(?::|\s[–—]\s|\s-\s)\s*");
        return cut.Success ? (text[..cut.Index], text[(cut.Index + cut.Length)..]) : (text, "");
    }

    [GeneratedRegex(@"^([A-Za-z_][\w \-]*?)\s*:\s*(.*)$")] private static partial Regex PropRx();
    [GeneratedRegex(@"^#[ \t]+(.+?)\s*$")] private static partial Regex TitleRx();
    [GeneratedRegex(@"^##[ \t]+(.+?)\s*#*\s*$")] private static partial Regex H2Rx();
    [GeneratedRegex(@"^###[ \t]+(.+?)\s*#*\s*$")] private static partial Regex H3Rx();
    [GeneratedRegex(@"^\s*(?:[-*+]|\d+[.)])\s+(?:\[[ xX]?\]\s*)?")] private static partial Regex BulletRx();
    [GeneratedRegex(@"^\s*(?:[-*+]\s+)?\**\s*Answer(?:ed)?\s*\**\s*:\s*\**\s*(.*)$", RegexOptions.IgnoreCase)] private static partial Regex AnswerRx();
    [GeneratedRegex(@"^\s*(?:[-*+]\s+)?(?:\*\*|__)?\s*([A-Za-z][A-Za-z ]{2,12}?)\s*(?:\*\*|__)?\s*:\s*(?:\*\*|__)?\s*(.*)$")] private static partial Regex LabelRx();
    [GeneratedRegex(@"^([A-Za-z][A-Za-z0-9]*-\d+)\s*(?:[:\-–—]\s*)?(.*)$")] private static partial Regex IdHeadingRx();
    [GeneratedRegex(@"^[A-Za-z][A-Za-z0-9]*-\d+$")] private static partial Regex IdRx();
    [GeneratedRegex(@"\[([^\]]+)\]\(([^)]+)\)")] private static partial Regex LinkRx();
}

public static class PlanStore
{
    public static string? FolderFor(ProjectConfig project) =>
        string.IsNullOrWhiteSpace(project.Docs) ? null : Path.Combine(project.Docs, "design");

    public static List<PlanDoc> List(string? folder, IFileStore files)
    {
        var plans = new List<PlanDoc>();
        if (folder is null || !files.DirectoryExists(folder)) return plans;
        foreach (var f in files.Files(folder, "*.md").OrderBy(f => f, StringComparer.OrdinalIgnoreCase))
            try { plans.Add(PlanDoc.Load(f, files)); } catch (IOException) { } catch (UnauthorizedAccessException) { }
        return plans;
    }

    static readonly object KeptGate = new();
    static (string Folder, string Stamp, List<PlanDoc> Plans)? _kept;

    public static List<PlanDoc> ListKept(string? folder, IFileStore files)
    {
        if (folder is null || !files.DirectoryExists(folder)) return [];
        string stamp;
        try
        {
            stamp = string.Join("|", files.Files(folder, "*.md").OrderBy(f => Path.GetFileName(f), StringComparer.OrdinalIgnoreCase)
                .Select(f => files.Stamp(f) is var s ? $"{Path.GetFileName(f)}/{s.Length}/{s.WriteTicks}" : ""));
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException) { return List(folder, files); }
        lock (KeptGate)
        {
            if (_kept is { } k && k.Folder == folder && k.Stamp == stamp) return k.Plans;
        }
        var plans = List(folder, files);
        lock (KeptGate) _kept = (folder, stamp, plans);
        return plans;
    }

    public sealed record Node(PlanDoc Plan, List<Node> Children);

    public static List<Node> Tree(IReadOnlyList<PlanDoc> plans)
    {
        var nodes = plans.Select(p => new Node(p, [])).ToList();
        Node? ParentOf(Node n)
        {
            var p = Direct(n);
            var up = p;
            for (var steps = 0; up is not null; up = Direct(up), steps++)
                if (up == n || steps > nodes.Count) return null;
            return p;
        }
        Node? Direct(Node n) =>
            n.Plan.Parent.Length > 0
                ? nodes.FirstOrDefault(x => x != n && Names(x.Plan, n.Plan.Parent))
                : nodes.FirstOrDefault(x => x != n && x.Plan.IsProject && x.Plan.Features.Any(f => f.LinkSlug.Equals(n.Plan.Slug, StringComparison.OrdinalIgnoreCase)));
        var roots = new List<Node>();
        foreach (var n in nodes) (ParentOf(n)?.Children ?? roots).Add(n);
        return roots;
    }

    public static bool Names(PlanDoc plan, string parent) =>
        parent.Length > 0 && (plan.Slug.Equals(parent, StringComparison.OrdinalIgnoreCase) || plan.Title.Equals(parent, StringComparison.OrdinalIgnoreCase));

    public static PlanDoc? FeaturePlan(PlanDoc project, PlanFeature feature, IReadOnlyList<PlanDoc> plans) =>
        (feature.LinkSlug.Length > 0 ? plans.FirstOrDefault(p => p.Slug.Equals(feature.LinkSlug, StringComparison.OrdinalIgnoreCase)) : null)
        ?? plans.FirstOrDefault(p => p != project && Names(project, p.Parent) && p.Title.Equals(feature.Title, StringComparison.OrdinalIgnoreCase));

    public static IReadOnlyList<PlanFeature> FeaturesToPlan(PlanDoc project, IReadOnlyList<PlanDoc> plans, Func<string, bool> drafting) =>
        project.Features.Where(f => FeaturePlan(project, f, plans) is null && !(f.LinkSlug.Length > 0 && drafting(f.LinkSlug))).ToList();

    public static bool SetFeatureLink(string file, string title, string link, IFileStore files) =>
        Edit(file, files, lines =>
        {
            var inPart = false;
            for (var i = PlanDoc.FrontMatterEnd(lines); i < lines.Count; i++)
            {
                var l = lines[i];
                if (Regex.Match(l, @"^##[ \t]+(.+?)\s*#*\s*$") is { Success: true } h) { inPart = h.Groups[1].Value.Trim().Equals("Features", StringComparison.OrdinalIgnoreCase); continue; }
                if (!inPart) continue;
                var heading = Regex.Match(l, @"^(###[ \t]+)(.*)$");
                var bullet = heading.Success ? Match.Empty : Regex.Match(l, @"^(\s*(?:[-*+]|\d+[.)])\s+(?:\[[ xX]?\]\s*)?)(.*)$");
                var m = heading.Success ? heading : bullet;
                if (!m.Success) continue;
                var line = m.Groups[2].Value;
                var (head, _) = PlanDoc.SplitFeature(line);
                var name = Regex.Replace(head.Trim().Trim('*').Trim(), @"^\[([^\]]+)\]\([^)]*\)$", "$1");
                if (!name.Equals(title.Trim(), StringComparison.OrdinalIgnoreCase)) continue;
                var stars = Regex.Match(head.Trim(), @"^(\**)").Groups[1].Value;
                lines[i] = m.Groups[1].Value + stars + $"[{name}]({link})" + stars + line[head.Length..];
                return true;
            }
            return false;
        });


    public static bool Answer(string file, string question, string answer, string by, DateTime when, IFileStore files) =>
        Edit(file, files, lines =>
        {
            var (start, end) = Subsection(lines, "Questions", question);
            if (start < 0) return false;
            var line = $"**Answer:** {answer.Trim()} ({by}, {when:yyyy-MM-dd})";
            var at = -1;
            for (var i = start + 1; i < end && at < 0; i++) if (AnswerLine(lines[i])) at = i;
            if (at >= 0) { lines[at] = line; return true; }
            var last = end;
            while (last > start + 1 && lines[last - 1].Trim().Length == 0) last--;
            lines.Insert(last, line);
            lines.Insert(last, "");
            return true;
        });

    public static bool SetCardId(string file, string heading, string id, IFileStore files) =>
        Edit(file, files, lines =>
        {
            var (start, _) = Subsection(lines, "Cards", heading);
            if (start < 0) return false;
            var title = Regex.Replace(lines[start], @"^###[ \t]+", "").Trim();
            title = Regex.Replace(title, @"^[A-Za-z][A-Za-z0-9]*-\d+\s*[:\-–—]?\s*", "");
            lines[start] = $"### {id}: {title}";
            return true;
        });

    public static bool RenumberCard(string file, string from, string to, string title, IFileStore files)
    {
        var row = new Regex($@"^###[ \t]+{Regex.Escape(from)}[ \t]*[:\-–—][ \t]*(?<t>.+?)[ \t]*$", RegexOptions.IgnoreCase);
        var want = title.Trim();
        if (want.Length == 0 || !files.ReadAllText(file).Contains(from, StringComparison.OrdinalIgnoreCase)) return false;
        return Edit(file, files, lines =>
        {
            var any = false;
            for (var i = 0; i < lines.Count; i++)
                if (row.Match(lines[i]) is { Success: true } m && m.Groups["t"].Value.Equals(want, StringComparison.OrdinalIgnoreCase))
                {
                    lines[i] = $"### {to}: {m.Groups["t"].Value}";
                    any = true;
                }
            return any;
        });
    }

    public static bool SetProperty(string file, string key, string? value, IFileStore files) =>
        Edit(file, files, lines =>
        {
            var end = PlanDoc.FrontMatterEnd(lines);
            if (end == 0)
            {
                if (value is null) return false;
                lines.InsertRange(0, ["---", $"{key}: {value}", "---"]);
                return true;
            }
            for (var i = 1; i < end - 1; i++)
                if (Regex.IsMatch(lines[i], @"^" + Regex.Escape(key) + @"\s*:", RegexOptions.IgnoreCase))
                {
                    if (value is null) { lines.RemoveAt(i); return true; }
                    if (lines[i] == $"{key}: {value}") return false;
                    lines[i] = $"{key}: {value}";
                    return true;
                }
            if (value is null) return false;
            lines.Insert(end - 1, $"{key}: {value}");
            return true;
        });

    public const string UntickedKey = "unticked", UntickedFeaturesKey = "unticked-features", PlannerKey = "planner";

    static readonly System.Text.Json.JsonSerializerOptions ListJson = new() { Encoder = System.Text.Encodings.Web.JavaScriptEncoder.UnsafeRelaxedJsonEscaping };

    public static bool SetList(string file, string key, IEnumerable<string> values, IFileStore files)
    {
        var list = values.Select(v => v.Trim()).Where(v => v.Length > 0).Distinct(StringComparer.OrdinalIgnoreCase).ToList();
        return SetProperty(file, key, list.Count == 0 ? null : "[" + string.Join(", ", list.Select(v => System.Text.Json.JsonSerializer.Serialize(v, ListJson))) + "]", files);
    }

    public static readonly IReadOnlyList<string> Parts = ["Goals", "Not doing", "Questions", "Design", "Cards", "Features"];

    public static bool SetSection(string file, string part, string text, IFileStore files) =>
        Edit(file, files, lines =>
        {
            var body = text.Replace("\r\n", "\n").Trim('\n').Split('\n').Select(l => l.TrimEnd()).ToList();
            var start = PlanDoc.FrontMatterEnd(lines);
            int heading = -1, end = lines.Count;
            for (var i = start; i < lines.Count; i++)
            {
                if (!Regex.IsMatch(lines[i], @"^##[ \t]+\S")) continue;
                if (heading >= 0) { end = i; break; }
                if (Regex.IsMatch(lines[i], @"^##[ \t]+" + Regex.Escape(part) + @"\s*#*\s*$", RegexOptions.IgnoreCase)) heading = i;
            }
            var block = new List<string>();
            if (body.Any(l => l.Length > 0)) block.AddRange(body);
            if (heading >= 0)
            {
                var next = end < lines.Count ? new List<string> { "" } : [];
                if (end == lines.Count && lines.Count > 0 && lines[^1].Length == 0) next.Add("");
                lines.RemoveRange(heading + 1, end - heading - 1);
                lines.InsertRange(heading + 1, block.Count > 0 ? [.. block, .. next] : next);
                return true;
            }
            var later = Parts.SkipWhile(p => !p.Equals(part, StringComparison.OrdinalIgnoreCase)).Skip(1).ToList();
            var at = lines.Count;
            for (var i = start; i < lines.Count; i++)
                if (Regex.Match(lines[i], @"^##[ \t]+(.+?)\s*#*\s*$") is { Success: true } m && later.Contains(m.Groups[1].Value.Trim(), StringComparer.OrdinalIgnoreCase)) { at = i; break; }
            var insert = new List<string> { $"## {part}" };
            insert.AddRange(block);
            if (at < lines.Count) { insert.Add(""); lines.InsertRange(at, insert); return true; }
            var finalNewline = lines.Count > 0 && lines[^1].Length == 0;
            if (finalNewline) lines.RemoveAt(lines.Count - 1);
            while (lines.Count > 0 && lines[^1].Trim().Length == 0) lines.RemoveAt(lines.Count - 1);
            if (lines.Count > 0) lines.Add("");
            lines.AddRange(insert);
            if (finalNewline) lines.Add("");
            return true;
        });

    public sealed record MadeCards(string Board, IReadOnlyList<(string Id, string Title)> Made, string Problem, bool NeedsConfirm,
        IReadOnlyList<string> OpenQuestions, bool CreatedBoard)
    {
        public bool Ok => Problem.Length == 0 && !NeedsConfirm;
        public IReadOnlyList<PlanMaking.CantMake> Cant { get; init; } = [];
        public int CanMake { get; init; }
        public IReadOnlyList<MadeCard> Detail { get; init; } = [];
        public IReadOnlyList<string> CreatedBoards { get; init; } = [];
    }

    public sealed record MadeCard(string Id, string Title, string PlanFile, string Board);

    public static MadeCards MakeCards(string file, string boardsFolder, IFileStore files, IEnumerable<string>? only = null, bool confirmOpen = false, bool skipBlocked = false)
    {
        var plan = PlanDoc.Load(file, files);
        var open = plan.OpenQuestions.Select(q => q.Question).ToList();
        MadeCards Stop(string problem) => new(plan.Board, [], problem, false, open, false);

        var pick = only?.Select(o => o.Trim()).Where(o => o.Length > 0).ToList();
        if (pick is not null)
            foreach (var o in pick.Where(o => !plan.Cards.Any(c => !c.Made && c.Title.Equals(o, StringComparison.OrdinalIgnoreCase))))
                return Stop($"No card \"{o}\" in the plan without an id.");
        var rows = plan.Cards.Where(c => !c.Made && (pick is null || pick.Any(o => o.Equals(c.Title, StringComparison.OrdinalIgnoreCase)))).ToList();
        if (rows.Count == 0) return Stop("Every card in the plan has been made already.");
        if (plan.Status == "dropped") return Stop("The plan is dropped.");
        var scope = PlanScope.For(plan, List(Path.GetDirectoryName(file), files));
        return PlanMaking.Make(scope, rows.Select(c => new PlanMaking.Row(plan, c)).ToList(), boardsFolder, confirmOpen, skipBlocked, "", files);
    }

    public static List<PlanMaking.Row> AllRows(PlanDoc project, IReadOnlyList<PlanDoc> plans) =>
        FeaturePlans(project, plans).Prepend(project).Where(p => p.Status != "dropped")
            .SelectMany(p => p.Cards.Where(c => !c.Made && !p.Unticked.Contains(c.Title, StringComparer.OrdinalIgnoreCase)).Select(c => new PlanMaking.Row(p, c)))
            .ToList();

    public static List<PlanDoc> FeaturePlans(PlanDoc project, IReadOnlyList<PlanDoc> plans) =>
        project.Features.Select(f => FeaturePlan(project, f, plans)).OfType<PlanDoc>().Where(p => p != project).Distinct().ToList();

    public static MadeCards MakeAll(string projectFile, string boardsFolder, IFileStore files, bool confirmOpen = false, bool skipBlocked = false)
    {
        var all = List(Path.GetDirectoryName(projectFile), files);
        var project = all.FirstOrDefault(p => PlanScope.SameFile(p, PlanDoc.Load(projectFile, files))) ?? PlanDoc.Load(projectFile, files);
        if (!project.IsProject) return new(project.Board, [], $"{Path.GetFileName(projectFile)} is a feature plan: Make all is for a project plan.", false, [], false);
        if (project.Status == "dropped") return new(project.Board, [], "The plan is dropped.", false, [], false);
        var rows = AllRows(project, all);
        return PlanMaking.Make(PlanScope.For(project, all), rows, boardsFolder, confirmOpen, skipBlocked,
            FeaturePlans(project, all).Count == 0 ? "None of the features has a plan yet: draft the feature plans first." : "Every ticked card in the project's plans has been made already.", files);
    }

    public static string PrefixFor(string name)
    {
        var letters = new string(name.Where(char.IsAsciiLetter).Take(3).ToArray()).ToUpperInvariant();
        return letters.Length == 0 ? "T" : letters;
    }

    static bool AnswerLine(string l) => Regex.IsMatch(l, @"^\s*(?:[-*+]\s+)?\**\s*Answer(?:ed)?\s*\**\s*:", RegexOptions.IgnoreCase);

    static (int Start, int End) Subsection(List<string> lines, string part, string heading)
    {
        var inPart = false;
        var start = -1;
        for (var i = PlanDoc.FrontMatterEnd(lines); i < lines.Count; i++)
        {
            var l = lines[i];
            if (Regex.IsMatch(l, @"^##[ \t]+\S"))
            {
                if (start >= 0) return (start, i);
                inPart = Regex.IsMatch(l, @"^##[ \t]+" + Regex.Escape(part) + @"\s*$", RegexOptions.IgnoreCase);
                continue;
            }
            if (!inPart) continue;
            if (Regex.Match(l, @"^###[ \t]+(.+?)\s*$") is { Success: true } m)
            {
                if (start >= 0) return (start, i);
                var h = m.Groups[1].Value.Trim().Trim('*').Trim();
                if (h.Equals(heading.Trim(), StringComparison.OrdinalIgnoreCase)
                    || Regex.Replace(h, @"^[A-Za-z][A-Za-z0-9]*-\d+\s*[:\-–—]?\s*", "").Equals(heading.Trim(), StringComparison.OrdinalIgnoreCase)) start = i;
            }
        }
        return start >= 0 ? (start, lines.Count) : (-1, lines.Count);
    }

    public static event Action<string, string, string>? Edited;

    static bool Edit(string file, IFileStore files, Func<List<string>, bool> change)
    {
        var raw = files.ReadAllText(file);
        var crlf = raw.Contains("\r\n");
        var lines = raw.Replace("\r\n", "\n").Split('\n').ToList();
        if (!change(lines)) return false;
        var text = string.Join("\n", lines);
        var written = crlf ? text.Replace("\n", "\r\n") : text;
        files.WriteAllText(file, written);
        Edited?.Invoke(file, raw, written);
        return true;
    }
}
