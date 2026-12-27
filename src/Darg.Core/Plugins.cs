using System.Collections.Concurrent;
using System.Diagnostics;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;

namespace Darg.Core.Projects;

public sealed record PluginInfo(string Folder, string Id, string Name, string Icon, string Tip, string Page, IReadOnlyList<string>? Command);

public static class PluginStore
{
    public const string FileName = "plugin.json";

    public static PluginInfo Load(string folder, IFileStore files)
    {
        var full = Path.GetFullPath(folder);
        var file = Path.Combine(full, FileName);
        if (!files.Exists(file)) throw new InvalidDataException($"{full} has no {FileName}.");
        JsonObject o;
        try { o = JsonNode.Parse(files.ReadAllText(file), documentOptions: new JsonDocumentOptions { CommentHandling = JsonCommentHandling.Skip, AllowTrailingCommas = true }) as JsonObject
                  ?? throw new InvalidDataException($"{file} isn't a JSON object."); }
        catch (JsonException e) { throw new InvalidDataException($"{file} doesn't read: {e.Message}", e); }
        string? Str(string key) => o.FirstOrDefault(p => p.Key.Equals(key, StringComparison.OrdinalIgnoreCase)).Value?.GetValue<string>();
        var name = Str("name") is { Length: > 0 } n ? n : Path.GetFileName(full);
        var page = Str("page") is { Length: > 0 } p ? p : "index.html";
        if (!files.Exists(Path.Combine(full, page))) throw new InvalidDataException($"{name}'s page {page} isn't in {full}.");
        var command = Str("command") is { Length: > 0 } c ? Words(c) : null;
        return new PluginInfo(full, IdOf(full), name, Str("icon") is { Length: > 0 } i ? i : "◆", Str("tip") ?? name, page, command);
    }

    public static (List<PluginInfo> Plugins, List<string> Problems) For(ProjectConfig project, IFileStore files)
    {
        var list = new List<PluginInfo>();
        var problems = new List<string>();
        foreach (var folder in project.Plugins ?? [])
        {
            try
            {
                var p = Load(folder, files);
                if (list.Any(x => x.Id.Equals(p.Id, StringComparison.OrdinalIgnoreCase))) problems.Add($"{folder}: another plugin has the folder name {p.Id}.");
                else list.Add(p);
            }
            catch (Exception e) when (e is InvalidDataException or IOException or UnauthorizedAccessException or InvalidOperationException) { problems.Add(e.Message); }
        }
        return (list, problems);
    }

    static string IdOf(string folder)
    {
        var sb = new StringBuilder();
        foreach (var ch in Path.GetFileName(folder.TrimEnd('\\', '/'))) sb.Append(char.IsLetterOrDigit(ch) || ch is '-' or '_' ? char.ToLowerInvariant(ch) : '-');
        return sb.Length > 0 ? sb.ToString() : "plugin";
    }

    public static List<string> Words(string line)
    {
        var words = new List<string>();
        var sb = new StringBuilder();
        bool quoted = false, any = false;
        foreach (var ch in line)
        {
            if (ch == '"') { quoted = !quoted; any = true; continue; }
            if (char.IsWhiteSpace(ch) && !quoted) { if (any) words.Add(sb.ToString()); sb.Clear(); any = false; continue; }
            sb.Append(ch); any = true;
        }
        if (any) words.Add(sb.ToString());
        return words;
    }
}

public sealed class PluginJob
{
    readonly List<string> _lines = [];
    readonly StringBuilder _errors = new();
    internal IRunningProcess? Process;
    public string Id { get; } = Guid.NewGuid().ToString("N")[..12];
    public string Plugin { get; init; } = "";
    public DateTime Ended { get; private set; } = DateTime.MaxValue;
    public bool Done { get; private set; }
    public int Exit { get; private set; }

    internal void Line(string? s) { if (s is null) return; lock (_lines) _lines.Add(s); }
    internal void Error(string? s) { if (s is null) return; lock (_errors) { if (_errors.Length < 64_000) _errors.AppendLine(s); } }
    internal void End(int exit, DateTime ended) { Exit = exit; Ended = ended; Done = true; }

    public (List<string> Lines, bool Done, int Exit, string Errors) Read(int from)
    {
        var done = Done;
        List<string> lines;
        lock (_lines) lines = from < _lines.Count ? _lines.GetRange(Math.Max(0, from), _lines.Count - Math.Max(0, from)) : [];
        string errors;
        lock (_errors) errors = done ? _errors.ToString() : "";
        return (lines, done, Exit, errors);
    }
}

public sealed class PluginRunner(IProcessStarter starter, IFileStore files, TimeProvider clock)
{
    readonly ConcurrentDictionary<string, PluginJob> _jobs = new();
    public static readonly TimeSpan Keep = TimeSpan.FromMinutes(2);

    public PluginJob Start(PluginInfo plugin, IReadOnlyList<string> args)
    {
        if (plugin.Command is not { Count: > 0 } command) throw new InvalidOperationException($"{plugin.Name} has no command to run.");
        Forget();
        var exe = command[0];
        var local = Path.Combine(plugin.Folder, exe);
        if (files.Exists(local)) exe = local;
        else if (OperatingSystem.IsWindows() && files.Exists(local + ".exe")) exe = local + ".exe";
        var spec = new ProcessSpec(exe, [.. command.Skip(1), .. args], WorkingFolder: plugin.Folder, Stdin: true,
            Env: new Dictionary<string, string?> { ["NoDefaultCurrentDirectoryInExePath"] = null });
        var job = new PluginJob { Plugin = plugin.Id };
        IRunningProcess p;
        try { p = starter.Start(spec); }
        catch (Exception e) when (e is System.ComponentModel.Win32Exception or InvalidOperationException)
        {
            throw new InvalidOperationException($"{plugin.Name} couldn't start {command[0]}: {e.Message}", e);
        }
        job.Process = p;
        _jobs[job.Id] = job;
        p.Input.Close();
        var output = Pipes.ReadLines(p.Output, l => job.Line(l), "plugin out");
        var errors = Pipes.ReadLines(p.Error, l => job.Error(l), "plugin err");
        _ = Task.Run(async () =>
        {
            await p.WaitForExitAsync();
            await Task.WhenAll(output, errors);
            job.End(p.ExitCode, clock.GetUtcNow().UtcDateTime);
            p.Dispose();
        });
        return job;
    }

    public PluginJob? Find(string id) => _jobs.TryGetValue(id, out var j) ? j : null;

    public bool Stop(string id)
    {
        if (Find(id) is not { Process: { } p } job || job.Done) return false;
        p.Kill(entireTree: true); return true;
    }

    void Forget()
    {
        foreach (var (id, job) in _jobs)
            if (job.Done && clock.GetUtcNow().UtcDateTime - job.Ended > Keep) _jobs.TryRemove(id, out _);
    }
}
