using System.Net;
using System.Net.Sockets;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
using System.Text.RegularExpressions;

namespace Darg.Core.Remote;

/// <summary>An HTML page an agent made to show something richer than text (a review, a picker, a
/// comparison). Kept on this machine, never in anyone's cloud: one folder per agent under the project's
/// data, <c>&lt;instance&gt;/projects/&lt;project&gt;/artifacts/&lt;agent&gt;/&lt;name&gt;.html</c>.</summary>
public sealed record Artifact(string Project, string Agent, string Path, string Title, DateTime Modified)
{
    public string File => System.IO.Path.GetFileName(Path);
}

/// <summary>Where artifacts live, and reading them back.</summary>
public static class ArtifactStore
{
    /// <summary>A project's artifacts folder (one subfolder per agent).</summary>
    public static string Folder(string projectId, string instanceFolder) =>
        Path.Combine(ProjectData.Root(projectId, instanceFolder), "artifacts");

    /// <summary>The folder one agent writes its artifacts into (made if missing, so it can be --add-dir'd).</summary>
    public static string AgentFolder(string projectId, string agentId, string instanceFolder, IFileStore files)
    {
        var dir = AgentPath(projectId, agentId, instanceFolder);
        files.CreateDirectory(dir);
        return dir;
    }

    /// <summary>Where <see cref="AgentFolder"/> is, without making it (WOR-0279: making it can wait on a busy drive).</summary>
    public static string AgentPath(string projectId, string agentId, string instanceFolder) =>
        Path.Combine(Folder(projectId, instanceFolder), Safe(agentId));

    /// <summary>Every artifact in a project, newest first.</summary>
    public static List<Artifact> List(string projectId, string instanceFolder, IFileStore files)
    {
        var root = Folder(projectId, instanceFolder);
        FileReads.Note("artifacts", root);
        var all = new List<Artifact>();
        if (!files.DirectoryExists(root)) return all;
        foreach (var dir in files.Folders(root))
            foreach (var f in files.Files(dir))
                if (IsArtifact(f) && Read(projectId, f, files) is { } a) all.Add(a);
        return all.OrderByDescending(a => a.Modified).ToList();
    }

    /// <summary>The artifact a file is, if it sits in an agent's artifacts folder.</summary>
    public static Artifact? Read(string projectId, string file, IFileStore files)
    {
        if (!files.Exists(file)) return null;
        var agent = Path.GetFileName(Path.GetDirectoryName(Path.GetFullPath(file))) ?? "";
        return new Artifact(projectId, agent, Path.GetFullPath(file), Title(file, files), files.LastWriteTime(file));
    }

    /// <summary>The ending of an image review: rows of pictures that Darg shows as a picker of its own
    /// (<see cref="ArtifactServer.ReviewPage"/>), so an agent doesn't write one each time.</summary>
    public const string ReviewSuffix = ".review.json";

    /// <summary>An HTML page or an image review.</summary>
    public static bool IsArtifact(string file) => !MineCopy.Is(file) && (
        file.EndsWith(".html", StringComparison.OrdinalIgnoreCase) || file.EndsWith(".htm", StringComparison.OrdinalIgnoreCase) || IsReview(file));

    public static bool IsReview(string file) => file.EndsWith(ReviewSuffix, StringComparison.OrdinalIgnoreCase);

    /// <summary>The page's &lt;title&gt; (a review's "title"), else its file name made readable ("art-review" → "art review").</summary>
    public static string Title(string file, IFileStore files)
    {
        if (IsReview(file))
        {
            try
            {
                if (JsonNode.Parse(files.ReadAllText(file)) is JsonObject o && o["title"] is JsonValue v && v.TryGetValue<string>(out var t) && t.Trim().Length > 0)
                    return Regex.Replace(t.Trim(), @"\s+", " ");
            }
            catch (Exception e) when (e is IOException or JsonException or UnauthorizedAccessException) { }
            var bare = Path.GetFileName(file);
            return bare[..^ReviewSuffix.Length].Replace('-', ' ').Replace('_', ' ');
        }
        try
        {
            using var r = new StreamReader(file);
            var head = new char[16384];
            var n = r.ReadBlock(head, 0, head.Length);
            var m = Regex.Match(new string(head, 0, n), @"<title[^>]*>\s*(.*?)\s*</title>", RegexOptions.IgnoreCase | RegexOptions.Singleline);
            if (m.Success && m.Groups[1].Value.Length > 0) return WebUtility.HtmlDecode(Regex.Replace(m.Groups[1].Value, @"\s+", " "));
        }
        catch (IOException) { }
        return Path.GetFileNameWithoutExtension(file).Replace('-', ' ').Replace('_', ' ');
    }

    /// <summary>Whether a path is an artifact (an .html file inside a project's artifacts folder):
    /// returns (project, agent) when it is.</summary>
    public static (string Project, string Agent)? Owner(string path, string instanceFolder, IFileStore files)
    {
        string full;
        try { full = Path.GetFullPath(path); } catch (Exception) { return null; }
        if (!IsArtifact(full)) return null;
        var instance = instanceFolder;
        // a project with a repo keeps its artifacts in <repo>/.darg/artifacts/<agent>/<file>
        if (InstanceConfigOrNull(instance, files) is { } config)
            foreach (var p in config.Projects)
            {
                if (ProjectData.RepoOf(p.Id, instance) is null) continue;
                var own = Path.GetFullPath(Folder(p.Id, instance)) + Path.DirectorySeparatorChar;
                if (!full.StartsWith(own, StringComparison.OrdinalIgnoreCase)) continue;
                var rest = full[own.Length..].Split(Path.DirectorySeparatorChar);
                return rest.Length == 2 ? (p.Id, rest[0]) : null;
            }
        var projects = Path.GetFullPath(Path.Combine(instance, "projects")) + Path.DirectorySeparatorChar;
        if (!full.StartsWith(projects, StringComparison.OrdinalIgnoreCase)) return null;
        var parts = full[projects.Length..].Split(Path.DirectorySeparatorChar);
        // <project>/artifacts/<agent>/<file>
        return parts.Length == 4 && parts[1].Equals("artifacts", StringComparison.OrdinalIgnoreCase) ? (parts[0], parts[2]) : null;
    }

    static InstanceConfig? InstanceConfigOrNull(string instance, IFileStore files)
    {
        try { return files.Exists(InstanceConfig.FilePath(instance)) ? InstanceConfig.Load(instance) : null; }
        catch (Exception e) when (e is IOException or JsonException) { return null; }
    }

    /// <summary>What an agent is told about artifacts (appended to its system prompt). Free of the characters
    /// a shell might take as syntax (angle brackets, double quotes, ampersands, pipes): it goes on a command line.</summary>
    public static string Briefing(string folder) =>
        "Artifacts in Darg: to show the person something richer than text (a review page, a picker, a comparison, " +
        $"a table, a chart), write a self-contained HTML file into {folder}, one file per artifact, with a clear title element. " +
        "Darg lists it under Artifacts and opens it in the app, and it never leaves this machine; don't use Claude's cloud artifacts. " +
        "Inline your CSS and JS (no CDNs unless the page is useless without one). Show a local image by giving img a src of /file/ followed by " +
        "its absolute path, for example /file/D:/art/card-12.png; only image files are served that way. " +
        "It is two-way: the page can call darg.send(data) (a string, or anything JSON can carry; it returns a promise of true " +
        "once delivered) and that arrives to you as a message starting From artifact. Use it for picks, approvals, ratings and comments: " +
        "give the page a clear Send button, show on the page that it was sent, and keep the page's own state so the person can send more than once. " +
        "To change an artifact, edit its file; the person reloads it. " +
        "For picking between images (art candidates, renders, variants) don't write a page: Darg has a picker of its own. " +
        $"Write a JSON file whose name ends in {ReviewSuffix} into that folder, holding an object with title, an optional note, " +
        "an optional folder (relative image paths are taken from it), and rows: a list of objects each with id, an optional note, " +
        "an optional original (the image in use now, shown first) and candidates (a list of image paths). " +
        "The person picks one image per row, or none for another pass, adds a note per row, and sends. The reply is one line per row: " +
        "the id, a colon, then the picked file's name, or original, or NEEDS PASS, then optionally a vertical bar and the note.";

    static string Safe(string s) => FileNames.Safe(s);
}

/// <summary>Something an artifact page sent back with darg.send().</summary>
public sealed record ArtifactReply(string Project, string Agent, string File, string Text);

/// <summary>Serves artifacts to the app's web view (and any browser on this machine) on localhost, with a
/// small darg.send() bridge put into each page, and raises <see cref="Reply"/> when a page sends.
/// Routes: /a/&lt;project&gt;/&lt;agent&gt;/&lt;file&gt; (the artifact, and files beside it),
/// /file/&lt;absolute path&gt; (images only), POST /reply/&lt;token&gt;/&lt;project&gt;/&lt;agent&gt;/&lt;file&gt;.
/// The token is only in pages this server hands out, so another site can't post into an agent.</summary>
public sealed class ArtifactServer : IDisposable
{
    public const int PreferredPort = 47817;
    const int MaxReply = 1 << 20;
    static readonly HashSet<string> ImageExts = new(StringComparer.OrdinalIgnoreCase) { ".png", ".jpg", ".jpeg", ".gif", ".webp", ".bmp", ".svg", ".avif" };

    readonly IHttpHost _http;
    readonly IFileStore _files;
    readonly string _instance;
    readonly string _token;
    readonly CancellationTokenSource _stop = new();

    public int Port { get; }
    public string Root => $"http://localhost:{Port}/";
    /// <summary>The Darg API's address, token included: POST to this plus /&lt;command&gt; runs one. Agents get it as DARG_API.</summary>
    public string ApiUrl => $"{Root}api/{_token}";
    public event Action<ArtifactReply>? Reply;
    /// <summary>Set by the app: why a page's send can't go to its agent (AGE-0006: it runs on another machine), or null when it
    /// can. A refused send answers 409 with the reason as text, so <c>darg.send()</c> resolves false.</summary>
    public Func<ArtifactReply, Task<string?>>? Refuse { get; set; }
    /// <summary>Set by the app: the agents it runs, as JSON (GET /agents/&lt;token&gt;). Fettle reads it.</summary>
    public Func<Task<string>>? ListAgents { get; set; }
    /// <summary>Set by the app: close these agents' sessions and say what happened (POST /agents/&lt;token&gt;/close,
    /// the ids in the body). Fettle closes agents through it when Philip asks.</summary>
    public Func<IReadOnlyList<string>, Task<string>>? CloseAgents { get; set; }
    /// <summary>The Darg API the app registers its commands in (GET /api/&lt;token&gt; lists them,
    /// GET or POST /api/&lt;token&gt;/&lt;name&gt; runs one, its arguments as a JSON object in the body or the query string).</summary>
    public DargApi Api { get; } = new();
    /// <summary>Set by the app: a project's plugin by its id (HOM-0001), for /p/ pages and their runs.</summary>
    public Func<string, string, PluginInfo?>? FindPlugin { get; set; }
    /// <summary>Set by the app: the theme's colours by key, handed to plugin pages as <c>darg.theme</c> and <c>--darg-Key</c> CSS variables.</summary>
    public Func<IReadOnlyDictionary<string, string>>? Theme { get; set; }
    /// <summary>The plugin commands pages have started. The app gives it the starter it runs them with; until then none can start.</summary>
    public PluginRunner Runs { get; set; } = new(new NoProcessStarter());

    /// <summary>The address a project's plugin page is shown at.</summary>
    public string PluginUrl(string project, PluginInfo p) =>
        $"{Root}p/{Uri.EscapeDataString(project)}/{Uri.EscapeDataString(p.Id)}/{Esc(p.Page.Replace('\\', '/'))}";

    ArtifactServer(string instance, int port, string token, IFileStore files, IHttpHosting hosting)
    {
        _instance = instance; Port = port; _token = token; _files = files;
        _http = hosting.Start(Root);
        _ = Task.Run(Loop);
    }

    /// <summary>Start serving an instance's artifacts: on the usual port if it's free (so a page left open in
    /// a browser still works after a restart), else on any free one.</summary>
    public static ArtifactServer Start(string instanceFolder, IFileStore files, int port = PreferredPort, IRemoteListening? listening = null, IHttpHosting? hosting = null)
    {
        hosting ??= NetworkDefaults.Hosting;
        var instance = instanceFolder;
        var token = Token(instance, files);
        try { return new ArtifactServer(instance, port, token, files, hosting); }
        catch (HttpPortInUseException) { return new ArtifactServer(instance, FreePort(listening ?? NetworkDefaults.Listening), token, files, hosting); }
    }

    /// <summary>The address a browser or the web view opens an artifact at.</summary>
    public string Url(Artifact a) => $"{Root}a/{Uri.EscapeDataString(a.Project)}/{Uri.EscapeDataString(a.Agent)}/{Uri.EscapeDataString(a.File)}";

    /// <summary>The instance's reply token: kept in the instance folder so open pages keep working across restarts.</summary>
    static string Token(string instance, IFileStore files)
    {
        var file = Path.Combine(instance, "artifact-token");
        try { if (files.Exists(file) && files.ReadAllText(file).Trim() is { Length: >= 32 } t) return t; } catch (IOException) { }
        var fresh = Convert.ToHexString(RandomNumberGenerator.GetBytes(16)).ToLowerInvariant();
        try { files.CreateDirectory(instance); files.WriteAllText(file, fresh); } catch (IOException) { }
        return fresh;
    }

    static int FreePort(IRemoteListening listening)
    {
        using var l = listening.Listen(IPAddress.Loopback, 0, dualMode: false);
        return l.LocalEndpoint.Port;
    }

    async Task Loop()
    {
        while (!_stop.IsCancellationRequested)
        {
            IHttpContextIn ctx;
            try { ctx = await _http.GetContextAsync(); }
            catch (Exception) { if (_stop.IsCancellationRequested || !_http.IsListening) return; continue; }
            _ = Task.Run(() => Handle(ctx));
        }
    }

    async Task Handle(IHttpContextIn ctx)
    {
        var res = ctx.Response;
        try
        {
            var parts = ctx.Request.Url!.AbsolutePath.Split('/', StringSplitOptions.RemoveEmptyEntries).Select(Uri.UnescapeDataString).ToArray();
            if (parts.Length >= 4 && parts[0] == "a" && ctx.Request.HttpMethod == "GET")
                await ServeArtifact(res, parts[1], parts[2], string.Join('/', parts[3..]));
            else if (parts.Length >= 2 && parts[0] == "file" && ctx.Request.HttpMethod == "GET")
                await ServeImage(res, string.Join('/', parts[1..]));
            else if (parts.Length == 5 && parts[0] == "reply" && ctx.Request.HttpMethod == "POST")
                await TakeReply(ctx, parts[1], parts[2], parts[3], parts[4]);
            else if (parts.Length is 2 or 3 && parts[0] == "api")
            {
                StallWatch.Shared.Count(parts.Length == 3 ? $"Api {parts[2]}" : "Api"); // for perf.log (WOR-0161)
                await CallApi(ctx, parts[1], parts.Length == 3 ? parts[2] : null);
            }
            else if (parts.Length is 2 or 3 && parts[0] == "agents")
                await Agents(ctx, parts[1], parts.Length == 3 ? parts[2] : null);
            else if (parts.Length >= 4 && parts[0] == "p" && ctx.Request.HttpMethod == "GET")
                await ServePlugin(res, parts[1], parts[2], string.Join('/', parts[3..]));
            else if (parts.Length == 4 && parts[0] == "prun" && ctx.Request.HttpMethod == "POST")
                await RunPlugin(ctx, parts[1], parts[2], parts[3]);
            else if (parts.Length == 3 && parts[0] == "pjob" && ctx.Request.HttpMethod == "GET")
                await ReadJob(ctx, parts[1], parts[2]);
            else if (parts.Length == 3 && parts[0] == "pstop" && ctx.Request.HttpMethod == "POST")
            {
                if (!Allowed(parts[1])) { res.StatusCode = 403; return; }
                res.StatusCode = Runs.Stop(parts[2]) ? 204 : 404;
            }
            else res.StatusCode = 404;
        }
        catch (Exception swallowed) { System.Diagnostics.Trace.WriteLine($"Artifacts: {swallowed.Message}"); try { res.StatusCode = 500; } catch (Exception swallowed2) when (swallowed2 is System.ObjectDisposedException or System.InvalidOperationException or System.Net.HttpListenerException) { } }
        finally { try { res.Close(); } catch (Exception swallowed) when (swallowed is System.ObjectDisposedException or System.InvalidOperationException or System.Net.HttpListenerException) { } }
    }

    async Task ServeArtifact(IHttpResponseOut res, string project, string agent, string rel)
    {
        var dir = Path.GetFullPath(Path.Combine(ArtifactStore.Folder(project, _instance), agent)) + Path.DirectorySeparatorChar;
        var file = Path.GetFullPath(Path.Combine(dir, rel));
        // nothing outside that agent's folder, however the path is spelled
        if (!file.StartsWith(dir, StringComparison.OrdinalIgnoreCase) || !_files.Exists(file)) { res.StatusCode = 404; return; }
        res.Headers["Cache-Control"] = "no-store";
        var reply = $"/reply/{_token}/{Esc(project)}/{Esc(agent)}/{Esc(Path.GetRelativePath(dir, file).Replace('\\', '/'))}";
        if (ArtifactStore.IsReview(file))
            await Write(res, Encoding.UTF8.GetBytes(WithBridge(ReviewPage(_files.ReadAllText(file), ArtifactStore.Title(file, _files)), reply)), "text/html; charset=utf-8");
        else if (Path.GetExtension(file).ToLowerInvariant() is ".html" or ".htm")
        {
            var html = WithBridge(_files.ReadAllText(file), reply);
            await Write(res, Encoding.UTF8.GetBytes(html), "text/html; charset=utf-8");
        }
        else await Write(res, _files.ReadAllBytes(file), ContentType(file));
    }

    async Task ServeImage(IHttpResponseOut res, string path)
    {
        // "/file/D:/x.png" arrives as "D:/x.png"; "/file/home/me/x.png" as "home/me/x.png" (put the root back)
        if (!OperatingSystem.IsWindows() && !path.StartsWith('/')) path = "/" + path;
        string full;
        try { full = Path.GetFullPath(path); } catch (Exception) { res.StatusCode = 404; return; }
        if (!Path.IsPathRooted(path) || !ImageExts.Contains(Path.GetExtension(full)) || !_files.Exists(full)) { res.StatusCode = 404; return; }
        await Write(res, _files.ReadAllBytes(full), ContentType(full));
    }

    bool Allowed(string token) => CryptographicOperations.FixedTimeEquals(Encoding.UTF8.GetBytes(token), Encoding.UTF8.GetBytes(_token));

    /// <summary>The agents: listed (GET), or the ids in the body closed (POST .../close). Needs the token.</summary>
    async Task Agents(IHttpContextIn ctx, string token, string? action)
    {
        var res = ctx.Response;
        if (!Allowed(token)) { res.StatusCode = 403; return; }
        var method = ctx.Request.HttpMethod;
        if (action is null && method == "GET")
        {
            if (ListAgents is null) { res.StatusCode = 503; return; }
            await Write(res, Encoding.UTF8.GetBytes(await ListAgents()), "application/json");
        }
        else if (action == "close" && method == "POST")
        {
            if (CloseAgents is null) { res.StatusCode = 503; return; }
            using var reader = new StreamReader(ctx.Request.InputStream, Encoding.UTF8);
            var body = await reader.ReadToEndAsync();
            if (body.Length > MaxReply) { res.StatusCode = 413; return; }
            await Write(res, Encoding.UTF8.GetBytes(await CloseAgents(Ids(body))), "text/plain; charset=utf-8");
        }
        else res.StatusCode = 404;
    }

    /// <summary>An API call: the command list (no name), or a command run with the body's JSON and the query string.</summary>
    async Task CallApi(IHttpContextIn ctx, string token, string? name)
    {
        var res = ctx.Response;
        if (!Allowed(token)) { res.StatusCode = 403; return; }
        if (name is null) { await Write(res, Encoding.UTF8.GetBytes(Api.Help()), "text/plain; charset=utf-8"); return; }
        var body = "";
        if (ctx.Request.HasEntityBody)
        {
            using var reader = new StreamReader(ctx.Request.InputStream, Encoding.UTF8);
            body = await reader.ReadToEndAsync();
            if (body.Length > MaxReply) { res.StatusCode = 413; return; }
        }
        var q = ctx.Request.QueryString;
        var query = q.AllKeys.OfType<string>().Select(k => new KeyValuePair<string, string>(k, q[k] ?? ""));
        var (status, text) = await Api.Call(name, ApiArgs.Parse(body, query));
        res.StatusCode = status;
        var t = text.TrimStart();
        await Write(res, Encoding.UTF8.GetBytes(text), t.StartsWith('[') || t.StartsWith('{') ? "application/json" : "text/plain; charset=utf-8");
    }

    /// <summary>Agent ids out of a body however it's written: spaces, commas, lines or a JSON array.</summary>
    public static IReadOnlyList<string> Ids(string body) =>
        Regex.Matches(body, "[A-Za-z0-9_-]+").Select(m => m.Value).Distinct().ToList();

    async Task TakeReply(IHttpContextIn ctx, string token, string project, string agent, string file)
    {
        if (!Allowed(token)) { ctx.Response.StatusCode = 403; return; }
        var buf = new byte[MaxReply + 1];
        int n = 0, r;
        while (n <= MaxReply && (r = await ctx.Request.InputStream.ReadAsync(buf.AsMemory(n, buf.Length - n))) > 0) n += r;
        if (n > MaxReply) { ctx.Response.StatusCode = 413; return; }
        var text = Encoding.UTF8.GetString(buf, 0, n);
        if (Reply is null) { ctx.Response.StatusCode = 503; return; }
        var reply = new ArtifactReply(project, agent, file, text);
        if (Refuse is { } refuse && await refuse(reply) is { } why)
        {
            ctx.Response.StatusCode = 409;
            await Write(ctx.Response, Encoding.UTF8.GetBytes(why), "text/plain; charset=utf-8");
            return;
        }
        Reply(reply);
        ctx.Response.StatusCode = 204;
    }

    /// <summary>A file of a plugin's folder (nothing outside it); its HTML pages get the plugin bridge.</summary>
    async Task ServePlugin(IHttpResponseOut res, string project, string plugin, string rel)
    {
        if (FindPlugin?.Invoke(project, plugin) is not { } p) { res.StatusCode = 404; return; }
        var dir = p.Folder.TrimEnd('\\', '/') + Path.DirectorySeparatorChar;
        var file = Path.GetFullPath(Path.Combine(dir, rel));
        if (!file.StartsWith(dir, StringComparison.OrdinalIgnoreCase) || !_files.Exists(file)) { res.StatusCode = 404; return; }
        res.Headers["Cache-Control"] = "no-store";
        if (Path.GetExtension(file).ToLowerInvariant() is ".html" or ".htm")
            await Write(res, Encoding.UTF8.GetBytes(WithPluginBridge(_files.ReadAllText(file), project, p.Id)), "text/html; charset=utf-8");
        else await Write(res, _files.ReadAllBytes(file), ContentType(file));
    }

    /// <summary>Start a plugin's command with the body's JSON array as its arguments: answers {"job": id}.</summary>
    async Task RunPlugin(IHttpContextIn ctx, string token, string project, string plugin)
    {
        var res = ctx.Response;
        if (!Allowed(token)) { res.StatusCode = 403; return; }
        if (FindPlugin?.Invoke(project, plugin) is not { } p) { res.StatusCode = 404; return; }
        using var reader = new StreamReader(ctx.Request.InputStream, Encoding.UTF8);
        var body = await reader.ReadToEndAsync();
        if (body.Length > MaxReply) { res.StatusCode = 413; return; }
        string[] args;
        try { args = body.Trim().Length == 0 ? [] : JsonSerializer.Deserialize<string[]>(body) ?? []; }
        catch (JsonException) { await Json(res, 400, new JsonObject { ["error"] = "The body must be a JSON array of strings." }); return; }
        try { await Json(res, 200, new JsonObject { ["job"] = Runs.Start(p, args).Id }); }
        catch (InvalidOperationException e) { await Json(res, 400, new JsonObject { ["error"] = e.Message }); }
    }

    /// <summary>A run's output from line ?from=n on: {"lines", "next", "done", "exit", "errors"}.</summary>
    async Task ReadJob(IHttpContextIn ctx, string token, string id)
    {
        var res = ctx.Response;
        if (!Allowed(token)) { res.StatusCode = 403; return; }
        if (Runs.Find(id) is not { } job) { res.StatusCode = 404; return; }
        var from = int.TryParse(ctx.Request.QueryString["from"], out var f) ? Math.Max(0, f) : 0;
        var (lines, done, exit, errors) = job.Read(from);
        var arr = new JsonArray();
        foreach (var l in lines) arr.Add(l);
        await Json(res, 200, new JsonObject { ["lines"] = arr, ["next"] = from + lines.Count, ["done"] = done, ["exit"] = exit, ["errors"] = errors });
    }

    static async Task Json(IHttpResponseOut res, int status, JsonObject o)
    {
        res.StatusCode = status;
        await Write(res, Encoding.UTF8.GetBytes(o.ToJsonString()), "application/json");
    }

    /// <summary>A plugin page with its bridge put in: <c>darg.run(args, onLine)</c> runs the plugin's command and resolves
    /// with {exit, lines, output, errors, stopped} once it ends (its <c>stop()</c> ends it sooner); <c>darg.theme</c> holds the
    /// theme's colours, also set as <c>--darg-Key</c> CSS variables on the page.</summary>
    public string WithPluginBridge(string html, string project, string plugin)
    {
        var theme = new JsonObject();
        foreach (var (k, v) in Theme?.Invoke() ?? new Dictionary<string, string>()) theme[k] = v;
        string S(string s) => JsonSerializer.Serialize(s); // escapes < > &, so nothing can end the script element
        var script = "<script>(function(){var T=" + S(_token) + ",P=" + S(Uri.EscapeDataString(project)) + ",G=" + S(Uri.EscapeDataString(plugin)) +
            ",theme=" + JsonSerializer.Serialize(theme.ToJsonString()) + ";theme=JSON.parse(theme);" +
            "var r=document.documentElement;for(var k in theme)r.style.setProperty('--darg-'+k,theme[k]);" +
            "function stopJob(j){return fetch('/pstop/'+T+'/'+j,{method:'POST'})}" +
            "function run(args,onLine){var st={stopped:false,job:null};" +
            "var pr=fetch('/prun/'+T+'/'+P+'/'+G,{method:'POST',headers:{'Content-Type':'application/json'},body:JSON.stringify(args||[])})" +
            ".then(function(res){return res.json().then(function(j){if(!res.ok)throw new Error(j.error||('HTTP '+res.status));return j})})" +
            ".then(function(j){st.job=j.job;if(st.stopped)stopJob(j.job);var from=0,all=[];" +
            "return new Promise(function(resolve,reject){function poll(){fetch('/pjob/'+T+'/'+st.job+'?from='+from).then(function(x){return x.json()}).then(function(s){" +
            "for(var i=0;i<s.lines.length;i++){all.push(s.lines[i]);if(onLine)try{onLine(s.lines[i])}catch(e){}}from=s.next;" +
            "if(s.done)resolve({exit:s.exit,lines:all,output:all.join('\\n'),errors:s.errors,stopped:st.stopped});else setTimeout(poll,120)},reject)}poll()})});" +
            "pr.stop=function(){st.stopped=true;if(st.job)return stopJob(st.job)};return pr}" +
            "window.darg={theme:theme,run:run,project:decodeURIComponent(P),plugin:decodeURIComponent(G)}})();</script>";
        var head = Regex.Match(html, @"<head(\s[^>]*)?>", RegexOptions.IgnoreCase);
        return head.Success ? html.Insert(head.Index + head.Length, script) : script + html;
    }

    /// <summary>The page with the bridge put in: inside &lt;head&gt; if it has one, else first.</summary>
    public static string WithBridge(string html, string replyPath)
    {
        var script = "<script>window.darg=window.workbench={send:function(d){return fetch(" + Js(replyPath) +
                     ",{method:'POST',headers:{'Content-Type':'text/plain'},body:typeof d==='string'?d:JSON.stringify(d,null,1)})" +
                     ".then(function(r){return r.ok},function(){return false})}};</script>";
        var head = Regex.Match(html, @"<head(\s[^>]*)?>", RegexOptions.IgnoreCase);
        return head.Success ? html.Insert(head.Index + head.Length, script) : script + html;
    }

    static readonly Lazy<string> ReviewTemplate = new(() =>
    {
        using var s = typeof(ArtifactServer).Assembly.GetManifestResourceStream("Darg.Core.Review.html")
                      ?? throw new InvalidOperationException("Review.html isn't embedded");
        using var reader = new StreamReader(s, Encoding.UTF8);
        return reader.ReadToEnd();
    });

    /// <summary>The picker page for an image review's JSON. JSON that doesn't read still gives a page saying why,
    /// so the person sees the fault rather than a blank.</summary>
    public static string ReviewPage(string json, string title)
    {
        string data = "null", error = "null";
        try
        {
            var node = JsonNode.Parse(json);
            if (node is JsonObject o && (o["rows"] ?? o["jobs"]) is JsonArray) data = node.ToJsonString();
            else error = JsonSerializer.Serialize("This review has no rows: it needs an object with a rows list.");
        }
        catch (JsonException e) { error = JsonSerializer.Serialize("This review's JSON doesn't read: " + e.Message); }
        // the default encoder writes < > & as \u escapes, so nothing in the data can end the script element
        return ReviewTemplate.Value.Replace("__TITLE__", WebUtility.HtmlEncode(title)).Replace("__DATA__", data).Replace("__ERROR__", error);
    }

    static string Js(string s) => "'" + s.Replace("\\", "\\\\").Replace("'", "\\'") + "'";
    static string Esc(string s) => string.Join('/', s.Split('/').Select(Uri.EscapeDataString));

    static async Task Write(IHttpResponseOut res, byte[] body, string type)
    {
        res.ContentType = type;
        res.ContentLength64 = body.Length;
        await res.OutputStream.WriteAsync(body);
    }

    static string ContentType(string file) => Path.GetExtension(file).ToLowerInvariant() switch
    {
        ".html" or ".htm" => "text/html; charset=utf-8", ".css" => "text/css", ".js" => "text/javascript", ".json" => "application/json",
        ".png" => "image/png", ".jpg" or ".jpeg" => "image/jpeg", ".gif" => "image/gif", ".webp" => "image/webp", ".bmp" => "image/bmp",
        ".svg" => "image/svg+xml", ".avif" => "image/avif", ".txt" or ".md" => "text/plain; charset=utf-8", _ => "application/octet-stream",
    };

    public void Dispose()
    {
        _stop.Cancel();
        _http.Dispose();
        _stop.Dispose();
    }
}
