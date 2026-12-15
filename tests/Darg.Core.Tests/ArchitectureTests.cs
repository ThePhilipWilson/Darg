using ArchUnitNET.Domain;
using ArchUnitNET.Domain.Extensions;
using ArchUnitNET.Fluent;
using ArchUnitNET.Loader;
using static ArchUnitNET.Fluent.ArchRuleDefinition;
using Arch = ArchUnitNET.Domain.Architecture;

namespace Darg.Core.Tests;

/// <summary>WOR-0486: Darg.Core's architecture as rules. Each feature is the namespace <c>Darg.Core.&lt;Feature&gt;</c>.
/// The IL of Darg.Core is read once for the process (about 18 s with Desktop too; <see cref="Model"/>) and every
/// rule here shares it. See docs/csharp-analyzers-research.md.</summary>
public class ArchitectureTests
{
    static readonly System.Reflection.Assembly CoreAssembly = typeof(BoardStore).Assembly;

    /// <summary>The one architecture every rule uses, loaded on first use.</summary>
    static readonly Lazy<Arch> Model = new(() => new ArchLoader().LoadAssemblies(CoreAssembly).Build());

    /// <summary>Every feature of Darg.Core, which is every namespace under <c>Darg.Core</c> that isn't tests. A new
    /// feature is a new line here and in <see cref="Allowed"/>.</summary>
    static readonly string[] Features = ["Agents", "Boards", "Git", "Planning", "Platform", "Projects", "Remote", "Sync"];

    /// <summary>Which features each feature may use. This is the baseline of the dependencies there were when the
    /// namespaces were made: an edge not listed fails (a feature reaching into another one's internals), and a
    /// listed edge nothing uses fails too, so the list can only shrink. Today the features lean on each other a lot (Platform is meant to be the leaf, and still uses Agents, Git, Projects and Sync: PathTokens, LiveCopy, Updater, AppSettings), so the first fix for any line here is moving the type it names to where it belongs.</summary>
    static readonly Dictionary<string, string[]> Allowed = new()
    {
        ["Agents"] = ["Boards", "Git", "Platform", "Projects", "Remote", "Sync"],
        ["Boards"] = ["Agents", "Git", "Planning", "Platform", "Projects", "Sync"],
        ["Git"] = ["Agents", "Platform", "Projects", "Sync"],
        ["Planning"] = ["Boards", "Git", "Platform", "Projects", "Sync"],
        ["Platform"] = ["Agents", "Git", "Projects", "Sync"],
        ["Projects"] = ["Agents", "Git", "Platform", "Sync"],
        ["Remote"] = ["Boards", "Platform", "Projects", "Sync"],
        ["Sync"] = ["Agents", "Boards", "Git", "Platform", "Projects", "Remote"],
    };

    static string? FeatureOf(string ns)
    {
        const string root = "Darg.Core.";
        if (!ns.StartsWith(root, StringComparison.Ordinal)) return null;
        var first = ns[root.Length..].Split('.')[0];
        return Array.IndexOf(Features, first) >= 0 ? first : null;
    }

    static bool IsAdapter(string ns) => ns.EndsWith(".Adapters", StringComparison.Ordinal) || ns.Contains(".Adapters.", StringComparison.Ordinal);

    /// <summary>A type outside the loaded assemblies (System.IO.File, Darg.Desktop.App) is a stub with no namespace object, so it is read from its name.</summary>
    static string NamespaceOf(IType t)
    {
        if (t.Namespace != null) return t.Namespace.FullName;
        var name = t.FullName.Split('+')[0].Split('<')[0];
        var dot = name.LastIndexOf('.');
        return dot < 0 ? "" : name[..dot];
    }

    /// <summary>Every dependency of Darg.Core's own types: the namespace each type is in and the one it uses.</summary>
    static List<(string From, string FromType, string To, string ToType)> Edges() =>
        Model.Value.Types.Where(t => t.Assembly.FullName == CoreAssembly.FullName)
            .SelectMany(t => t.Dependencies.Select(d => (From: t.Namespace.FullName, FromType: t.FullName, To: NamespaceOf(d.Target), ToType: d.Target.FullName)))
            .ToList();

    // The pure rules, so a test can show they fail on a made-up violation.

    /// <summary>Feature to feature uses that are not in <paramref name="allowed"/>.</summary>
    internal static List<string> FeatureViolations(IEnumerable<(string From, string FromType, string To, string ToType)> edges, Dictionary<string, string[]> allowed) =>
        edges.Select(e => (From: FeatureOf(e.From), To: FeatureOf(e.To), e))
            .Where(x => x.From != null && x.To != null && x.From != x.To && !(allowed.TryGetValue(x.From, out var ok) && ok.Contains(x.To)))
            .Select(x => $"{x.From} -> {x.To}: {x.e.FromType} uses {x.e.ToType}")
            .Distinct().OrderBy(s => s).ToList();

    /// <summary>Allowed edges that nothing uses any more.</summary>
    internal static List<string> UnusedAllowances(IEnumerable<(string From, string FromType, string To, string ToType)> edges, Dictionary<string, string[]> allowed)
    {
        var used = edges.Select(e => (From: FeatureOf(e.From), To: FeatureOf(e.To))).Where(x => x.From != null && x.To != null && x.From != x.To)
            .Select(x => $"{x.From}->{x.To}").ToHashSet();
        return allowed.SelectMany(kv => kv.Value.Select(to => $"{kv.Key}->{to}")).Where(s => !used.Contains(s)).OrderBy(s => s).ToList();
    }

    /// <summary>Adapter types that code outside an adapter still uses, with how many types do (DiskProjectData's sync-side callers,
    /// the launcher and git defaults). A ceiling that may only go down, as the banned-API baseline's counts do: more fails, and fewer fails until it is lowered.</summary>
    static readonly Dictionary<string, int> AdapterUsers = new() { ["Darg.Core.Platform.Adapters.DiskProjectData"] = 3, ["Darg.Core.Agents.Adapters.AgentLaunchers"] = 2, ["Darg.Core.Git.Adapters.ProcessGit"] = 1, ["Darg.Core.Git.Adapters.ProcessHubCli"] = 1, ["Darg.Core.Remote.Adapters.TcpRemoteListening"] = 1, ["Darg.Core.Remote.Adapters.ListenerHttpHosting"] = 1 };

    /// <summary>Types that use an adapter without being one (the composition root builds the real adapters), against the ceilings in <paramref name="baseline"/>.</summary>
    internal static List<string> AdapterViolations(IEnumerable<(string From, string FromType, string To, string ToType)> edges, Dictionary<string, int>? baseline = null)
    {
        baseline ??= [];
        var bad = new List<string>();
        foreach (var g in edges.Where(e => IsAdapter(e.To) && !IsAdapter(e.From)).GroupBy(e => e.ToType.Split('+')[0]).OrderBy(g => g.Key))
        {
            var users = g.Select(e => e.FromType.Split('+')[0]).Distinct().OrderBy(s => s).ToList();
            var ceiling = baseline.GetValueOrDefault(g.Key, 0);
            if (users.Count > ceiling) bad.AddRange(users.Select(u => $"{u} uses the adapter {g.Key} ({users.Count} users, ceiling {ceiling})"));
            else if (users.Count < ceiling) bad.Add($"{g.Key} has {users.Count} users, below its ceiling of {ceiling}: lower AdapterUsers");
        }
        foreach (var k in baseline.Keys.Where(k => !edges.Any(e => e.ToType.Split('+')[0] == k && !IsAdapter(e.From))))
            bad.Add($"{k} has no users outside adapters: take it out of AdapterUsers");
        return bad;
    }
    static readonly string[] AppHeads = ["Darg.Desktop", "Darg.Mobile", "Darg.Android"];

    /// <summary>Uses of an app head by Core's own types.</summary>
    internal static List<string> LayerViolations(IEnumerable<(string From, string FromType, string To, string ToType)> edges) =>
        edges.Where(e => AppHeads.Any(h => e.To == h || e.To.StartsWith(h + ".", StringComparison.Ordinal)))
            .Select(e => $"{e.FromType} uses {e.ToType}").Distinct().OrderBy(s => s).ToList();
    [Fact]
    public void Core_never_depends_on_an_app_head()
    {
        var bad = LayerViolations(Edges());
        Assert.True(bad.Count == 0, "Darg.Core depends on an app head:\n" + string.Join("\n", bad));
        // and the project itself can't: Core's assembly references none of them
        var refs = CoreAssembly.GetReferencedAssemblies().Select(a => a.Name).ToList();
        Assert.DoesNotContain(refs, n => n != null && AppHeads.Contains(n));
    }

    [Fact]
    public void The_layer_rule_can_fail()
    {
        var edges = new[] { ("Darg.Core.Boards", "Darg.Core.Boards.Board", "Darg.Desktop.ViewModels", "Darg.Desktop.ViewModels.MainViewModel") };
        Assert.Single(LayerViolations(edges));
        Assert.Empty(LayerViolations(new[] { ("Darg.Core.Boards", "Darg.Core.Boards.Board", "Darg.Desktopish", "Darg.Desktopish.X") }));
    }

    [Fact]
    public void The_model_sees_what_Core_uses_outside_itself()
    {
        // Core's types use System.IO, so the edges name namespaces outside Core, which is what the layer rule reads.
        Assert.Contains(Edges(), e => e.To == "System.IO");
    }
    [Fact]
    public void Every_Core_type_is_in_a_feature()
    {
        var strays = Model.Value.Types.Where(t => t.Assembly.FullName == CoreAssembly.FullName)
            .Select(t => t.Namespace.FullName).Distinct()
            .Where(ns => FeatureOf(ns) == null && !ns.StartsWith("Darg.Core.Tests", StringComparison.Ordinal))
            .Where(ns => ns.Length > 0 && !ns.StartsWith("System") && !ns.StartsWith("Microsoft"))
            .Where(ns => !ns.StartsWith("<")).ToList();
        Assert.True(strays.Count == 0, "types outside a feature namespace: " + string.Join(", ", strays));
    }

    [Fact]
    public void A_feature_uses_another_feature_only_as_the_baseline_allows()
    {
        var bad = FeatureViolations(Edges(), Allowed);
        Assert.True(bad.Count == 0, $"{bad.Count} dependencies between features that are not allowed (a new one is a feature reaching into another's internals; "
            + "if it is meant, name it in Allowed):\n" + string.Join("\n", bad.Take(40)));
    }

    [Fact]
    public void Every_allowed_feature_dependency_is_used()
    {
        var unused = UnusedAllowances(Edges(), Allowed);
        Assert.True(unused.Count == 0, "Allowed names dependencies that no longer exist, take them out: " + string.Join(", ", unused));
    }

    [Fact]
    public void Only_an_adapter_uses_an_adapter()
    {
        var bad = AdapterViolations(Edges(), AdapterUsers);
        Assert.True(bad.Count == 0, "Types in Darg.Core that use an adapter without being one (the composition root builds adapters):\n" + string.Join("\n", bad));
    }

    // The rules themselves, on made-up edges.

    [Fact]
    public void The_feature_rule_catches_a_reach_into_another_feature()
    {
        var edges = new[] { ("Darg.Core.Boards", "Darg.Core.Boards.Board", "Darg.Core.Sync", "Darg.Core.Sync.SyncRound") };
        Assert.Single(FeatureViolations(edges, new() { ["Boards"] = [] }));
        Assert.Empty(FeatureViolations(edges, new() { ["Boards"] = ["Sync"] }));
        Assert.Single(UnusedAllowances(edges, new() { ["Boards"] = ["Sync", "Git"] }));
    }

    [Fact]
    public void The_feature_rule_ignores_a_feature_using_itself_and_the_outside()
    {
        var edges = new[]
        {
            ("Darg.Core.Boards", "Darg.Core.Boards.Board", "Darg.Core.Boards", "Darg.Core.Boards.Card"),
            ("Darg.Core.Boards", "Darg.Core.Boards.Board", "System.IO", "System.IO.File"),
        };
        Assert.Empty(FeatureViolations(edges, new()));
    }

    [Fact]
    public void The_adapter_rule_catches_a_feature_using_an_adapter_but_not_an_adapter_using_one()
    {
        var edges = new[]
        {
            ("Darg.Core.Boards", "Darg.Core.Boards.Board", "Darg.Core.Boards.Adapters", "Darg.Core.Boards.Adapters.DiskBoard"),
            ("Darg.Core.Boards.Adapters", "Darg.Core.Boards.Adapters.DiskBoard", "Darg.Core.Platform.Adapters", "Darg.Core.Platform.Adapters.RealFiles"),
        };
        var bad = AdapterViolations(edges);
        Assert.Single(bad);
        Assert.Contains("Board uses the adapter", bad[0]);
    }

    [Fact]
    public void The_adapter_ceiling_holds_users_to_a_count_that_only_falls()
    {
        var edges = new[]
        {
            ("Darg.Core.Boards", "Darg.Core.Boards.Board", "Darg.Core.Platform.Adapters", "Darg.Core.Platform.Adapters.DiskFileStore"),
            ("Darg.Core.Planning", "Darg.Core.Planning.PlanStore", "Darg.Core.Platform.Adapters", "Darg.Core.Platform.Adapters.DiskFileStore"),
        };
        const string k = "Darg.Core.Platform.Adapters.DiskFileStore";
        Assert.Empty(AdapterViolations(edges, new() { [k] = 2 }));
        Assert.NotEmpty(AdapterViolations(edges, new() { [k] = 1 }));   // a new user
        Assert.NotEmpty(AdapterViolations(edges, new() { [k] = 3 }));   // one went: lower the ceiling
        Assert.NotEmpty(AdapterViolations(Array.Empty<(string, string, string, string)>(), new() { [k] = 1 }));
    }
}
