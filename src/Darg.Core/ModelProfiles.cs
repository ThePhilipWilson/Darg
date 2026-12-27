using System.Globalization;
using System.Text.RegularExpressions;

namespace Darg.Core.Agents;

public sealed record ModelProfile(string Name, string Model, string Effort, string UseFor, bool Hooks = true, bool Mcp = true)
{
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

public sealed record ProfileRule(string Key, string Value, string Profile)
{
    public override string ToString() => $"{Key}: {Value}";
}

public sealed record ProfileSet(IReadOnlyList<ModelProfile> Profiles, IReadOnlyList<ProfileRule> Rules, bool AskHaiku, string? Otherwise)
{
    public static readonly ProfileSet None = new([], [], false, null);

    public string Stamp { get; init; } = "";

    public ModelProfile? Find(string? name) =>
        name is null ? null : Profiles.FirstOrDefault(p => p.Name.Equals(name.Trim(), StringComparison.OrdinalIgnoreCase));
}

public sealed record AgentJob(string Kind, string Text, string? CardType = null, IReadOnlyList<string>? Labels = null,
    string? Role = null, string? Project = null, string? Profile = null, string? Purpose = null, bool FavourSonnet = false);

public static class JobKinds
{
    public const string Chat = "chat", Card = "card", Flow = "flow", Fettle = "fettle", Plan = "plan";
}

public sealed record ProfilePick(ModelProfile Profile, string Why);

public sealed record ProfilePicking(Task<ProfilePick?> Result, Task<HaikuWait?> Waiting)
{
    public static ProfilePicking Of(Task<ProfilePick?> result) => new(result, Task.FromResult<HaikuWait?>(null));
}

public sealed record HaikuWait(bool NoHooks, bool NoMcp = false);

public static partial class ModelProfiles
{
    public static string FilePath(string instanceFolder) => SyncedFolder.File("profiles.md", instanceFolder);

    public static ProfileSet Load(string instanceFolder, IFileStore files)
    {
        try
        {
            var path = FilePath(instanceFolder);
            if (!files.Exists(path))
            {
                files.CreateDirectory(Path.GetDirectoryName(path)!);
                files.WriteAllText(path, Starter);
            }
            return Parse(files.ReadAllText(path));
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
        var set = new ProfileSet(profiles, [], askHaiku, otherwise) { Stamp = PickCache.Hash(text) };
        return set with { Rules = rules.Where(r => set.Find(r.Profile) is not null).ToList() };
    }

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

    public static ModelProfile? SonnetProfile(ProfileSet set) => set.Profiles.FirstOrDefault(p => p.Model == "sonnet");

    static bool IsCheckJob(AgentJob job) =>
        job.Purpose is AgentPurposes.Qa or AgentPurposes.Rework or AgentPurposes.Improve
        || job.Role is not null && job.Role.Trim().Equals("QA", StringComparison.OrdinalIgnoreCase);

    public static ProfilePick? ByBias(ProfileSet set, AgentJob job, ModelProfile? picked)
    {
        if (!job.FavourSonnet || SonnetProfile(set) is not { } sonnet) return null;
        if (picked is not null) return Rank(picked.Model) > Rank(sonnet.Model) ? new ProfilePick(sonnet, "held to Sonnet: the project favours it") : null;
        return IsCheckJob(job) ? new ProfilePick(sonnet, "the project favours Sonnet and this agent checks or fixes finished work") : null;
    }

    public const string BiasText =
        "This project favours the Sonnet profile: pick it for every ordinary task, however large, and pick anything dearer only " +
        "when the task's own words ask for a design or plan to be written, or for finding a cause with no lead at all. " +
        "Pick anything cheaper than Sonnet only for a trivial mechanical job.";

    public static bool PickWithoutText(ProfileSet set, AgentJob job, out ProfilePick? pick)
    {
        pick = null;
        if (set.Profiles.Count == 0) return true;
        if (ByRule(set, job) is { } byRule) { pick = byRule; return true; }
        if (set.AskHaiku && set.Profiles.Count > 1 && job.Kind != JobKinds.Flow) return false;
        pick = Fallback(set, job);
        return true;
    }

    static ProfilePick? Fallback(ProfileSet set, AgentJob job)
    {
        if (set.Find(set.Otherwise) is { } fallback) return ByBias(set, job, fallback) ?? new ProfilePick(fallback, "no rule matched");
        return job.FavourSonnet && SonnetProfile(set) is { } sonnet
            ? new ProfilePick(sonnet, "the project favours Sonnet; nothing named another profile")
            : null;
    }

    public static bool AsksHaiku(ProfileSet set, AgentJob job) =>
        job.Kind != JobKinds.Flow && set.Profiles.Count > 1 && set.AskHaiku && job.Text.Trim().Length > 0 && set.Find(job.Profile) is null && ByRule(set, job) is null;

    public static ProfilePicking StartPick(AgentJob job, Func<ProfileSet> load, TimeSpan? timeout = null, IAgentLauncher? launcher = null)
    {
        var waiting = new TaskCompletionSource<HaikuWait?>(TaskCreationOptions.RunContinuationsAsynchronously);
        var result = Task.Run(async () =>
        {
            try
            {
                var set = load();
                var asks = AsksHaiku(set, job) && !PickCache.Has(set, AskPrompt(set, job));
                waiting.TrySetResult(asks ? new HaikuWait(set.Profiles.All(p => !p.Hooks), set.Profiles.All(p => !p.Mcp)) : null);
                return await Pick(set, job, timeout, launcher);
            }
            finally { waiting.TrySetResult(null); }
        });
        return new ProfilePicking(result, waiting.Task);
    }

    public static TimeSpan PickWait { get; set; } = TimeSpan.FromSeconds(30);

    public static async Task<ProfilePick?> Pick(ProfileSet set, AgentJob job, TimeSpan? timeout = null, IAgentLauncher? launcher = null)
    {
        if (set.Profiles.Count == 0) return null;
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

    public static IReadOnlyList<ModelProfile> ByCost(IReadOnlyList<ModelProfile> profiles)
    {
        var ranked = new Queue<ModelProfile>(profiles.Where(p => Rank(p.Model) >= 0).OrderBy(p => Rank(p.Model)));
        return profiles.Select(p => Rank(p.Model) >= 0 ? ranked.Dequeue() : p).ToList();
    }

    static int Rank(string model) => model switch { "haiku" => 0, "sonnet" => 1, "opus" => 2, "fable" => 3, _ => -1 };

    static string? PurposeLine(string? purpose) => purpose switch
    {
        AgentPurposes.Qa => "checks work another agent has already done on this card, following the card's How to check; it does not do the work itself.",
        AgentPurposes.Rework => "fixes what a check found wrong in work already done on this card; the work itself is done.",
        AgentPurposes.Improve => "rewrites the card's description so it is clear (what is wanted, where, done when); it writes no code.",
        AgentPurposes.Plan => "drafts a design plan for the idea: design and planning.",
        _ => null,
    };

    public static ProfilePick? ReadReply(ProfileSet set, string reply)
    {
        var line = reply.Replace("\r\n", "\n").Split('\n', StringSplitOptions.RemoveEmptyEntries)
            .Select(l => l.Trim()).FirstOrDefault(l => l.Length > 0) ?? "";
        line = Regex.Replace(line, @"[*`_""'#>]", "").Trim();
        line = Regex.Replace(line, @"^(profile|pick|answer)\s*[:=-]\s*", "", RegexOptions.IgnoreCase).Trim();
        foreach (var p in set.Profiles.OrderByDescending(p => p.Name.Length))
        {
            if (!line.StartsWith(p.Name, StringComparison.OrdinalIgnoreCase)) continue;
            var rest = line[p.Name.Length..];
            if (rest.Length > 0 && char.IsLetterOrDigit(rest[0])) continue;
            return new ProfilePick(p, Reason(rest));
        }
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

    public static IReadOnlyList<string> NoHooksArgs(IFileStore files, TimeProvider clock)
    {
        var path = NoHooksFile;
        var now = clock.GetTimestamp();
        var last = Interlocked.Read(ref _noHooksChecked);
        if (last != 0 && clock.GetElapsedTime(last, now) < NoHooksRecheck && _noHooksPath == path) return ["--settings", path];
        try
        {
            if (!files.Exists(path) || files.ReadAllText(path) != NoHooksJson)
            {
                files.CreateDirectory(Path.GetDirectoryName(path)!);
                files.WriteAllText(path, NoHooksJson);
            }
            _noHooksPath = path;
            Interlocked.Exchange(ref _noHooksChecked, now);
        }
        catch (IOException) { }
        catch (UnauthorizedAccessException) { }
        return ["--settings", path];
    }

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
