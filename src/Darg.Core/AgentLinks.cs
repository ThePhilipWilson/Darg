namespace Darg.Core.Agents;

public static class AgentLinks
{
    public const string Scheme = "agent:";

    public static string For(string id) => $"[{id}]({Scheme}{id})";

    public static string? IdOf(string? link)
    {
        if (link is null || !link.StartsWith(Scheme, StringComparison.OrdinalIgnoreCase)) return null;
        var id = link[Scheme.Length..].Trim().TrimStart('/').Trim('<', '>', ' ');
        return id.Length is > 0 and <= 64 && id.All(c => char.IsAsciiLetterOrDigit(c) || c is '-' or '_' or '~') ? id : null;
    }
}
