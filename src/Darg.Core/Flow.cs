using System.Globalization;
using System.Text;
using System.Text.RegularExpressions;

namespace Darg.Core.Planning;

/// <summary>One role in a flow: its name and its brief. A checking stage (QA) ends with a verdict, and on
/// a fail the flow goes back to <see cref="SendsBackTo"/> with its report.</summary>
public sealed record FlowStage(string Role, string Brief, string? SendsBackTo = null)
{
    public bool Checks => SendsBackTo is not null;
}

/// <summary>A multi-agent flow: stages run one after another, each its own agent, each handed the task and
/// what the stages before it reported. Kept as a markdown file, one per flow, in the instance's flows folder:
/// <code>
/// # Designer, engineer, QA
/// What it's for, in a line.
/// Max rounds: 2
///
/// ## Designer
/// The brief…
///
/// ## QA
/// Sends back to: Engineer
/// The brief…
/// </code>
/// An <c>On pass: done</c> line among the head's (WOR-0253) makes it a flow that takes a card to done: run on a card, its
/// stages are told not to move the card, and Darg moves it to its board's done column when the flow ends with its last
/// stage passing.</summary>
/// <param name="Project">The project it belongs to, when it is one project's own (its flows folder); null for a flow shared by all.</param>
public sealed record Flow(string Name, string Description, IReadOnlyList<FlowStage> Stages, int MaxRounds, string? File = null, string? Project = null,
    bool DoneOnPass = false)
{
    public bool Shared => Project is null;
    public override string ToString() => Shared ? Name : Name + " · this project";
}

public enum Verdict { None, Pass, Fail }

public static partial class FlowStore
{
    /// <summary>The shared flows, in the instance's <see cref="SyncedFolder"/> (PER-0001).</summary>
    public static string Folder(string instanceFolder) => SyncedFolder.File("flows", instanceFolder);

    /// <summary>One project's own flows (WOR-0077), beside its artifacts and reports; not made until a flow is written there.</summary>
    public static string ProjectFolder(string projectId, string instanceFolder) =>
        Path.Combine(ProjectData.Root(projectId, instanceFolder), "flows");

    /// <summary><see cref="ForProject(string, IFileStore, string, string)"/> in the instance's own folders.</summary>
    public static List<Flow> ForProject(string projectId, IFileStore files, string instanceFolder) =>
        ForProject(projectId, files, Folder(instanceFolder), ProjectFolder(projectId, instanceFolder));

    /// <summary>The flows a project can run: the shared ones and its own, by name. A project's flow with the
    /// same name as a shared one stands in for it there.</summary>
    public static List<Flow> ForProject(string projectId, IFileStore files, string sharedFolder, string projectFolder)
    {
        var own = Read(projectFolder, files).Select(f => f with { Project = projectId }).ToList();
        return List(files, sharedFolder).Where(s => !own.Any(o => Same(o.Name, s.Name))).Concat(own)
            .OrderBy(f => f.Name, StringComparer.OrdinalIgnoreCase).ToList();
    }

    /// <summary>The flows on file, by name. Each starter flow (<see cref="Starters"/>) is written there once, the first
    /// time the folder is read without it, so there is always one to run and one to copy; one deleted afterwards stays
    /// deleted (the starters written are listed in <see cref="StartersFile"/>).</summary>
    public static List<Flow> List(IFileStore files, string folder)
    {
        WriteStarters(folder, files);
        return Read(folder, files).OrderBy(f => f.Name, StringComparer.OrdinalIgnoreCase).ToList();
    }

    /// <summary>The starter that takes a card to done (WOR-0253): what a new queue works its cards with.</summary>
    public const string FullSweepName = "Full sweep";
    /// <summary>The <see cref="ProjectConfig.DefaultFlow"/> that means no flow: the plain card agent (WOR-0268).</summary>
    public const string NoFlow = "none";

    /// <summary>The flow name a project's cards run when started without one: its setting, else Full sweep; null for the plain agent.</summary>
    public static string? DefaultName(string? setting) =>
        string.IsNullOrWhiteSpace(setting) ? FullSweepName : setting.Trim().Equals(NoFlow, StringComparison.OrdinalIgnoreCase) ? null : setting.Trim();

    /// <summary>The starter flows by file name, in the order they were added. A folder made before the list existed had
    /// only the first.</summary>
    public static readonly IReadOnlyList<(string File, string Text)> Starters =
        [("designer-engineer-qa.md", Starter), ("full-sweep.md", FullSweep)];

    /// <summary>The file in a flows folder naming the starters written there, one file name a line.</summary>
    public const string StartersFile = ".starters";

    static void WriteStarters(string folder, IFileStore files)
    {
        try
        {
            var list = Path.Combine(folder, StartersFile);
            var isNew = !files.DirectoryExists(folder);
            files.CreateDirectory(folder);
            // a folder from before the list was made with the first starter, which may since have been deleted on purpose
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

    /// <summary>A flow from its file's text; null when it has no stages.</summary>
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
        // a stage can only send back to a stage before it; anything else is ignored rather than looping forever
        stages = stages.Select((s, i) => s.Checks && !stages.Take(i).Any(p => Same(p.Role, s.SendsBackTo!)) ? s with { SendsBackTo = null } : s).ToList();
        return new Flow(name, string.Join(" ", description), stages, Math.Clamp(rounds, 0, 10), file, DoneOnPass: doneOnPass);
    }

    public static int IndexOf(Flow flow, string role) => flow.Stages.ToList().FindIndex(s => Same(s.Role, role));

    static bool Same(string a, string b) => string.Equals(a.Trim(), b.Trim(), StringComparison.OrdinalIgnoreCase);

    [GeneratedRegex(@"^\s*Max rounds:\s*(\d+)\s*$", RegexOptions.IgnoreCase)] private static partial Regex RoundsLine();
    [GeneratedRegex(@"^\s*Sends back to:\s*(.+)$", RegexOptions.IgnoreCase)] private static partial Regex BackLine();
    [GeneratedRegex(@"^\s*On pass:\s*(.+)$", RegexOptions.IgnoreCase)] private static partial Regex OnPassLine();
    [GeneratedRegex(@"VERDICT:\s*\**\s*(PASS|FAIL)", RegexOptions.IgnoreCase)] private static partial Regex VerdictLine();

    /// <summary>What a checking stage decided: the last VERDICT: PASS or FAIL in its report.</summary>
    public static Verdict VerdictOf(string report)
    {
        var all = VerdictLine().Matches(report);
        if (all.Count == 0) return Verdict.None;
        return all[^1].Groups[1].Value.Equals("PASS", StringComparison.OrdinalIgnoreCase) ? Verdict.Pass : Verdict.Fail;
    }

    /// <summary>Whether a stage said the flow can't succeed (a FLOW: STOP line).</summary>
    public static bool AsksToStop(string report) => StopLine().IsMatch(report);
    [GeneratedRegex(@"^\W*FLOW:\s*STOP\b", RegexOptions.IgnoreCase | RegexOptions.Multiline)] private static partial Regex StopLine();

    /// <summary>The first message to a stage's agent: who it is in the flow, the task, and the reports
    /// handed on so far (role, report), oldest first.</summary>
    public static string StagePrompt(Flow flow, int stage, string task, IReadOnlyList<(string Role, string Report)> handoffs)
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
            sb.AppendLine($"End your last message with a line reading exactly `VERDICT: PASS` or `VERDICT: FAIL`. On FAIL the {s.SendsBackTo} " +
                          "gets your report to fix what you found, so make it specific: what is wrong, where, and how you saw it.");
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

    /// <summary>The message to a stage being sent back: the checker's report to act on.</summary>
    public static string SendBackPrompt(string checker, string report, int round, int maxRounds) =>
        $"The {checker} sent this back (round {round} of {maxRounds}). Fix what it found, then end with a report of what you changed, " +
        $"as before; it goes to the {checker} again.\n\n## The {checker}'s report\n{report.Trim()}";

    /// <summary>The message to a checker after a fix: look again.</summary>
    public static string RecheckPrompt(string fixer, string report) =>
        $"The {fixer} has made changes after your report. Check again, the same way, and end with `VERDICT: PASS` or `VERDICT: FAIL`.\n\n" +
        $"## The {fixer}'s report\n{report.Trim()}";

    /// <summary>What a card's stages are told about the card when the flow takes it to done (<see cref="Flow.DoneOnPass"/>),
    /// in place of the usual rules for moving it to QA or done: Darg moves it, so no stage does.</summary>
    public static string CardFinish(Flow flow) =>
        $"This card is worked through the flow \"{flow.Name}\" ({string.Join(" → ", flow.Stages.Select(s => s.Role))}). " +
        "Don't move the card to QA, For Human Attention or done yourself, and write no report: Darg moves it to done " +
        $"when the {flow.Stages[^1].Role} passes it, and writes the report.";

    /// <summary>WOR-0253: the starter a new queue works its cards with. Takes a card all the way to done: an engineer does
    /// the work, QA checks it and sends it back until it passes, and Darg moves the card to done.</summary>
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
