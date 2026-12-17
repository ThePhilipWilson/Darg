using System.Diagnostics;
using System.Text;
using System.Text.Json.Nodes;
using System.Text.RegularExpressions;

namespace Darg.Core.Projects;

public sealed class PreviewConfig
{
    public string? Command { get; set; }
    public string? Cwd { get; set; }
    public string? Url { get; set; }
}

public static partial class Preview
{
    public static PreviewConfig? For(ProjectConfig p, string home)
    {
        if (p.Preview is { } set && (set.Command is { Length: > 0 } || set.Url is { Length: > 0 }))
        {
            var root = p.Repos.FirstOrDefault(Directory.Exists) ?? p.WorkingFolder(home);
            return new PreviewConfig
            {
                Command = set.Command, Url = set.Url,
                Cwd = set.Cwd is null ? root : Path.IsPathRooted(set.Cwd) ? set.Cwd : Path.Combine(root, set.Cwd),
            };
        }
        foreach (var repo in p.Repos.Where(Directory.Exists))
            if (Detect(repo) is { } found) return found;
        return null;
    }

    public static PreviewConfig? Detect(string folder)
    {
        var file = Path.Combine(folder, "package.json");
        if (!File.Exists(file)) return null;
        try
        {
            var json = JsonNode.Parse(File.ReadAllText(file));
            var scripts = json?["scripts"] as JsonObject;
            if (scripts?["dev"] is null) return null;
            var deps = string.Join(' ', new[] { "dependencies", "devDependencies" }
                .SelectMany(k => (json?[k] as JsonObject)?.Select(x => x.Key) ?? []));
            var dev = scripts["dev"]!.ToString();
            int port = Has("astro") ? 4321 : Has("next") ? 3000 : Has("@sveltejs/kit") || Has("vite") ? 5173 : 3000;
            return new PreviewConfig { Command = "npm run dev", Cwd = folder, Url = $"http://localhost:{port}/" };

            bool Has(string name) => deps.Split(' ').Contains(name) || dev.StartsWith(name.TrimStart('@').Split('/')[0], StringComparison.Ordinal);
        }
        catch (Exception) { return null; }
    }

    public static string? FirstLocalUrl(string line)
    {
        var m = LocalUrl().Match(Ansi().Replace(line, ""));
        if (!m.Success) return null;
        var url = m.Value.TrimEnd('.', ',', ')', ';');
        return url.Replace("0.0.0.0", "localhost").Replace("[::]", "localhost");
    }

    public static async Task<bool> Answers(string url)
    {
        try
        {
            using var http = new HttpClient { Timeout = TimeSpan.FromSeconds(2) };
            using var r = await http.GetAsync(url, HttpCompletionOption.ResponseHeadersRead);
            return true;
        }
        catch (Exception) { return false; }
    }

    [GeneratedRegex(@"https?://(localhost|127\.0\.0\.1|0\.0\.0\.0|\[::1?\])(:\d+)?(/[^\s""'<>]*)?", RegexOptions.IgnoreCase)]
    private static partial Regex LocalUrl();
    [GeneratedRegex(@"\x1b\[[0-9;?]*[A-Za-z]")]
    private static partial Regex Ansi();
}

public sealed class DevServer : IDisposable
{
    readonly IRunningProcess _process;
    readonly IDisposable _group;
    readonly StringBuilder _log = new();
    public string? Url { get; private set; }
    public event Action<string>? Line;
    public event Action<string>? UrlFound;
    public event Action<int>? Exited;
    public bool Running => !_process.HasExited;
    internal int ProcessId => _process.Id;
    public string Log { get { lock (_log) return _log.ToString(); } }

    public DevServer(IProcessStarter starter, string command, string cwd)
    {
        var (program, args) = OperatingSystem.IsWindows() ? ("cmd.exe", new[] { "/d", "/s", "/c", command }) : ("/bin/sh", ["-c", command]);
        _process = starter.Start(new ProcessSpec(program, args, WorkingFolder: cwd, Stdin: true,
            Env: new Dictionary<string, string?>
            {
                ["BROWSER"] = "none",
                ["FORCE_COLOR"] = "0",
                ["NO_COLOR"] = "1",
            }));
        _process.Exited += code => Exited?.Invoke(code);
        _group = _process.EndWithTree();
        Pipes.ReadLines(_process.Output, OnLine, "dev server out");
        Pipes.ReadLines(_process.Error, OnLine, "dev server err");
    }

    void OnLine(string? line)
    {
        if (line is null) return;
        lock (_log)
        {
            _log.AppendLine(line);
            if (_log.Length > 200_000) _log.Remove(0, _log.Length - 150_000);
        }
        Line?.Invoke(line);
        if (Url is null && Preview.FirstLocalUrl(line) is { } url) { Url = url; UrlFound?.Invoke(url); }
    }

    public void Stop()
    {
        _group.Dispose();
    }

    public void Dispose() { Stop(); _process.Dispose(); }
}
