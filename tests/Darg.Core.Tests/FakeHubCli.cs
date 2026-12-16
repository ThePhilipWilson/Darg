using Darg.Core.Git;
using Darg.Core.Git.Adapters;

namespace Darg.Core.Tests;

/// <summary>An <see cref="IHubCli"/> with no process: answers from a function and records what it was asked (WOR-0497).</summary>
public sealed class FakeHubCli(Func<HubCall, (int Code, string Output)> answer) : IHubCli
{
    public List<HubCall> Calls { get; } = [];

    public (int Code, string Output) Run(HubCall call)
    {
        lock (Calls) Calls.Add(call);
        return answer(call);
    }
}

/// <summary>gh as GitHub answers it, with no process: what tools/perf/fake_gh.py does for auth token, repo view and repo
/// create. Anything but gh (git) runs for real.</summary>
public sealed class GhSim
{
    public readonly Dictionary<string, (string Visibility, string Token)> Repos = new(StringComparer.Ordinal);
    public readonly List<string> Log = [];
    public bool NoLogin;
    public int Dies, TokenDies;

    public (int Code, string Output) Run(HubCall call)
    {
        if (call.Exe != "gh") return new ProcessHubCli().Run(call);
        lock (Log)
        {
            var a = call.Args;
            var isToken = a.Count >= 2 && a[0] == "auth" && a[1] == "token";
            if (isToken ? TokenDies > 0 : Dies > 0)
            {
                if (isToken) TokenDies--; else Dies--;
                return (-1073741502, ""); // 0xC0000142, said nothing, logged nothing
            }
            Log.Add(System.Text.Json.JsonSerializer.Serialize(a));
            if (isToken)
            {
                if (NoLogin) return (1, "no oauth token found for github.com");
                var i = a.ToList().IndexOf("--user");
                return (0, i >= 0 ? $"fake-token-{a[i + 1]}" : "fake-token");
            }
            if (a.Count >= 3 && a[0] == "repo" && a[1] == "view")
            {
                if (!Repos.TryGetValue(a[2], out var r)) return (1, $"GraphQL: Could not resolve to a Repository with the name '{a[2]}'. (repository)");
                if (r.Visibility == "ERROR") return (1, "HTTP 502: Bad Gateway (https://api.github.com/graphql)");
                if (r.Visibility == "ERROR_ONCE") { Repos[a[2]] = ("PRIVATE", r.Token); return (1, "HTTP 502: Bad Gateway (https://api.github.com/graphql)"); }
                return (0, r.Visibility);
            }
            if (a.Count >= 3 && a[0] == "repo" && a[1] == "create")
            {
                if (Repos.ContainsKey(a[2])) return (1, "GraphQL: Name already exists on this account (createRepository)");
                Repos[a[2]] = (a.Contains("--private") ? "PRIVATE" : a.Contains("--internal") ? "INTERNAL" : "PUBLIC", call.Token ?? "");
                return (0, $"https://github.com/{a[2]}\n");
            }
            return (1, "fake gh: unknown command " + string.Join(' ', a));
        }
    }
}
