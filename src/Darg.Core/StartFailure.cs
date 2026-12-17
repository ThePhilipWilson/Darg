namespace Darg.Core.Agents;

public static class StartFailure
{
    public static bool Is(int code, string? output, string? error)
    {
        if (!string.IsNullOrEmpty(output)) return false;
        var said = (error ?? "").Trim();
        if (said.Length == 0) return code < 0 || code > 255;
        return code == 1 && said.StartsWith("error launching ", StringComparison.Ordinal);
    }

    public static readonly TimeSpan[] Pauses = [TimeSpan.FromSeconds(1), TimeSpan.FromSeconds(2), TimeSpan.FromSeconds(4)];
}
