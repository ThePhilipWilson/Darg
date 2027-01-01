using System.Globalization;
using System.Text;
using System.Text.RegularExpressions;

namespace Darg.Core.Planning;

public sealed record FlowStage(string Role, string Brief, string? SendsBackTo = null)
{
    public bool Checks => SendsBackTo is not null;
}

public sealed record Flow(string Name, string Description, IReadOnlyList<FlowStage> Stages, int MaxRounds, string? File = null, string? Project = null,
    bool DoneOnPass = false)
{
    public bool Shared => Project is null;
    public override string ToString() => Shared ? Name : Name + " · this project";
}

public enum Verdict { None, Pass, Fail, Inconclusive }

public static partial class FlowStore
{
    public static string Folder(string instanceFolder) => SyncedFolder.File("flows", instanceFolder);

    public static string ProjectFolder(string projectId, string instanceFolder, IFileStore? files = null) =>
        Path.Combine(ProjectData.Root(projectId, instanceFolder, files), "flows");

    public static List<Flow> ForProject(string projectId, IFileStore files, string instanceFolder) =>
        ForProject(projectId, files, Folder(instanceFolder), ProjectFolder(projectId, instanceFolder));

    public static List<Flow> ForProject(string projectId, IFileStore files, string sharedFolder, string projectFolder)
    {
        var own = Read(projectFolder, files).Select(f => f with { Project = projectId }).ToList();
        return List(files, sharedFolder).Where(s => !own.Any(o => Same(o.Name, s.Name))).Concat(own)
            .OrderBy(f => f.Name, StringComparer.OrdinalIgnoreCase).ToList();
    }

    public static List<Flow> List(IFileStore files, string folder)
    {
        WriteStarters(folder, files);
        return Read(folder, files).OrderBy(f => f.Name, StringComparer.OrdinalIgnoreCase).ToList();
    }

    public const string FullSweepName = "Full sweep";
    public const string NoFlow = "none";

    public static string? DefaultName(string? setting) =>
        string.IsNullOrWhiteSpace(setting) ? FullSweepName : setting.Trim().Equals(NoFlow, StringComparison.OrdinalIgnoreCase) ? null : setting.Trim();

    public static readonly IReadOnlyList<(string File, string Text)> Starters =
        [("designer-engineer-qa.md", Starter), ("full-sweep.md", FullSweep)];

    public const string StartersFile = ".starters";

    static void WriteStarters(string folder, IFileStore files)
    {
        try
        {
            var list = Path.Combine(folder, StartersFile);
            var isNew = !files.DirectoryExists(folder);
            files.CreateDirectory(folder);
            var written = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            if (files.Exists(list)) written.UnionWith(files.ReadAllLines(list).Select(l => l.Trim()).Where(l => l.Length > 0));
            else if (!isNew) written.Add(Starters[0].File);
            var added = false;
            foreach (var (file, text) in Starters)
            {
                if (!written.Add(file)) continue;
                var path = Path.Combine(folder, file);
                if (!files.Exists(path)) files.WriteAllText(path, text);
                added = true;
            }
            if (added || !files.Exists(list)) files.WriteAllLines(list, written.Order(StringComparer.OrdinalIgnoreCase));
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException) { }
    }

    static List<Flow> Read(string folder, IFileStore files)
    {
        var flows = new List<Flow>();
        if (!files.DirectoryExists(folder)) return flows;
        foreach (var f in files.Files(folder, "*.md").Where(f => !MineCopy.Is(f)))
            try { if (Parse(files.ReadAllText(f), f) is { } flow) flows.Add(flow); }
            catch (IOException) { }
        return flows;
    }

    public static Flow? Parse(string text, string? file = null)
    {
        var lines = text.Replace("\r\n", "\n").Split('\n');
        string name = file is null ? "Flow" : Path.GetFileNameWithoutExtension(file);
        var description = new List<string>();
        var rounds = 2;
        var doneOnPass = false;
        var stages = new List<FlowStage>();
        string? role = null, back = null;
        var brief = new List<string>();

        void EndStage()
        {
            if (role is not null) stages.Add(new FlowStage(role, string.Join("\n", brief).Trim(), back));
            role = null; back = null; brief.Clear();
        }

        foreach (var line in lines)
        {
            if (line.StartsWith("## ", StringComparison.Ordinal)) { EndStage(); role = line[3..].Trim(); continue; }
            if (role is null)
            {
                if (line.StartsWith("# ", StringComparison.Ordinal)) name = line[2..].Trim();
                else if (RoundsLine().Match(line) is { Success: true } m) rounds = int.Parse(m.Groups[1].Value, CultureInfo.InvariantCulture);
                else if (OnPassLine().Match(line) is { Success: true } op) doneOnPass = op.Groups[1].Value.Contains("done", StringComparison.OrdinalIgnoreCase);
                else if (line.Trim().Length > 0) description.Add(line.Trim());
                continue;
            }
            if (back is null && brief.Count(b => b.Trim().Length > 0) == 0 && BackLine().Match(line) is { Success: true } b2)
                back = b2.Groups[1].Value.Trim();
            else brief.Add(line);
        }
        EndStage();
        if (stages.Count == 0) return null;
        stages = stages.Select((s, i) => s.Checks && !stages.Take(i).Any(p => Same(p.Role, s.SendsBackTo!)) ? s with { SendsBackTo = null } : s).ToList();
        return new Flow(name, string.Join(" ", description), stages, Math.Clamp(rounds, 0, 10), file, DoneOnPass: doneOnPass);
    }

    public static int IndexOf(Flow flow, string role) => flow.Stages.ToList().FindIndex(s => Same(s.Role, role));

    static bool Same(string a, string b) => string.Equals(a.Trim(), b.Trim(), StringComparison.OrdinalIgnoreCase);

    [GeneratedRegex(@"^\s*Max rounds:\s*(\d+)\s*$", RegexOptions.IgnoreCase)] private static partial Regex RoundsLine();
    [GeneratedRegex(@"^\s*Sends back to:\s*(.+)$", RegexOptions.IgnoreCase)] private static partial Regex BackLine();
    [GeneratedRegex(@"^\s*On pass:\s*(.+)$", RegexOptions.IgnoreCase)] private static partial Regex OnPassLine();
    [GeneratedRegex(@"VERDICT:\s*\**\s*(PASS|FAIL|INCONCLUSIVE)", RegexOptions.IgnoreCase)] private static partial Regex VerdictLine();

    public static Verdict VerdictOf(string report)
    {
        var all = VerdictLine().Matches(report);
        if (all.Count == 0) return Verdict.None;
        var last = all[^1].Groups[1].Value;
        return last.Equals("PASS", StringComparison.OrdinalIgnoreCase) ? Verdict.Pass
            : last.Equals("INCONCLUSIVE", StringComparison.OrdinalIgnoreCase) ? Verdict.Inconclusive : Verdict.Fail;
    }

    public static bool HasEvidence(string report)
    {
        var m = EvidenceHeading().Match(report);
        if (!m.Success) return false;
        var rest = report[(m.Index + m.Length)..];
        var level = m.Value.TakeWhile(c => c == '#').Count();
        var next = Regex.Match(rest, @"^#{1," + level + @"}[ \t]+\S", RegexOptions.Multiline);
        return (next.Success ? rest[..next.Index] : rest).Split('\n').Any(l => l.Trim().Length > 0 && !VerdictLine().IsMatch(l));
    }

    [GeneratedRegex(@"^#{1,6}[ \t]*Evidence[ \t]*:?[ \t]*\r?$", RegexOptions.IgnoreCase | RegexOptions.Multiline)] private static partial Regex EvidenceHeading();

    public const string EvidenceRule =
        "A PASS counts only with an `## Evidence` section in the same message: each check as a line under `### Checked`, giving the command you ran " +
        "(or the file you read), what it printed (trimmed), and what the task required of it, and tagged [ran] when you ran it, [read] when you only read the code or a file, " +
        "or [said] when you are repeating what the engineer reported; then a `### Not checked` list of what you could not or did not check and why (write `None` if nothing). " +
        "A PASS with no Evidence section is not taken as a verdict: you will be asked once to add it.";

    public const string EvidenceAsk =
        "Your PASS has no `## Evidence` section, so it does not count yet. Reply with it now, then end with `VERDICT: PASS` (or `VERDICT: FAIL` if it no longer holds). " +
        "Under `### Checked` list each check: the command you ran or file you read, what it printed (trimmed), and what the task required, each tagged [ran], [read] or [said]. " +
        "Then add a `### Not checked` list (or `None`). Do not change any code.";

    public static bool AsksToStop(string report) => StopLine().IsMatch(report);
    [GeneratedRegex(@"^\W*FLOW:\s*STOP\b", RegexOptions.IgnoreCase | RegexOptions.Multiline)] private static partial Regex StopLine();

    public static string StagePrompt(Flow flow, int stage, string task, IReadOnlyList<(string Role, string Report)> handoffs, string? weakening = null)
    {
        var s = flow.Stages[stage];
        var sb = new StringBuilder();
        sb.AppendLine($"You are the {s.Role} in a multi-agent flow, \"{flow.Name}\": " +
                      string.Join(" → ", flow.Stages.Select(x => x.Role)) + $". You are stage {stage + 1} of {flow.Stages.Count}.");
        sb.AppendLine("The flow runs on its own: each stage's last message is handed to the next. Decide for yourself rather than asking; " +
                      "only use AskUserQuestion if you truly can't go on without an answer. If the flow can't succeed whatever you do " +
                      "(the task or the briefs contradict each other, or what's needed is outside every stage's reach), end your message " +
                      "with a line reading `FLOW: STOP` and say why: the flow stops there instead of going round again.");
        sb.AppendLine();
        sb.AppendLine(CultureInfo.InvariantCulture, $"## Your brief ({s.Role})");
        sb.AppendLine(s.Brief);
        if (s.Checks)
        {
            sb.AppendLine();
            sb.AppendLine($"End your last message with a line reading exactly `VERDICT: PASS`, `VERDICT: FAIL` or `VERDICT: INCONCLUSIVE`. On FAIL the {s.SendsBackTo} " +
                          "gets your report to fix what you found, so make it specific: what is wrong, where, and how you saw it. " +
                          "If you could not drive what you needed to check (a UI you can't reach, a device, missing data), say `VERDICT: INCONCLUSIVE` " +
                          "with why and what you could not check, instead of guessing PASS or spending a FAIL round on it: the card then goes to the person, with no send-back. " + EvidenceRule);
            if (!string.IsNullOrWhiteSpace(weakening)) sb.AppendLine(weakening.Trim());
        }
        sb.AppendLine();
        sb.AppendLine("## The task");
        sb.AppendLine(task.Trim());
        foreach (var (role, report) in handoffs)
        {
            sb.AppendLine();
            sb.AppendLine(CultureInfo.InvariantCulture, $"## Handed on by the {role}");
            sb.AppendLine(report.Trim());
        }
        return sb.ToString().TrimEnd();
    }

    public static string SendBackPrompt(string checker, string report, int round, int maxRounds) =>
        $"The {checker} sent this back (round {round} of {maxRounds}). Fix what it found, then end with a report of what you changed, " +
        $"as before; it goes to the {checker} again.\n\n" +
        (round >= ReportStore.PremiseRounds ? ReportStore.PremiseStep + "\n\n" : "") +
        $"## The {checker}'s report\n{report.Trim()}";

    public static string RecheckPrompt(string fixer, string report) =>
        $"The {fixer} has made changes after your report. Check again, the same way, and end with `VERDICT: PASS`, `VERDICT: FAIL` or `VERDICT: INCONCLUSIVE`. {EvidenceRule}\n\n" +
        $"## The {fixer}'s report\n{report.Trim()}";

    public static string CardFinish(Flow flow) =>
        $"This card is worked through the flow \"{flow.Name}\" ({string.Join(" → ", flow.Stages.Select(s => s.Role))}). " +
        "Don't move the card to QA, For Human Attention or done yourself, and write no report: Darg moves it to done " +
        $"when the {flow.Stages[^1].Role} passes it, and writes the report.";

    public const string FullSweep = """
        # Full sweep
        Takes a card all the way to done: an engineer does the work, QA checks it and sends it back until it passes, then Darg moves the card to done.
        Max rounds: 3
        On pass: done

        ## Engineer
        Do what the task asks, following the project's CLAUDE.md: make the change, add or update the tests that pin it down,
        build, run the project's whole test suite, and commit, merge and push as the task's rules say.
        Don't move the card and write no report: QA checks your work next, and Darg moves the card to done once QA passes.
        Your last message goes to QA: what you changed, where (files, branch, commit ids), how you checked it, and anything
        you didn't do or couldn't check.

        ## QA
        Sends back to: Engineer
        Check the engineer's work against the task, all of what it asks for. Don't fix anything yourself and don't move the card.
        Read the diff, build, run the project's whole test suite, and where you can, run the app and try what the task describes.
        PASS only when all of it is done, works and the tests pass. Otherwise FAIL, saying what is wrong, where, and how you saw it.
        FAIL only for a problem you can show with a command and its output against what the card asked for;
        a worry, style point or out-of-scope issue becomes a follow-up card and does not fail the card.
        If you could not drive something the task needs checked (a UI you can't reach, a device, missing data), that is INCONCLUSIVE, not PASS and not FAIL:
        say what you could not check and why, and the card goes to the person to decide.
        Back a PASS with an `## Evidence` section: each check under `### Checked` as the command you ran, what it printed (trimmed)
        and what the task required, tagged [ran], [read] or [said], then a `### Not checked` list. A PASS without it is sent back once.
        """;

    public const string Starter = """
        # Designer, engineer, QA
        A designer specifies the change, an engineer builds it, QA checks it and sends it back if it falls short.
        Max rounds: 2

        ## Designer
        Work out what should be built for the task: read the code and docs it touches, then write the spec.
        Don't change any code. Your last message is the whole hand-off to the engineer, so put the spec in it:
        what the change is, how it should look and behave, the files likely involved, edge cases, and how to tell it works.

        ## Engineer
        Build what the designer specified, following the project's CLAUDE.md. Build and run the tests.
        If the spec is wrong somewhere, do the right thing and say why. Commit your work if the project's rules say to.
        Your last message goes to QA: what you changed, where, how you checked it, and anything you didn't do.

        ## QA
        Sends back to: Engineer
        Check the engineer's work against the designer's spec and the task. Don't fix anything yourself.
        Read the diff, build, run the tests, and where you can, run the app and look. Report what you checked and what you found.
        """;
}
