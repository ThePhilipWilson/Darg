namespace Darg.Core.Git;

public sealed record HubCall(string Exe, IReadOnlyList<string> Args, string? Cwd = null, string? Token = null,
    TimeSpan? Wait = null, IReadOnlyDictionary<string, string>? Env = null)
{
    public static readonly TimeSpan DefaultWait = TimeSpan.FromSeconds(30);
    public TimeSpan Limit => Wait ?? DefaultWait;
}

public interface IHubCli
{
    (int Code, string Output) Run(HubCall call);
}
