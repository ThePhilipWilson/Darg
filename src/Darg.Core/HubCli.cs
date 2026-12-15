namespace Darg.Core.Git;

/// <summary>One call of a program the GitHub and GitLab features ask for: gh, glab or git. <see cref="Token"/> goes to
/// the program as <c>GH_TOKEN</c> for this call only; <see cref="Env"/> adds anything else it needs (GitLab's host).</summary>
public sealed record HubCall(string Exe, IReadOnlyList<string> Args, string? Cwd = null, string? Token = null,
    TimeSpan? Wait = null, IReadOnlyDictionary<string, string>? Env = null)
{
    public static readonly TimeSpan DefaultWait = TimeSpan.FromSeconds(30);
    public TimeSpan Limit => Wait ?? DefaultWait;
}

/// <summary>What the GitHub and GitLab features want of the machine: run <c>gh</c>, <c>glab</c> or <c>git</c> and say how
/// it ended. The one real adapter is the process adapter under <c>Adapters/</c>; tests give a fake (WOR-0497, in place of
/// <c>GitHub.UseGh</c>). Blocking: call it off the UI thread.</summary>
public interface IHubCli
{
    /// <summary>The exit code and the output (stdout, with stderr in front on a failure). A program that is not there
    /// is <c>(-1, "&lt;exe&gt; isn't installed or isn't on PATH.")</c>; one still running after the call's limit is ended
    /// with its tree and answers <c>(-1, "timed out")</c>.</summary>
    (int Code, string Output) Run(HubCall call);
}
