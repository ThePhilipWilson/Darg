using System.Text;

namespace Darg.Core.Agents;

public sealed class SpareSession : IAsyncDisposable
{
    public static readonly IReadOnlyList<string> FileArgs = ["--mcp-config", "--append-system-prompt-file", "--settings"];

    public AgentSession Session { get; }
    public string Key { get; }
    public string Id { get; }

    SpareSession(string cwd, IReadOnlyList<string> args, string? apiUrl, string key, string id, IAgentLauncher? launcher, string? logFile, IFileStore? files)
    {
        Key = key; Id = id;
        Session = AgentSession.Start(cwd, extraArgs: args, apiUrl: apiUrl, timings: new AgentTimings(id, logFile: logFile, files: files), launcher: launcher);
    }

    public static string KeyFor(IFileStore files, string cwd, IReadOnlyList<string> args, string? apiUrl, IReadOnlyDictionary<string, string>? texts = null)
    {
        var sb = new StringBuilder();
        sb.Append(Path.GetFullPath(cwd).TrimEnd('\\', '/')).Append('\n').Append(apiUrl).Append('\n');
        for (var i = 0; i < args.Count; i++)
        {
            sb.Append(args[i]).Append('\n');
            if (i + 1 < args.Count && FileArgs.Contains(args[i]))
            {
                var text = texts is not null && texts.TryGetValue(args[i + 1], out var t) ? t : TextOf(files, args[i + 1]);
                sb.Append("<<").Append(text).Append(">>\n");
            }
        }
        return sb.ToString();
    }

    public static Dictionary<string, string> FileTexts(IFileStore files, IReadOnlyList<string> args)
    {
        var texts = new Dictionary<string, string>(StringComparer.Ordinal);
        for (var i = 0; i + 1 < args.Count; i++)
            if (FileArgs.Contains(args[i]) && !texts.ContainsKey(args[i + 1])) texts[args[i + 1]] = TextOf(files, args[i + 1]);
        return texts;
    }

    static string TextOf(IFileStore files, string file)
    {
        try { return files.Exists(file) ? files.ReadAllText(file) : "(missing)"; }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException) { return "(unreadable " + Guid.NewGuid() + ")"; }
    }

    public static SpareSession Start(string cwd, IReadOnlyList<string> args, string? apiUrl, string? key = null, IAgentLauncher? launcher = null, string? logFile = null, IFileStore? files = null)
    {
        var id = "spare-" + Guid.NewGuid().ToString("N")[..6];
        return new SpareSession(cwd, args, apiUrl, key ?? KeyFor(files ?? throw new ArgumentNullException(nameof(files)), cwd, args, apiUrl), id, launcher, logFile, files);
    }

    public bool Fits(string key) => Session.Running && Key == key;

    public string? Misfit(string key) => !Session.Running ? "its process has ended" : Key != key ? "what a new chat starts with has changed" : null;

    public void End(string why)
    {
        Session.Timings?.Note($"spare ended: {why}");
        _ = DisposeAsync().AsTask();
    }

    public ValueTask DisposeAsync() => Session.DisposeAsync();
}
