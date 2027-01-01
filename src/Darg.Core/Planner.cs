using System.Text;
using System.Text.RegularExpressions;

namespace Darg.Core.Planning;

public enum PlanKind { Feature, Project }

public static partial class Planner
{
    public static PlanKind? ParseKind(string? text) => text?.Trim().ToLowerInvariant() switch
    {
        null or "" or "feature" => PlanKind.Feature,
        "project" => PlanKind.Project,
        _ => null,
    };

    public static string FileFor(string folder, string idea, IFileStore files, IEnumerable<string>? taken = null)
    {
        var head = idea.Split('\n')[0];
        var colon = head.IndexOf(':');
        if (colon > 2) head = head[..colon];
        var words = Word().Matches(head.ToLowerInvariant()).Select(m => m.Value).Take(6).ToList();
        var slug = "";
        foreach (var w in words)
        {
            if (slug.Length > 0 && slug.Length + 1 + w.Length > 40) break;
            slug = slug.Length == 0 ? w : slug + "-" + w;
        }
        if (slug.Length == 0) slug = "plan";
        var file = Path.Combine(folder, slug + ".md");
        var held = new HashSet<string>((taken ?? []).Select(Path.GetFullPath), StringComparer.OrdinalIgnoreCase);
        for (var n = 2; files.Exists(file) || held.Contains(Path.GetFullPath(file)); n++) file = Path.Combine(folder, $"{slug}-{n}.md");
        return file;
    }

    public static string Prompt(string projectName, string idea, PlanKind kind, string file, string? docs, string? boards,
        IReadOnlyList<string> plans, string? commits, string? parent = null)
    {
        var project = kind == PlanKind.Project;
        var lines = new List<string>
        {
            $"Draft a plan for {(project ? "a whole project" : "a feature")} of the {projectName} project, from my one line:",
            "> " + idea.Trim().Replace("\n", "\n> "),
            "",
            "Plan file: " + file,
            "",
            "I judge a draft in seconds but write from a blank page slowly, so draft every part yourself before anything comes back to me. " +
            "Don't interview me: don't ask me anything before the plan file is written. Every call you aren't sure of goes into the plan's Questions, " +
            "with options and one recommended, for me to tap an answer on the Design page. Don't settle such a call quietly in the Design or the cards.",
            "",
            "1. Read first: the project's CLAUDE.md" + (docs is null ? "" : $", its docs ({docs})") + (boards is null ? "" : $", its boards ({boards}: what's built, under way and planned)") +
            (plans.Count > 0 ? ", the plans already written (" + string.Join(", ", plans) + "): if one already covers this, say so and stop rather than writing a second" : "") +
            ", and the code the " + (project ? "project" : "feature") + " touches.",
        };
        if (!project && !string.IsNullOrWhiteSpace(parent))
            lines.Add($"   This feature is one of the Features of the project plan {Path.Combine(Path.GetDirectoryName(file) ?? "", parent + ".md")}: read it first. " +
                      "Its Goals, Not doing and answered Questions hold for this plan too; don't ask again what it has answered, and keep to this feature, not its siblings.");
        lines.AddRange(new[]
        {
            $"2. Write the plan to {file}, a new file, in this shape (the Design page reads these headings, so keep them):",
            "",
            "   ---",
            $"   kind: {(project ? "project" : "feature")}",
            "   status: draft",
        });
        if (!string.IsNullOrWhiteSpace(parent)) lines.Add($"   parent: {parent}");
        lines.AddRange([
            "   ---",
            "   # Name",
            "",
            "   One or two lines: what it is, in plain words.",
            "",
            "   ## Goals",
            "   - What is different for me when it's done, a few lines. Not features: \"answer what agents wait on from the sofa\", not \"an Android app\".",
            "",
            "   ## Not doing",
            "   - What is out, so a card agent doesn't drift into it.",
            "",
            "   ## Questions",
            "",
            "   ### A question only I can answer?",
            "   - **Option** (recommended): what picking it means.",
            "   - **Another option**: what that means.",
            "",
            "   **Context:** only what I need to answer, in a sentence or two.",
            "",
            "   ## Design",
            "   Free markdown: the approach, the parts, what it builds on, the risks.",
            "",
        ]);
        if (project)
        {
            lines.AddRange([
                "   ## Features",
                "   - **A feature**: a line on what it gives me. Each gets a feature plan of its own later, not cards here.",
                "",
            ]);
        }
        else
        {
            lines.AddRange([
                "   ## Cards",
                "",
                "   ### A card's title",
                "   What's wanted, in at least twenty words: the problem and the change, so an agent can pick it up cold.",
                "   **Where:** the files, classes or folders it touches, as `src/Some/File.cs`.",
                "   **Done when:** what can be seen or tested once it's done.",
                "   **Blocked by:** none",
                "",
            ]);
        }
        lines.AddRange([
            "   Questions: two to four options each, exactly one marked (recommended), and no **Answer:** line (that's mine). Leave the part with just its heading if nothing waits on me.",
            "   Design forks: when the Design has a real fork (two approaches that would change what gets built), draft both designs briefly, favouring the one where each piece of state has one owner, " +
            "pick one, and write the design in the Design part as the pick. Add a Question naming the fork whose recommended option is your pick, each option saying in a line what that design is and costs, " +
            "so I only confirm or flip it. Don't write two full designs, and no fork means no such Question.",
        ]);
        if (project)
            lines.Add("   Features: a line each, as **Title**: what it gives me, small enough that one plan of a few cards builds it; the order they'd be built in. " +
                      "No links and no feature plans: I tick features on the Design page, and Darg starts a planner on each and links its plan here.");
        else
        {
            lines.AddRange([
                "   Cards: each one small enough that one agent finishes it in a session, and each scoring 3 of 3 on Darg's ticket score: twenty words or more on what's wanted, " +
                "a **Where:** line naming files or folders, and a **Done when:** line. **Blocked by:** names what has to land first, separated by commas: " +
                "another card in this plan, or in another feature plan of the same project, by its heading copied exactly as written there (commas in it are fine), " +
                "or a card on a board by its id; none when it can start at once. Only if two plans share that heading, write it as Plan title: heading. " +
                "A wait on a card in another plan goes in this line, never in prose elsewhere: Darg makes the cards across plans in that order.",
                "3. Look for gaps before you stop: a part of the Design no card owns, or a card whose Done when needs something no earlier card makes. Add the card, or a Question if it's my call.",
            ]);
        }
        lines.AddRange([
            $"{(project ? 3 : 4)}. Read the file back: the properties, a # name line, then the ## parts in the order above. Write no other file and make no cards: " +
            "I tick the cards on the Design page and Darg makes them.",
            commits is null ? $"{(project ? 4 : 5)}. Don't commit the plan." : $"{(project ? 4 : 5)}. {commits} Commit only the plan file, nothing else that's changed there.",
            FettleRules.DargIsDargs + " " + FettleRules.MainCheckout,
            "",
            "When you stop, say in two lines what the plan proposes and how many questions wait on me. The Design page opens the plan when your turn ends.",
            "",
            "Afterwards I'll talk to you from beside the plan's page. When I ask you to change one part (Goals, Not doing, Questions, Design, " + (project ? "Features" : "Cards") +
            "), change only that part's lines in the file and leave every other line as it is, my answers to Questions included. If the change needs another part to change too, " +
            "say so and ask rather than doing it. " + KeepProperties,
        ]);
        return string.Join(Environment.NewLine, lines);
    }

    public static string ChangeMessage(string file, string? part, string text)
    {
        var lines = new List<string> { text.Trim(), "", "Plan file: " + file };
        if (!string.IsNullOrWhiteSpace(part))
            lines.Add($"Change only its {part} part, and leave every other line of the file as it is. Darg puts back anything changed outside {part}.");
        return string.Join(Environment.NewLine, lines);
    }

    public static string ReviseFirst(string projectName, string file, string? commits) => string.Join(Environment.NewLine,
    [
        $"You're the planner for a plan of the {projectName} project, already written: {file}. Read it, the project's CLAUDE.md and what the plan points to, " +
        "then do what I ask below. Its parts are Goals, Not doing, Questions (each a ### question with two to four options, one (recommended), and my **Answer:** line once I've answered), " +
        "Design, and Cards (### title, a description, **Where:**, **Done when:**, **Blocked by:**) or Features. Calls only I can make go into Questions rather than being settled quietly. " +
        "Write only the plan file and make no cards. " + (commits is null ? "Don't commit it." : commits + " Commit only the plan file."),
        "When I ask you to change one part, change only that part's lines and leave every other line as it is.",
        KeepProperties,
        FettleRules.DargIsDargs + " " + FettleRules.MainCheckout,
        "",
    ]);

    public const string KeepProperties = "Leave the planner, unticked and unticked-features properties as they are: Darg writes them (this chat, and the rows I unticked on the Design page).";

    public static string Part(string text, string part)
    {
        foreach (var (heading, body) in Parts(text))
            if (heading.Equals(part, StringComparison.OrdinalIgnoreCase)) return body.Trim('\n');
        return "";
    }

    public static IReadOnlyList<string> KeepOnly(string file, string before, string part, IFileStore files)
    {
        if (!files.Exists(file)) return [];
        var after = files.ReadAllText(file);
        var changed = Changed(before, after, part);
        if (changed.Count == 0) return [];
        var body = Part(after, part);
        var crlf = after.Contains("\r\n");
        files.WriteAllText(file, before);
        PlanStore.SetSection(file, part, body, files);
        var text = files.ReadAllText(file).Replace("\r\n", "\n");
        files.WriteAllText(file, crlf ? text.Replace("\n", "\r\n") : text);
        return changed;
    }

    public static IReadOnlyList<string> Changed(string before, string after, string part) =>
        Differing(before, after, part).Select(n => n.Length == 0 ? "the title and properties" : n).ToList();

    static List<string> Differing(string before, string after, string? except = null)
    {
        var a = Parts(before).Where(p => except is null || !p.Heading.Equals(except, StringComparison.OrdinalIgnoreCase)).ToList();
        var b = Parts(after).Where(p => except is null || !p.Heading.Equals(except, StringComparison.OrdinalIgnoreCase)).ToList();
        var names = a.Select(p => p.Heading).Concat(b.Select(p => p.Heading)).Distinct(StringComparer.OrdinalIgnoreCase);
        var changed = new List<string>();
        foreach (var n in names)
        {
            var x = a.FirstOrDefault(p => p.Heading.Equals(n, StringComparison.OrdinalIgnoreCase)).Body;
            var y = b.FirstOrDefault(p => p.Heading.Equals(n, StringComparison.OrdinalIgnoreCase)).Body;
            if (Norm(x ?? "\u0000") != Norm(y ?? "\u0000")) changed.Add(n);
        }
        return changed;
    }

    static string Norm(string s) => string.Join("\n", s.Split('\n').Select(l => l.TrimEnd())).Trim('\n');

    public static string Rebase(string basis, string pre, string post) => Rebase(basis, pre, post, out _);

    public static string Rebase(string basis, string pre, string post, out IReadOnlyList<string> kept)
    {
        var stayed = new List<string>();
        kept = stayed;
        var changed = Differing(pre, post);
        if (changed.Count == 0) return basis;
        static bool Is(string a, string b) => a.Equals(b, StringComparison.OrdinalIgnoreCase);
        var from = Blocks(post);
        var was = Blocks(pre);
        var result = new List<(string Heading, string Text)>();
        foreach (var block in Blocks(basis))
        {
            if (!changed.Any(c => Is(c, block.Heading))) { result.Add(block); continue; }
            if (result.Any(r => Is(r.Heading, block.Heading))) continue;
            var now = from.FirstOrDefault(p => Is(p.Heading, block.Heading));
            if (now.Text is null) continue;
            var then = was.FirstOrDefault(p => Is(p.Heading, block.Heading));
            if (then.Text is null) { result.Add(now); continue; }
            result.Add((block.Heading, Merge3(then.Text, block.Text, now.Text, out var clash)));
            if (clash) stayed.Add(block.Heading);
        }
        for (var i = 0; i < from.Count; i++)
        {
            if (result.Any(r => Is(r.Heading, from[i].Heading))) continue;
            if (!changed.Any(c => Is(c, from[i].Heading))) continue;
            if (was.Any(p => Is(p.Heading, from[i].Heading))) stayed.Add(from[i].Heading);
            var prev = i == 0 ? -1 : result.FindIndex(r => Is(r.Heading, from[i - 1].Heading));
            result.Insert(prev < 0 ? result.Count : prev + 1, from[i]);
        }
        return string.Join("\n", result.Select(r => r.Text));
    }

    public static string Merge3(string pre, string mine, string post) => Merge3(pre, mine, post, out _);

    public static string Merge3(string pre, string mine, string post, out bool kept)
    {
        kept = false;
        if (pre == post) return mine;
        if (pre == mine) return post;
        var crlf = mine.Contains("\r\n");
        var o = pre.Replace("\r\n", "\n").Split('\n');
        var a = mine.Replace("\r\n", "\n").Split('\n');
        var b = post.Replace("\r\n", "\n").Split('\n');
        var hunks = Hunks(o, a, Match(o, a)).Select(h => (H: h, Mine: true)).ToList();
        foreach (var h in Hunks(o, b, Match(o, b)))
            if (!(h.Os == h.Oe && hunks.Any(x => x.H.Os == h.Os && x.H.Oe == h.Oe && x.H.New.SequenceEqual(h.New))))
                hunks.Add((h, false));
        hunks = hunks.OrderBy(x => x.H.Os).ThenBy(x => x.H.Oe).ThenBy(x => x.Mine ? 0 : 1).ToList();
        var result = new List<string>();
        var pos = 0;
        var cluster = new List<(Hunk H, bool Mine)>();
        var clashKept = false;
        void Flush()
        {
            if (cluster.Count == 0) return;
            var s = cluster.Min(x => x.H.Os);
            var e = cluster.Max(x => x.H.Oe);
            result.AddRange(o[pos..s]);
            if (cluster.All(x => x.Mine == cluster[0].Mine))
                foreach (var x in cluster) result.AddRange(x.H.New);
            else
            {
                var theirs = cluster.Where(x => !x.Mine).Select(x => x.H).ToList();
                if (cluster.Where(x => x.Mine).Any(x => x.H.Os == x.H.Oe
                        || Enumerable.Range(x.H.Os, x.H.Oe - x.H.Os).Any(l => !theirs.Any(g => g.Os <= l && l < g.Oe))))
                    clashKept = true;
                var at = s;
                foreach (var x in cluster.Where(x => !x.Mine))
                {
                    result.AddRange(o[at..x.H.Os]);
                    result.AddRange(x.H.New);
                    at = x.H.Oe;
                }
                result.AddRange(o[at..e]);
            }
            pos = e;
            cluster.Clear();
        }
        foreach (var x in hunks)
        {
            if (cluster.Count > 0 && !cluster.Any(c => Overlap(c.H, x.H))) Flush();
            cluster.Add(x);
        }
        Flush();
        kept = clashKept;
        result.AddRange(o[pos..]);
        return string.Join(crlf ? "\r\n" : "\n", result);
    }

    readonly record struct Hunk(int Os, int Oe, string[] New);

    static List<Hunk> Hunks(string[] o, string[] x, int[] m)
    {
        var list = new List<Hunk>();
        int p = 0, q = 0;
        for (var i = 0; i <= o.Length; i++)
        {
            if (i < o.Length && m[i] < 0) continue;
            var qi = i < o.Length ? m[i] : x.Length;
            if (i > p || qi > q) list.Add(new Hunk(p, i, x[q..qi]));
            p = i + 1; q = qi + 1;
        }
        return list;
    }

    static bool Overlap(Hunk h, Hunk g)
    {
        bool hi = h.Os == h.Oe, gi = g.Os == g.Oe;
        if (hi && gi) return false;
        if (hi) return g.Os < h.Os && h.Os < g.Oe;
        if (gi) return h.Os < g.Os && g.Os < h.Oe;
        return h.Os < g.Oe && g.Os < h.Oe;
    }

    static int[] Match(string[] x, string[] y)
    {
        var len = new int[x.Length + 1, y.Length + 1];
        for (var p = x.Length - 1; p >= 0; p--)
            for (var q = y.Length - 1; q >= 0; q--)
                len[p, q] = x[p] == y[q] ? len[p + 1, q + 1] + 1 : Math.Max(len[p + 1, q], len[p, q + 1]);
        var m = Enumerable.Repeat(-1, x.Length).ToArray();
        for (int p = 0, q = 0; p < x.Length && q < y.Length;)
            if (x[p] == y[q]) { m[p] = q; p++; q++; }
            else if (len[p + 1, q] >= len[p, q + 1]) p++;
            else q++;
        return m;
    }

    static List<(string Heading, string Body)> Parts(string text)
    {
        var parts = new List<(string Heading, List<string> Lines)> { ("", []) };
        foreach (var l in text.Replace("\r\n", "\n").Split('\n'))
            if (H2().Match(l) is { Success: true } m) parts.Add((m.Groups[1].Value.Trim(), []));
            else parts[^1].Lines.Add(l);
        return parts.Select(p => (p.Heading, string.Join("\n", p.Lines))).ToList();
    }

    static List<(string Heading, string Text)> Blocks(string text)
    {
        var blocks = new List<(string Heading, List<string> Lines)> { ("", []) };
        foreach (var l in text.Replace("\r\n", "\n").Split('\n'))
            if (H2().Match(l) is { Success: true } m) blocks.Add((m.Groups[1].Value.Trim(), [l]));
            else blocks[^1].Lines.Add(l);
        return blocks.Select(b => (b.Heading, string.Join("\n", b.Lines))).ToList();
    }

    [GeneratedRegex(@"[a-z0-9]+")] private static partial Regex Word();
    [GeneratedRegex(@"^##[ \t]+(.+?)\s*#*\s*$")] private static partial Regex H2();
}

public sealed class PlanHold : IDisposable
{
    readonly string _file;
    readonly IFileStore _files;
    readonly object _gate = new();
    string _basis;
    bool _done;
    readonly List<string> _kept = [];

    public IReadOnlyList<string> Kept { get { lock (_gate) return [.. _kept]; } }

    public string File { get; }
    public string Part { get; }

    PlanHold(string file, string part, string text, IFileStore files)
    {
        File = file;
        Part = part;
        _files = files;
        _file = Path.GetFullPath(file);
        _basis = text;
        PlanStore.Edited += Wrote;
    }

    public static PlanHold? Start(string file, string part, IFileStore files) =>
        files.Exists(file) ? new PlanHold(file, part, files.ReadAllText(file), files) : null;

    void Wrote(string file, string pre, string post)
    {
        if (!string.Equals(Path.GetFullPath(file), _file, StringComparison.OrdinalIgnoreCase)) return;
        lock (_gate)
        {
            if (_done) return;
            _basis = Planner.Rebase(_basis, pre, post, out var kept);
            foreach (var k in kept)
                if (!k.Equals(Part, StringComparison.OrdinalIgnoreCase) && !_kept.Contains(k, StringComparer.OrdinalIgnoreCase))
                    _kept.Add(k.Length == 0 ? "the title and properties" : k);
        }
    }

    public IReadOnlyList<string> Finish()
    {
        string basis;
        lock (_gate) { _done = true; basis = _basis; }
        Dispose();
        return Planner.KeepOnly(File, basis, Part, _files);
    }

    public void Dispose() => PlanStore.Edited -= Wrote;
}
