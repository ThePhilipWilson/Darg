using System.Globalization;
using System.Diagnostics;
using System.Text;
using System.Text.RegularExpressions;

namespace Darg.Core.Boards;

public static class AttentionColumn
{
    public static string? Find(IReadOnlyList<Column> columns) =>
        columns.Take(Math.Max(0, columns.Count - 1))
            .FirstOrDefault(c => Regex.IsMatch(c.Name, @"attention|\bneeds (phil|me|you)\b", RegexOptions.IgnoreCase))?.Name;
}

public static partial class DecisionReport
{
    public const string Pending = "pending", Approved = "approved", SentBack = "sent back";
    public const string Answered = "answered";

    public static string FileName(string card, DateTime now) => $"{now:yyyyMMdd-HHmm}-{card}-qa.md";

    public static AgentReport? Recent(IEnumerable<AgentReport> reports, string card, TimeSpan within, DateTime now) =>
        reports.Where(r => r.Card == card && r.Qa && DateTime.TryParse(r.Date, CultureInfo.InvariantCulture, DateTimeStyles.None, out var d) && now - d <= within && now >= d - TimeSpan.FromMinutes(1))
            .OrderByDescending(r => r.Date, StringComparer.Ordinal).FirstOrDefault();

    public static string Section(string text, string heading)
    {
        text = text.Replace("\r\n", "\n");
        var m = Regex.Match(text, @"(?:^|\n)##[ \t]+" + Regex.Escape(heading) + @"[ \t]*\n(.*?)(?=\n##[ \t]|\z)", RegexOptions.Singleline | RegexOptions.IgnoreCase);
        return m.Success ? m.Groups[1].Value.Trim() : "";
    }

    public static IReadOnlyList<string> CommitsFor(string repo, string cardId)
    {
        if (repo.Length == 0 || !Repo.IsGit(repo)) return [];
        return GitLines(repo, ["log", "--all", "-n", "8", "--format=%h", "--grep=" + cardId]);
    }

    public static IReadOnlyList<string> DocsFor(string repo, IReadOnlyList<string> commits, string? docs)
    {
        if (repo.Length == 0 || commits.Count == 0 || !Repo.IsGit(repo)) return [];
        if (DocsUnder(repo, docs) is not { } under) return [];
        var lines = GitLines(repo, ["-c", "core.quotePath=false", "show", "--format=", "--name-only", "--diff-filter=AMR", .. commits]);
        return lines.Select(l => l.Replace('\\', '/')).Where(l => l.StartsWith(under, StringComparison.OrdinalIgnoreCase))
            .Distinct(StringComparer.OrdinalIgnoreCase).ToList();
    }

    public static string? DocsUnder(string repo, string? docs)
    {
        if (string.IsNullOrWhiteSpace(docs)) return "docs/";
        string rel;
        try { rel = Path.GetRelativePath(Path.GetFullPath(repo), Path.GetFullPath(Path.Combine(repo, docs))); }
        catch (Exception e) when (e is ArgumentException or NotSupportedException or PathTooLongException) { return null; }
        rel = rel.Replace('\\', '/').Trim('/');
        if (rel == ".") return "";
        if (rel == ".." || rel.StartsWith("../", StringComparison.Ordinal) || Path.IsPathRooted(rel)) return null;
        return rel + "/";
    }

    public static string DocsLine(IReadOnlyList<string> docs) =>
        docs.Count == 0 ? "" : "Docs: " + string.Join(", ", docs.Select(d =>
            d.EndsWith(".md", StringComparison.OrdinalIgnoreCase) || d.EndsWith(".markdown", StringComparison.OrdinalIgnoreCase)
                ? $"[{d}]({d.Replace(" ", "%20")})" : $"`{d}`")) + ".";

    static IReadOnlyList<string> GitLines(string repo, IEnumerable<string> args)
    {
        var r = GitRunner.Default.Run(repo, TimeSpan.FromSeconds(15), [.. args]);
        if (r.TimedOut || r.Code == -1) return [];
        return r.Output.Split('\n', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries).ToList();
    }

    public static string Build(Card card, string cardText, IReadOnlyList<string> commits, string repo, AgentReport? agentReport, DateTime now)
    {
        static string Or(string s, string none) => s.Trim().Length > 0 ? s.Trim() : none;
        var description = Or(Section(cardText, "Description"), card.Description);
        var how = Section(cardText, "How to check");
        var qaNotes = Section(cardText, "QA notes");
        var why = Section(cardText, "Why it needs attention");
        var agentBody = agentReport?.Body ?? "";
        var changed = Section(agentBody, "Changed") is { Length: > 0 } c ? c : Section(agentBody, "Done");
        var look = Section(agentBody, "Look at");
        var checkedText = Section(agentBody, "Checked");
        var ids = commits.Count > 0 ? commits : agentReport?.Commits ?? [];
        var sb = new StringBuilder();
        sb.Append("---\nstatus: qa\n")
          .Append(CultureInfo.InvariantCulture, $"decision: {Pending}\n")
          .Append(CultureInfo.InvariantCulture, $"card: {card.Id}\n")
          .Append(CultureInfo.InvariantCulture, $"title: {card.Title}\n")
          .Append(CultureInfo.InvariantCulture, $"agent: {agentReport?.Agent}\n")
          .Append(CultureInfo.InvariantCulture, $"commits: {string.Join(' ', ids)}\n")
          .Append(CultureInfo.InvariantCulture, $"repo: {(repo.Length > 0 ? repo : agentReport?.Repo)}\n")
          .Append(CultureInfo.InvariantCulture, $"date: {now:yyyy-MM-dd HH:mm}\n")
          .Append("read: false\n---\n\n");
        sb.Append("## Asked\n\n").Append(Or(description, "The card has no description.")).Append("\n\n");
        if (why.Length > 0) sb.Append("## Why it needs attention\n\n").Append(why).Append("\n\n");
        sb.Append("## Changed\n\n").Append(Or(changed, ids.Count > 0
            ? $"No agent report says. Commits naming {card.Id}: {string.Join(", ", ids)}."
            : "Nothing recorded: no agent report and no commit names this card.")).Append("\n\n");
        sb.Append("## Look at\n\n").Append(Or(look.Length > 0 ? look : how, "Nothing written down: the card has no How to check section.")).Append("\n\n");
        if (look.Length > 0 && how.Length > 0) sb.Append("### How to check (from the card)\n\n").Append(how).Append("\n\n");
        sb.Append("## Checked\n\n").Append(Or(checkedText, "No agent report says what was verified, so treat it as unchecked.")).Append("\n\n");
        if (qaNotes.Length > 0) sb.Append("## Earlier QA notes\n\n").Append(qaNotes).Append("\n\n");
        sb.Append("## Decision\n\n");
        if (CardDecision.Read(cardText) is { Valid: true } asked)
        {
            sb.Append("**Question:** ").Append(asked.Question).Append("\n\n");
            foreach (var o in asked.Options)
                sb.Append("- **").Append(o.Label).Append("**").Append(o.Recommended ? " (recommended)" : "").Append(' ').Append(o.ActionText)
                  .Append(o.Description.Length > 0 ? ": " + o.Description : "").Append('\n');
            if (asked.Context.Length > 0) sb.Append("\n**Context:** ").Append(asked.Context).Append('\n');
            sb.Append("\nPick an option on the card (Open card): its panel shows them as buttons.\n\n");
        }
        else sb.Append("**Recommendation:** ").Append(Recommendation(how, checkedText, agentReport is not null)).Append("\n\n");
        sb
          .Append("- [ ] Approve (Approve in Reports moves the card to Done)\n")
          .Append("- [ ] Send back (Send back in Reports puts your notes in the card and starts an agent on them)\n\n")
          .Append("Notes:\n");
        return sb.ToString();
    }

    static string Recommendation(string how, string checkedText, bool hasAgentReport) =>
        !hasAgentReport && how.Length == 0 ? "Look at the card and its commits before approving: nothing here says what was done or how to try it."
        : checkedText.Length == 0 ? "Try it before approving: nothing says what was verified."
        : "Approve if what the Look at section describes behaves as written; send it back with notes if not.";

    public static string? Write(IFileStore files, string folder, Card card, string cardFile, string repo, DateTime now, TimeSpan within)
    {
        var existing = ReportStore.List(folder, files).Where(r => r.Card == card.Id).ToList();
        if (Recent(existing, card.Id, within, now) is not null) return null;
        string text;
        try { text = files.ReadAllText(cardFile); } catch (IOException) { text = ""; }
        var agentReport = existing.Where(r => r.Qa && r.Decision.Length == 0).OrderByDescending(r => r.Date, StringComparer.Ordinal).FirstOrDefault();
        var report = Build(card, text, CommitsFor(repo, card.Id), repo, agentReport, now);
        files.CreateDirectory(folder);
        var file = Path.Combine(folder, FileName(card.Id, now));
        files.WriteAllText(file, report);
        return file;
    }

    public static string? WriteFlowQa(IFileStore files, string folder, Card card, string repo, DateTime now, string agent, string message)
    {
        if (message.Trim().Length == 0) return null;
        var file = Path.Combine(folder, FileName(card.Id, now));
        if (files.Exists(file)) return null;
        var commits = CommitsFor(repo, card.Id);
        var sb = new StringBuilder();
        sb.Append("---\nstatus: qa\n")
          .Append(CultureInfo.InvariantCulture, $"card: {card.Id}\n")
          .Append(CultureInfo.InvariantCulture, $"title: {card.Title}\n")
          .Append(CultureInfo.InvariantCulture, $"agent: {agent}\n")
          .Append(CultureInfo.InvariantCulture, $"commits: {string.Join(' ', commits)}\n")
          .Append(CultureInfo.InvariantCulture, $"repo: {repo}\n")
          .Append(CultureInfo.InvariantCulture, $"date: {now:yyyy-MM-dd HH:mm}\n")
          .Append("read: false\n---\n\n");
        if (commits.Count > 0) sb.Append("## Changed\n\n").Append(CultureInfo.InvariantCulture, $"Commits naming {card.Id}: {string.Join(", ", commits)}.").Append("\n\n");
        sb.Append("## Checked\n\n").Append(message.Replace("\r\n", "\n").Trim()).Append('\n');
        files.CreateDirectory(folder);
        files.WriteAllText(file, sb.ToString());
        return file;
    }

    public const string ArchiveFolder = "archive";

    public static List<AgentReport> Archive(IFileStore files, string folder, string card, TimeProvider? clock = null)
    {
        var moved = new List<AgentReport>();
        foreach (var r in ReportStore.List(folder, files).Where(r => r.Card == card && r.Qa))
        {
            try
            {
                if (r.Decision.Length == 0 || r.Decision == Pending) Settle(files, r.File, Approved, "");
                var archive = Path.Combine(folder, ArchiveFolder);
                files.CreateDirectory(archive);
                var to = Path.Combine(archive, Path.GetFileName(r.File));
                if (files.Exists(to)) to = Path.Combine(archive, (clock ?? TimeProvider.System).GetLocalNow().ToString("HHmmssfff", CultureInfo.InvariantCulture) + "-" + Path.GetFileName(r.File));
                DargSync.Deleting(r.File);
                files.Move(r.File, to, false);
                moved.Add(r with { File = to });
            }
            catch (Exception e) when (e is IOException or UnauthorizedAccessException) { }
        }
        return moved;
    }

    public static string? WriteDone(IFileStore files, string folder, Card card, string cardFile, string repo, DateTime now, IReadOnlyList<AgentReport> archived, TimeSpan within, string? docs = null)
    {
        var since = archived.Select(r => DateTime.TryParse(r.Date, CultureInfo.InvariantCulture, DateTimeStyles.None, out var d) ? d : (DateTime?)null).Where(d => d is not null).DefaultIfEmpty(null).Max();
        bool Counts(AgentReport r) => r.Card == card.Id && r.Kind == ReportKind.Finished
            && DateTime.TryParse(r.Date, CultureInfo.InvariantCulture, DateTimeStyles.None, out var d) && (since is { } s ? d >= s - TimeSpan.FromMinutes(1) : now - d <= within && now >= d - TimeSpan.FromMinutes(1));
        if (ReportStore.List(folder, files).Any(Counts)) return null;
        string text;
        try { text = files.ReadAllText(cardFile); } catch (IOException) { text = ""; }
        var qa = archived.OrderByDescending(r => r.Date, StringComparer.Ordinal).FirstOrDefault();
        var commits = qa?.Commits is { Count: > 0 } c ? c : CommitsFor(repo, card.Id);
        var file = Path.Combine(folder, $"{now:yyyyMMdd-HHmm}-{card.Id}.md");
        if (files.Exists(file)) return null;
        files.CreateDirectory(folder);
        files.WriteAllText(file, BuildDone(card, text, commits, repo, qa, now, DocsFor(repo.Length > 0 ? repo : qa?.Repo ?? "", commits, docs)));
        return file;
    }

    public static (int Archived, int Written) CleanUp(IFileStore files, string folder, IEnumerable<(Card Card, string File)> doneCards, Func<Card, string> repoFor, DateTime now, string? docs = null)
    {
        int archived = 0, written = 0;
        var inArchive = files.DirectoryExists(Path.Combine(folder, ArchiveFolder)) ? ReportStore.List(Path.Combine(folder, ArchiveFolder), files).Where(r => r.Qa).ToList() : [];
        foreach (var (card, file) in doneCards)
        {
            var moved = Archive(files, folder, card.Id);
            var before = inArchive.Where(r => r.Card == card.Id).ToList();
            if (moved.Count == 0 && before.Count == 0) continue;
            archived += moved.Count;
            if (WriteDone(files, folder, card, file, repoFor(card), now, [.. moved, .. before], TimeSpan.MaxValue, docs) is not null) written++;
        }
        return (archived, written);
    }

    public static string BuildDone(Card card, string cardText, IReadOnlyList<string> commits, string repo, AgentReport? qa, DateTime now, IReadOnlyList<string>? docs = null)
    {
        static string Or(string s, string none) => s.Trim().Length > 0 ? s.Trim() : none;
        var body = qa?.Body ?? "";
        var asked = Or(Section(cardText, "Description"), card.Description);
        var changed = Section(body, "Changed");
        var checkedText = Section(body, "Checked");
        var notes = Section(cardText, "QA notes");
        var sb = new StringBuilder();
        sb.Append("---\n")
          .Append(CultureInfo.InvariantCulture, $"card: {card.Id}\n")
          .Append(CultureInfo.InvariantCulture, $"title: {card.Title}\n")
          .Append(CultureInfo.InvariantCulture, $"agent: {qa?.Agent}\n")
          .Append(CultureInfo.InvariantCulture, $"commits: {string.Join(' ', commits)}\n")
          .Append(CultureInfo.InvariantCulture, $"repo: {(repo.Length > 0 ? repo : qa?.Repo)}\n")
          .Append(CultureInfo.InvariantCulture, $"date: {now:yyyy-MM-dd HH:mm}\n")
          .Append("read: false\n---\n\n");
        sb.Append("## Asked\n\n").Append(Or(asked, "The card has no description.")).Append("\n\n");
        sb.Append("## Done\n\n").Append(Or(changed, commits.Count > 0 ? $"Commits naming {card.Id}: {string.Join(", ", commits)}." : "Nothing recorded: no QA report and no commit names this card."));
        if (checkedText.Length > 0) sb.Append("\n\nChecked: ").Append(checkedText);
        if (DocsLine(docs ?? []) is { Length: > 0 } docsLine) sb.Append("\n\n").Append(docsLine);
        if (qa is not null) sb.Append("\n\nMoved to Done, so its QA report is in the reports archive folder.");
        sb.Append("\n\n## Left\n\n").Append(notes.Length > 0 ? "None. QA notes along the way:\n\n" + notes : "None.").Append('\n');
        return sb.ToString();
    }

    public static void Settle(IFileStore files, string file, string decision, string notes)
    {
        if (!files.Exists(file) && Path.GetDirectoryName(file) is { } dir && files.Exists(Path.Combine(dir, ArchiveFolder, Path.GetFileName(file))))
            file = Path.Combine(dir, ArchiveFolder, Path.GetFileName(file));
        var text = files.ReadAllText(file).Replace("\r\n", "\n");
        text = DecisionLine().IsMatch(text) ? DecisionLine().Replace(text, $"decision: {decision}", 1)
            : Regex.Replace(text, "^(status:.*)$", "$1\ndecision: " + decision, RegexOptions.Multiline);
        var box = decision == Approved ? "- [ ] Approve" : decision == SentBack ? "- [ ] Send back" : null;
        var at = box is null ? -1 : text.IndexOf(box, StringComparison.Ordinal);
        if (at >= 0) text = text[..(at + 3)] + "x" + text[(at + 4)..];
        var n = text.LastIndexOf("\nNotes:", StringComparison.Ordinal);
        if (n >= 0) text = text[..n] + $"\nNotes: {notes.Trim()}\n";
        files.WriteAllText(file, text);
    }

    [GeneratedRegex(@"^decision\s*:.*$", RegexOptions.Multiline)]
    private static partial Regex DecisionLine();
}
