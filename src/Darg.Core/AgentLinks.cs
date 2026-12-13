namespace Darg.Core.Agents;

/// <summary>Links to agents in markdown (WOR-0287): <c>[0dc007b269](agent:0dc007b269)</c>, which a transcript (Fettle's,
/// an agent's) draws as a link that opens the agent on the Agents page, as <see cref="CardLinks"/> do for cards. Fettle is
/// told to write the agents it names that way.</summary>
public static class AgentLinks
{
    public const string Scheme = "agent:";

    /// <summary>The markdown link to an agent: its id, opening it on the Agents page.</summary>
    public static string For(string id) => $"[{id}]({Scheme}{id})";

    /// <summary>The agent id a link points at, or null for any other link. Takes agent:0dc007b269, agent://0dc007b269 and agent:&lt;0dc007b269&gt;.</summary>
    public static string? IdOf(string? link)
    {
        if (link is null || !link.StartsWith(Scheme, StringComparison.OrdinalIgnoreCase)) return null;
        var id = link[Scheme.Length..].Trim().TrimStart('/').Trim('<', '>', ' ');
        return id.Length is > 0 and <= 64 && id.All(c => char.IsAsciiLetterOrDigit(c) || c is '-' or '_' or '~') ? id : null;
    }
}
