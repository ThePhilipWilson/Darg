namespace Darg.Core.Agents;

/// <summary>A process Windows couldn't start, or keep, for want of memory (WOR-0395). With the machine's commit charge at
/// its limit (several test suites and agents at once), a start fails in one of these ways, measured 2026-12-07 with 250
/// git calls at once at 95% commit: exit <c>0xC000012D</c> (the commit limit) or <c>0xC0000017</c> (no memory), or
/// <c>0xC0000142</c> (its DLLs failed to load), each having said nothing; or Git for Windows' launcher (the git.exe on
/// PATH, which starts the real one) exiting 1 with <c>error launching git: The paging file is too small…</c> or
/// <c>…Not enough memory resources…</c>. The program itself never ran, so running it again a moment later is safe, and
/// usually works: the charge falls again as fast as it rose.</summary>
public static class StartFailure
{
    /// <summary>Whether a process that exited <paramref name="code"/> having written <paramref name="output"/> and
    /// <paramref name="error"/> was one Windows couldn't start or keep.</summary>
    public static bool Is(int code, string? output, string? error)
    {
        if (!string.IsNullOrEmpty(output)) return false;
        var said = (error ?? "").Trim();
        if (said.Length == 0) return code < 0 || code > 255;
        return code == 1 && said.StartsWith("error launching ", StringComparison.Ordinal);
    }

    /// <summary>The pauses before each run again of a start that <see cref="Is"/> failed: three more tries over about
    /// seven seconds, long enough for a burst of starts elsewhere to pass.</summary>
    public static readonly TimeSpan[] Pauses = [TimeSpan.FromSeconds(1), TimeSpan.FromSeconds(2), TimeSpan.FromSeconds(4)];
}
