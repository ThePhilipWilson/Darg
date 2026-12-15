using System.Globalization;
using System.Text.RegularExpressions;

namespace Darg.Core.Agents;

/// <summary>A named model and effort for a kind of job ("Quick: haiku, low"), and what it's for, in words
/// Haiku reads when it picks one. <see cref="Hooks"/> false (a <c>Hooks: off</c> line, WOR-0236): its sessions start
/// without the person's Claude Code hooks (<see cref="ModelProfiles.NoHooksArgs"/>), keeping their permissions.</summary>
public sealed record ModelProfile(string Name, string Model, string Effort, string UseFor, bool Hooks = true, bool Mcp = true)
{
    /// <summary>"opus, effort high"; "your default model" for a profile that leaves both to the person's settings;
    /// ", no hooks" after either when its hooks are off.</summary>
    public string Summary
    {
        get
        {
            var model = Model == AgentChoices.Default ? "default model" : Model;
            var text = Effort == AgentChoices.Default ? model : $"{model}, effort {Effort}";
            if (!Hooks) text += ", no hooks";
            return Mcp ? text : text + ", no MCP servers";
        }
    }
}

/// <summary>A rule: a job whose <see cref="Key"/> (kind, purpose, type, label, role or project) is <see cref="Value"/> gets <see cref="Profile"/>.</summary>
public sealed record ProfileRule(string Key, string Value, string Profile)
{
    public override string ToString() => $"{Key}: {Value}";
}

/// <summary>The instance's profiles and rules. <see cref="AskHaiku"/>: when no rule matches, Haiku reads the
/// task and picks; <see cref="Otherwise"/> is the profile when it doesn't (null: the person's own settings).</summary>
public sealed record ProfileSet(IReadOnlyList<ModelProfile> Profiles, IReadOnlyList<ProfileRule> Rules, bool AskHaiku, string? Otherwise)
{
    public static readonly ProfileSet None = new([], [], false, null);

    /// <summary>A hash of the profiles.md text it was read from (<see cref="ModelProfiles.Parse"/>), so a kept Haiku pick
    /// (WOR-0321, <see cref="ModelProfiles.PickCache"/>) is asked again once the file is edited; empty when not read from text.</summary>
    public string Stamp { get; init; } = "";

    public ModelProfile? Find(string? name) =>
        name is null ? null : Profiles.FirstOrDefault(p => p.Name.Equals(name.Trim(), StringComparison.OrdinalIgnoreCase));
}

/// <summary>What an agent is being started for: what the rules look at, and the words Haiku reads.</summary>
/// <param name="Kind">One of <see cref="JobKinds"/>.</param>
/// <param name="Text">The task in plain words (a card's title and description, not the house rules around it).</param>
/// <param name="Purpose">What the agent does with it (<see cref="AgentPurposes"/>: work, qa, rework, improve…), which a
/// card's agents differ by while their text is the card's (WOR-0263); a rule can match it and Haiku is told it.</param>
/// <param name="FavourSonnet">The project's setting (WOR-0289, <see cref="ModelProfiles.ByBias"/>).</param>
public sealed record AgentJob(string Kind, string Text, string? CardType = null, IReadOnlyList<string>? Labels = null,
    string? Role = null, string? Project = null, string? Profile = null, string? Purpose = null, bool FavourSonnet = false);

public static class JobKinds
{
    /// <summary>Chat: started from the Agents view's box. Card: Work on a card. Flow: a stage of a flow. Fettle: a Fettle chat.
    /// Plan: a planner drafting a plan from a line (WOR-0176).</summary>
    public const string Chat = "chat", Card = "card", Flow = "flow", Fettle = "fettle", Plan = "plan";
}

/// <summary>The profile picked for a job and why ("rule type: Bug", or Haiku's reason).</summary>
public sealed record ProfilePick(ModelProfile Profile, string Why);

/// <summary>A pick under way (WOR-0233, <see cref="ModelProfiles.StartPick"/>). <see cref="Waiting"/> settles first: null when
/// no Haiku is asked (the pick is there or about to be), else what an agent starting meanwhile starts with.</summary>
public sealed record ProfilePicking(Task<ProfilePick?> Result, Task<HaikuWait?> Waiting)
{
    /// <summary>A pick that is (or will be) <paramref name="result"/>, with no Haiku to wait for.</summary>
    public static ProfilePicking Of(Task<ProfilePick?> result) => new(result, Task.FromResult<HaikuWait?>(null));
}

/// <summary>Haiku is picking: <see cref="NoHooks"/> when every profile it could pick has <c>Hooks: off</c>, so a session
/// started meanwhile starts without them too (one started with hooks is started again if the pick has them off).</summary>
public sealed record HaikuWait(bool NoHooks, bool NoMcp = false);

/// <summary>Model profiles (WOR-0034): each new agent starts on the model and effort that suit its job. The first
/// rule that matches wins; else Haiku reads the task and picks a profile by what each is for; else the
/// Otherwise profile, else the person's own settings. Kept as profiles.md in the instance folder, written the
/// first time with a starter set:
/// <code>
/// # Model profiles
/// Ask Haiku: yes
/// Otherwise: default
///
/// ## Quick
/// Model: haiku
/// Effort: low
/// Use for: small mechanical jobs…
///
/// ## Rules
/// - kind: fettle -> Standard
/// - label: deep -> Deep
/// </code></summary>
public static partial class ModelProfiles
{
    /// <summary>In the instance's <see cref="SyncedFolder"/> (PER-0001).</summary>
    public static string FilePath(string instanceFolder) => SyncedFolder.File("profiles.md", instanceFolder);

    /// <summary>The profiles on file; the starter set is written there the first time. Never throws: a file
    /// that can't be read means no profiles, and agents start on the person's own settings as before.</summary>
    public static ProfileSet Load(string instanceFolder)
    {
        try
        {
            var path = FilePath(instanceFolder);
            if (!File.Exists(path))
            {
                Directory.CreateDirectory(Path.GetDirectoryName(path)!);
                File.WriteAllText(path, Starter);
            }
            return Parse(File.ReadAllText(path));
        }
        catch (Exception) { return ProfileSet.None; }
    }

    public static ProfileSet Parse(string text)
    {
        var profiles = new List<ModelProfile>();
        var rules = new List<ProfileRule>();
        bool askHaiku = true;
        string? otherwise = null;
        string? section = null;
        string model = AgentChoices.Default, effort = AgentChoices.Default, useFor = "";
        bool hooks = true, mcp = true;

        void Close()
        {
            if (section is not null && !section.Equals("Rules", StringComparison.OrdinalIgnoreCase))
                profiles.Add(new ModelProfile(section, model, effort, useFor, hooks, mcp));
            model = effort = AgentChoices.Default;
            useFor = "";
            hooks = true;
            mcp = true;
        }

        foreach (var raw in text.Replace("\r\n", "\n").Split('\n'))
        {
            var line = raw.Trim();
            if (line.StartsWith("## ", StringComparison.Ordinal))
            {
                Close();
                section = line[3..].Trim();
                continue;
            }
            if (line.StartsWith('#') || line.Length == 0) continue;
            if (section is not null && section.Equals("Rules", StringComparison.OrdinalIgnoreCase))
            {
                if (RuleLine().Match(line) is { Success: true } r)
                    rules.Add(new ProfileRule(r.Groups[1].Value.ToLowerInvariant(), r.Groups[2].Value.Trim(), r.Groups[3].Value.Trim()));
                continue;
            }
            if (Field().Match(line) is not { Success: true } f) continue;
            var key = f.Groups[1].Value.Trim().ToLowerInvariant();
            var value = f.Groups[2].Value.Trim();
            if (section is null)
            {
                if (key == "ask haiku") askHaiku = !Regex.IsMatch(value, @"^(no|off|false)\b", RegexOptions.IgnoreCase);
                else if (key == "otherwise") otherwise = value.Equals(AgentChoices.Default, StringComparison.OrdinalIgnoreCase) ? null : value;
                continue;
            }
            switch (key)
            {
                case "model": model = value.Length == 0 ? AgentChoices.Default : value.ToLowerInvariant(); break;
                case "effort": effort = value.Length == 0 ? AgentChoices.Default : value.ToLowerInvariant(); break;
                case "use for": useFor = value; break;
                case "hooks": hooks = !Off().IsMatch(value); break;
                case "mcp": mcp = !Off().IsMatch(value); break;
            }
        }
        Close();
        // a rule naming a profile that isn't there is dropped, so it can't block the ones after it
        var set = new ProfileSet(profiles, [], askHaiku, otherwise) { Stamp = PickCache.Hash(text) };
        return set with { Rules = rules.Where(r => set.Find(r.Profile) is not null).ToList() };
    }

    /// <summary>The first rule that matches the job, or null.</summary>
    public static ProfilePick? ByRule(ProfileSet set, AgentJob job)
    {
        foreach (var rule in set.Rules)
        {
            bool Is(string? v) => v is not null && v.Trim().Equals(rule.Value, StringComparison.OrdinalIgnoreCase);
            var hit = rule.Key switch
            {
                "kind" => Is(job.Kind),
                "purpose" => Is(job.Purpose),
                "type" => Is(job.CardType),
                "label" => job.Labels?.Any(Is) == true,
                "role" => Is(job.Role),
                "project" => Is(job.Project),
                _ => false,
            };
            if (hit && set.Find(rule.Profile) is { } p)
                return job.FavourSonnet && rule.Key != "label" && ByBias(set, job, p) is { } held ? held : new ProfilePick(p, $"rule {rule}");
        }
        return job.FavourSonnet ? ByBias(set, job, null) : null;
    }

    /// <summary>WOR-0289, the project's Favour Sonnet: the profile on Sonnet (the first in the file), or null when there is none.</summary>
    public static ModelProfile? SonnetProfile(ProfileSet set) => set.Profiles.FirstOrDefault(p => p.Model == "sonnet");

    /// <summary>Whether the job is a smaller one than its card's words suggest: a QA, rework or improve agent, or a flow's QA stage.</summary>
    static bool IsCheckJob(AgentJob job) =>
        job.Purpose is AgentPurposes.Qa or AgentPurposes.Rework or AgentPurposes.Improve
        || job.Role is not null && job.Role.Trim().Equals("QA", StringComparison.OrdinalIgnoreCase);

    /// <summary>Favour Sonnet (WOR-0289): Opus was 71% of a 5-hour window's cost, mostly Deep flow-stage Engineer and QA agents.
    /// With the setting on, <paramref name="picked"/> (a rule's profile; null when no rule matched) that is dearer than Sonnet
    /// becomes the Sonnet profile, and a QA, rework or improve agent gets it with no model call; a <c>label</c> rule
    /// (the card's own ask) and a queue's named profile are never held back. Returns null when the pick stands:
    /// no Sonnet profile, the pick not dearer, or an ordinary job with no rule (Haiku is asked, told to lean to Sonnet,
    /// <see cref="BiasText"/>).</summary>
    public static ProfilePick? ByBias(ProfileSet set, AgentJob job, ModelProfile? picked)
    {
        if (!job.FavourSonnet || SonnetProfile(set) is not { } sonnet) return null;
        if (picked is not null) return Rank(picked.Model) > Rank(sonnet.Model) ? new ProfilePick(sonnet, "held to Sonnet: the project favours it") : null;
        return IsCheckJob(job) ? new ProfilePick(sonnet, "the project favours Sonnet and this agent checks or fixes finished work") : null;
    }

    /// <summary>Added to Haiku's question when the project favours Sonnet.</summary>
    public const string BiasText =
        "This project favours the Sonnet profile: pick it for every ordinary task, however large, and pick anything dearer only " +
        "when the task's own words ask for a design or plan to be written, or for finding a cause with no lead at all. " +
        "Pick anything cheaper than Sonnet only for a trivial mechanical job.";

    /// <summary>The profile <see cref="Pick"/> would give the job whatever its text says (WOR-0235: what a spare session
    /// starts on before the chat's words are known), with no model call. False when the pick would depend on the text
    /// (no rule matches and Haiku would be asked).</summary>
    public static bool PickWithoutText(ProfileSet set, AgentJob job, out ProfilePick? pick)
    {
        pick = null;
        if (set.Profiles.Count == 0) return true;
        if (ByRule(set, job) is { } byRule) { pick = byRule; return true; }
        if (set.AskHaiku && set.Profiles.Count > 1 && job.Kind != JobKinds.Flow) return false;
        pick = Fallback(set, job);
        return true;
    }

    /// <summary>Where the pick ends when no queue profile, rule or Haiku names one: Otherwise, else null for the person's
    /// own settings. Favour Sonnet (WOR-0289) holds a dearer Otherwise to Sonnet as it holds a rule's, and takes Sonnet in
    /// place of the person's own settings, since those may be the dearest model (a flow stage, which never asks Haiku,
    /// WOR-0302, ran on them).</summary>
    static ProfilePick? Fallback(ProfileSet set, AgentJob job)
    {
        if (set.Find(set.Otherwise) is { } fallback) return ByBias(set, job, fallback) ?? new ProfilePick(fallback, "no rule matched");
        return job.FavourSonnet && SonnetProfile(set) is { } sonnet
            ? new ProfilePick(sonnet, "the project favours Sonnet; nothing named another profile")
            : null;
    }

    /// <summary>Whether <see cref="Pick"/> asks Haiku for this job (no profile named for it, no rule matches, and there is a
    /// choice and words to read).</summary>
    /// <summary>WOR-0302: never for a flow stage, whose role and brief are fixed by the flow; a pick took a whole claude -p
    /// (median 3.1 s of a stage's first turn). With no rule it starts on Otherwise.</summary>
    public static bool AsksHaiku(ProfileSet set, AgentJob job) =>
        job.Kind != JobKinds.Flow && set.Profiles.Count > 1 && set.AskHaiku && job.Text.Trim().Length > 0 && set.Find(job.Profile) is null && ByRule(set, job) is null;

    /// <summary>Pick a new agent's profile off the calling thread, in two steps (WOR-0233): <see cref="ProfilePicking.Waiting"/>
    /// is settled once profiles.md is read, saying whether Haiku is being asked (seconds, during which the agent's claude
    /// can start up), and <see cref="ProfilePicking.Result"/> once the pick is in.</summary>
    public static ProfilePicking StartPick(AgentJob job, Func<ProfileSet> load, TimeSpan? timeout = null, IAgentLauncher? launcher = null)
    {
        var waiting = new TaskCompletionSource<HaikuWait?>(TaskCreationOptions.RunContinuationsAsynchronously);
        var result = Task.Run(async () =>
        {
            try
            {
                var set = load();
                // a session started while Haiku picks can't take --settings later: without hooks only when every profile is;
                // a pick kept from an earlier start (WOR-0321) is there at once, so the session starts on it
                var asks = AsksHaiku(set, job) && !PickCache.Has(set, AskPrompt(set, job));
                waiting.TrySetResult(asks ? new HaikuWait(set.Profiles.All(p => !p.Hooks), set.Profiles.All(p => !p.Mcp)) : null);
                return await Pick(set, job, timeout, launcher);
            }
            finally { waiting.TrySetResult(null); }
        });
        return new ProfilePicking(result, waiting.Task);
    }

    /// <summary>How long a pick waits for Haiku before falling back (30 s). Settable for the tests that hold a pick until they
    /// have seen what happens meanwhile (WOR-0411, fake claude's FAKE_PICK_HOLD): on a loaded machine that can outlast 30 s.</summary>
    public static TimeSpan PickWait { get; set; } = TimeSpan.FromSeconds(30);

    /// <summary>The profile for a job: by rule, else Haiku's pick, else Otherwise; null for the person's own
    /// settings (no profiles, or none fits). Never throws.</summary>
    public static async Task<ProfilePick?> Pick(ProfileSet set, AgentJob job, TimeSpan? timeout = null, IAgentLauncher? launcher = null)
    {
        if (set.Profiles.Count == 0) return null;
        // a profile named for the job (a queue's, WOR-0246) beats the rules and Haiku; one that no longer exists falls through to them
        if (set.Find(job.Profile) is { } named) return new ProfilePick(named, "set on the queue");
        if (ByRule(set, job) is { } byRule) return byRule;
        if (AsksHaiku(set, job))
        {
            var prompt = AskPrompt(set, job);
            if (PickCache.Get(set, prompt) is { } kept && ReadReply(set, kept) is { } again)
                return again with { Why = $"{again.Why} (as picked before for this text)" };
            var reply = await Haiku.Ask(prompt, timeout ?? PickWait, launcher);
            if (reply is not null && ReadReply(set, reply) is { } picked)
            {
                PickCache.Put(set, prompt, reply);
                return picked;
            }
        }
        return Fallback(set, job);
    }

    /// <summary>What Haiku is asked: the profiles cheapest first with what each is for, how to pick, and the task.
    /// WOR-0263: asked only for "the cheapest one that can do it well", Haiku picked the dearest (opus) for 34 of 40
    /// real cards, its reasons being what nearly every card has (several files, tests, "a wrong call is costly"), since
    /// the starter's Deep is for "a change across many files, anything vague or where a wrong call is costly". So the
    /// prompt says those are no reason on their own and what the dearest is for, and that a QA, rework or improve
    /// agent does a smaller job than the card's words suggest.</summary>
    public static string AskPrompt(ProfileSet set, AgentJob job)
    {
        var task = job.Text.Trim();
        if (task.Length > 4000) task = task[..4000] + "…";
        var profiles = ByCost(set.Profiles);
        var lines = new List<string>
        {
            "An AI coding agent is about to start on the task below. Pick its profile: the cheapest one that can do the task well.",
            "",
            "Profiles, cheapest first (each step up costs several times as much as the one before):",
        };
        lines.AddRange(profiles.Select(p => $"- {p.Name} ({p.Summary}): {(p.UseFor.Length > 0 ? p.UseFor : "no description")}"));
        lines.Add("");
        lines.Add(HowToPick);
        if (job.FavourSonnet && SonnetProfile(set) is { } sonnet) lines.Add(BiasText.Replace("the Sonnet profile", $"the {sonnet.Name} profile").Replace("pick it for", $"pick {sonnet.Name} for"));
        lines.Add("");
        lines.Add("Reply with one line and nothing else: the profile's name, a | and a reason of a few words. For example:");
        lines.Add($"{profiles[0].Name} | a one-line fix in a single file");
        lines.Add("");
        if (PurposeLine(job.Purpose) is { } purpose) lines.Add($"What the agent does: {purpose}");
        if (job.Role is { Length: > 0 }) lines.Add($"The agent's role: {job.Role}");
        if (job.CardType is { Length: > 0 }) lines.Add($"Card type: {job.CardType}");
        if (job.Labels is { Count: > 0 }) lines.Add($"Labels: {string.Join(", ", job.Labels)}");
        lines.Add("Task:");
        lines.Add(task);
        return string.Join("\n", lines);
    }

    /// <summary>How Haiku is to weigh the profiles (WOR-0263), between their list and the task.</summary>
    public const string HowToPick =
        "How to pick: start from the cheapest and move up only for a reason the task itself states, not one that might turn up. " +
        "Most coding tasks, features and bug fixes that touch several files and need tests among them, don't need the dearest. " +
        "These are no reason on their own to move up: the task touches or names several files, it needs tests, it is a bug, " +
        "it has details or choices to work out along the way, or a mistake would matter (true of every task). " +
        "A task that says what to build, where, and when it is done is already designed, however big it is. " +
        "The dearest is for a task whose result is a written design or plan rather than code, a problem with no lead at all on its cause, " +
        "or one too vague to start on without first deciding what is wanted. " +
        "To pick the dearest, your reason must quote the task's own words that ask for that; if you can't quote them, pick the one below it. " +
        "When torn between two, take the cheaper.";

    /// <summary>The profiles cheapest first by model (haiku, sonnet, opus, fable), keeping the file's order among equals;
    /// one on the person's default model, whose cost isn't known here, keeps its place in the file among the rest.</summary>
    public static IReadOnlyList<ModelProfile> ByCost(IReadOnlyList<ModelProfile> profiles)
    {
        var ranked = new Queue<ModelProfile>(profiles.Where(p => Rank(p.Model) >= 0).OrderBy(p => Rank(p.Model)));
        return profiles.Select(p => Rank(p.Model) >= 0 ? ranked.Dequeue() : p).ToList();
    }

    static int Rank(string model) => model switch { "haiku" => 0, "sonnet" => 1, "opus" => 2, "fable" => 3, _ => -1 };

    /// <summary>What an agent of this purpose does, in words for Haiku; null when the task's words say it (work, a chat).</summary>
    static string? PurposeLine(string? purpose) => purpose switch
    {
        AgentPurposes.Qa => "checks work another agent has already done on this card, following the card's How to check; it does not do the work itself.",
        AgentPurposes.Rework => "fixes what a check found wrong in work already done on this card; the work itself is done.",
        AgentPurposes.Improve => "rewrites the card's description so it is clear (what is wanted, where, done when); it writes no code.",
        AgentPurposes.Plan => "drafts a design plan for the idea: design and planning.",
        _ => null,
    };

    /// <summary>Haiku's reply as a pick, or null when it doesn't name exactly one profile. Takes the name with
    /// markdown, quotes or a "Profile:" in front, any separator after it, or the name alone somewhere in the line.</summary>
    public static ProfilePick? ReadReply(ProfileSet set, string reply)
    {
        var line = reply.Replace("\r\n", "\n").Split('\n', StringSplitOptions.RemoveEmptyEntries)
            .Select(l => l.Trim()).FirstOrDefault(l => l.Length > 0) ?? "";
        line = Regex.Replace(line, @"[*`_""'#>]", "").Trim();
        line = Regex.Replace(line, @"^(profile|pick|answer)\s*[:=-]\s*", "", RegexOptions.IgnoreCase).Trim();
        // the line starts with a name (longest first, so "Deep plus" beats "Deep")
        foreach (var p in set.Profiles.OrderByDescending(p => p.Name.Length))
        {
            if (!line.StartsWith(p.Name, StringComparison.OrdinalIgnoreCase)) continue;
            var rest = line[p.Name.Length..];
            if (rest.Length > 0 && char.IsLetterOrDigit(rest[0])) continue; // "Quickly" isn't "Quick"
            return new ProfilePick(p, Reason(rest));
        }
        // else exactly one name appears anywhere in the reply
        var named = set.Profiles.Where(p => Regex.IsMatch(reply, $@"\b{Regex.Escape(p.Name)}\b", RegexOptions.IgnoreCase)).ToList();
        return named.Count == 1 ? new ProfilePick(named[0], "picked by Haiku") : null;
    }

    static string Reason(string rest)
    {
        var why = rest.TrimStart(' ', '|', ':', '-', '–', '—', ',', '.', '(').TrimEnd(')', ' ', '.');
        if (why.Length > 120) why = why[..120].TrimEnd() + "…";
        return why.Length > 0 ? $"Haiku: {why}" : "picked by Haiku";
    }

    [GeneratedRegex(@"^[-*]?\s*(kind|purpose|type|label|role|project)\s*:\s*(.+?)\s*(?:->|→|=>)\s*(.+)$", RegexOptions.IgnoreCase)]
    private static partial Regex RuleLine();
    [GeneratedRegex(@"^[-*]?\s*([A-Za-z ]+?)\s*:\s*(.*)$")]
    private static partial Regex Field();
    [GeneratedRegex(@"^(off|no|none|false|skip)\b", RegexOptions.IgnoreCase)]
    private static partial Regex Off();

    /// <summary>The flags that start a session without the person's Claude Code hooks (WOR-0236): <c>--settings</c> naming a
    /// file holding <c>{"disableAllHooks": true}</c>, which drops every hook (SessionStart, UserPromptSubmit, PreToolUse, Stop…)
    /// while their settings, permissions included, are still read (checked on Claude Code 2.1.326: no hook events with it,
    /// the permission mode still the person's). A file rather than the JSON inline, because a claude that is a .cmd would
    /// have cmd mangle the quotes. Written again when missing, so a saved agent's resume finds it after temp is cleared.</summary>
    /// <remarks>Checked at most every <see cref="NoHooksRecheck"/> (WOR-0342): an agent's start works it out on the pool
    /// first, so the UI thread's call as the session starts finds it checked and touches no disk.</remarks>
    public static IReadOnlyList<string> NoHooksArgs()
    {
        var path = NoHooksFile;
        var now = Environment.TickCount64;
        var last = Interlocked.Read(ref _noHooksChecked);
        if (last != 0 && now - last < NoHooksRecheck.TotalMilliseconds && _noHooksPath == path) return ["--settings", path];
        try
        {
            if (!File.Exists(path) || File.ReadAllText(path) != NoHooksJson)
            {
                Directory.CreateDirectory(Path.GetDirectoryName(path)!);
                File.WriteAllText(path, NoHooksJson);
            }
            _noHooksPath = path;
            Interlocked.Exchange(ref _noHooksChecked, now);
        }
        catch (IOException) { }
        catch (UnauthorizedAccessException) { }
        return ["--settings", path];
    }

    /// <summary>What a profile with <c>MCP: none</c> (WOR-0467) starts with in place of the project's ticked servers:
    /// <c>--strict-mcp-config</c> alone, so no MCP server starts (the same flag <see cref="McpServers.LaunchArgs"/> gives a project
    /// with none ticked). A profile without the line, or with <c>MCP: project</c>, keeps the Context page's set.</summary>
    public static IReadOnlyList<string> NoMcpArgs { get; } = ["--strict-mcp-config"];

    static long _noHooksChecked;
    static volatile string? _noHooksPath;
    static readonly TimeSpan NoHooksRecheck = TimeSpan.FromMinutes(10);

    public static string NoHooksFile => Path.Combine(Path.GetTempPath(), "darg-settings", "no-hooks.json");
    const string NoHooksJson = """{"disableAllHooks": true}""";

    public const string Starter = """
        # Model profiles
        Each new agent starts on one of these. The first rule below that matches the job wins; when none does,
        Haiku reads the task and picks a profile by its "Use for". Otherwise is the profile when Haiku is off or
        can't decide ("default" leaves it to your own Claude settings). You can still change an agent's model and
        effort once it's going.

        Model: opus, fable, sonnet, haiku, or default. Effort: low, medium, high, xhigh, max, or default.
        Hooks: off starts a profile's agents without your Claude Code hooks: they start and finish turns sooner and
        your permissions still apply, but nothing your hooks do (timers, gates, checks) runs for them.
        MCP: none starts a profile's agents with no MCP servers at all (MCP: project, the default, keeps the ones ticked on
        the project's Context page), so a small job starts with less.

        Ask Haiku: yes
        Otherwise: default

        ## Quick
        Model: haiku
        Effort: low
        Use for: small mechanical jobs that need no judgement: a rename, a typo, moving or tidying files, looking something up.

        ## Standard
        Model: sonnet
        Effort: medium
        Use for: ordinary work: a feature or bug fix in a few files with a clear cause, answering a question about the code, checking another agent's work.

        ## Deep
        Model: opus
        Effort: high
        Use for: design and planning, a bug with no clear cause, a change across many files, anything vague or where a wrong call is costly.

        ## Rules
        One per line: kind, purpose, type, label, role or project, then -> and a profile. Kinds: card, flow, chat, fettle, plan.
        Purposes (what a card's agent does): work, qa, rework, improve. Type and label are a card's; role is a flow stage's.

        - label: quick -> Quick
        - label: deep -> Deep
        - kind: fettle -> Standard
        """;
}
