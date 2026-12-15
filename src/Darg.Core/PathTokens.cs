using System.Text;
using System.Text.RegularExpressions;

namespace Darg.Core.Platform;

/// <summary>Paths in a saved agent written so either machine can read them (AGE-0001): a path under one of this
/// machine's roots is stored as a token plus the rest (<c>{repo:Darg}/docs/design/x.md</c>, <c>{darg}/reports</c>,
/// <c>{darg}/agents/x/previews/a.png</c>, <c>{home}/.claude/…</c>), and turned back into a path under the reading machine's
/// own roots. A path under none of them, and a token this machine has no root for, stay exactly as they are.
/// <para>The class it defends against is one place in another spelling: back slashes, forward slashes, both in one
/// path, JSON's doubled back slashes, another drive-letter case, a trailing slash, and Mac paths. Each separator is
/// matched on its own (so any mix of them matches), Windows roots (a drive letter or a back slash) ignore case, and a
/// root only matches as whole folder names: <c>D:\x\Darg-old</c> isn't under <c>D:\x\Darg</c>.</para>
/// <para>A string that is a path from its start (a cwd, an image, an <c>--add-dir</c> argument) comes back in the
/// root's own separators. A path inside text (a briefing passed as an argument) is tokenised up to the first space or
/// quote and comes back with forward slashes, which Windows reads and which stay valid inside JSON.</para></summary>
public sealed class PathTokens
{
    sealed record Root(string Token, string Path, string[] Segments, bool Absolute, bool IgnoreCase, char Separator, bool Unc);

    readonly List<Root> _roots; // longest first: .darg inside a repo is {darg}, not {repo:…}/.darg
    readonly Dictionary<string, Root> _byToken = new(StringComparer.Ordinal);

    /// <summary>Whether a root spelled <c>//host/share</c> is a Windows share (true on Windows) or the POSIX <c>/host/share</c>.
    /// </summary>
    static readonly bool UncForwardSlashes = OperatingSystem.IsWindows();

    /// <summary>No roots: every path stays as it is.</summary>
    public static readonly PathTokens None = new(null, null, null, []);

    /// <param name="darg">The project's .darg folder.</param>
    /// <param name="instance">The Darg instance folder.</param>
    /// <param name="home">The user's home folder.</param>
    /// <param name="repos">The project's repos; each token is its folder's name, the first of two with one name.</param>
    public PathTokens(string? darg, string? instance, string? home, IEnumerable<string> repos)
    {
        var roots = new List<Root>();
        void Add(string token, string? path)
        {
            if (Make(token, path) is { } r && !_byToken.ContainsKey(token)) { _byToken[token] = r; roots.Add(r); }
        }
        Add("darg", darg);
        Add("instance", instance);
        Add("home", home);
        foreach (var repo in repos)
            if (Leaf(repo) is { Length: > 0 } name && name.IndexOfAny(['{', '}']) < 0) Add("repo:" + name, repo);
        _roots = [.. roots.OrderByDescending(r => r.Segments.Length).ThenByDescending(r => r.Path.Length)];
    }

    /// <summary>The roots for a store folder: a project's agents (<see cref="AgentStore.Folder"/>) get that project's repos
    /// and .darg, Fettle's chats (<see cref="AgentStore.ChatsFolder"/>) every project's repos, as they work across them, and
    /// their project's .darg; both get the instance and the home folder. A folder laid out as before AGE-0003,
    /// <c>&lt;instance&gt;/agents/&lt;project id or ~bench&gt;</c>, is read the same way. Any other folder gets the home folder only.</summary>
    public static PathTokens ForStore(string folder, string? home = null)
    {
        FileReads.Note("path tokens", folder); // reads the instance's project list: never on the UI thread (WOR-0358)
        string instance;
        string? projectId;
        bool chats;
        if (AgentStore.PlaceOf(folder) is { } place) { (instance, projectId, chats) = (place.Instance, place.ProjectId, place.Chats); home ??= place.Home; }
        else
        {
            var full = Path.GetFullPath(folder).TrimEnd('\\', '/');
            var parent = Path.GetDirectoryName(full);
            if (parent is null || !string.Equals(Path.GetFileName(parent), "agents", StringComparison.OrdinalIgnoreCase))
                return new PathTokens(null, null, home, []);
            instance = Path.GetDirectoryName(parent)!;
            projectId = Path.GetFileName(full);
            chats = projectId == AgentStore.NoProject;
            if (chats) projectId = null;
        }
        var projects = ProjectData.Projects(instance);
        var repos = chats
            ? projects.SelectMany(p => p.Repos)
            : projects.Where(p => string.Equals(p.Id, projectId, StringComparison.OrdinalIgnoreCase)).SelectMany(p => p.Repos);
        var repo = projectId is null ? null : ProjectData.RepoOf(projectId, instance);
        return new PathTokens(repo is null ? null : Path.Combine(repo, ProjectData.FolderName), instance, home, repos.ToList());
    }

    static Root? Make(string token, string? path)
    {
        if (string.IsNullOrWhiteSpace(path)) return null;
        var p = path.Trim();
        var absolute = p.StartsWith('/') || p.StartsWith('\\');
        var segments = p.Split(['\\', '/'], StringSplitOptions.RemoveEmptyEntries);
        if (segments.Length == 0 || (segments.Length == 1 && !absolute)) return null; // "/" or "C:" alone: everything's under it
        var windows = p.Contains('\\') || (p.Length >= 2 && p[1] == ':' && char.IsAsciiLetter(p[0]));
        var sep = p.Contains('\\') ? '\\' : '/';
        // \\host\share keeps both leading slashes: with one, Windows reads it as a folder on the current drive. Spelled
        // //host/share (ProjectDetect writes every repo with forward slashes) it's the same place on Windows; on the Mac,
        // POSIX makes //x the same as /x, so there only a back slash says it's a Windows share.
        var unc = p.Length >= 2 && p[0] is '\\' or '/' && p[1] is '\\' or '/' && (p.Contains('\\') || UncForwardSlashes);
        if (unc) sep = '\\';
        var canonical = (unc ? @"\\" : absolute ? sep.ToString() : "") + string.Join(sep, segments);
        return new Root(token, canonical, segments, absolute, windows || unc, sep, unc);
    }

    static string? Leaf(string path) => path.Split(['\\', '/'], StringSplitOptions.RemoveEmptyEntries).LastOrDefault();

    // ---------------------------------------------------------------- to tokens

    /// <summary>Every path under a root in <paramref name="text"/> as its token plus the rest (rest in forward slashes).</summary>
    public string Tokenise(string text)
    {
        if (string.IsNullOrEmpty(text) || _roots.Count == 0) return text;
        StringBuilder? sb = null;
        var copied = 0;
        for (var i = 0; i < text.Length; i++)
        {
            if (!CanStart(text, i)) continue;
            foreach (var root in _roots)
            {
                var end = MatchAt(text, i, root);
                if (end < 0) continue;
                // from the start and running to a separator or the end: the whole string is the path, spaces and all
                var whole = i == 0 && (end == text.Length || text[end] is '\\' or '/');
                var tailEnd = whole ? text.Length : TailEnd(text, end);
                sb ??= new StringBuilder(text.Length);
                sb.Append(text, copied, i - copied).Append('{').Append(root.Token).Append('}').Append(Slashes(text[end..tailEnd]));
                copied = tailEnd;
                i = tailEnd - 1;
                break;
            }
        }
        return sb is null ? text : sb.Append(text, copied, text.Length - copied).ToString();
    }

    /// <summary>A root can start here: not in the middle of a name or a path.</summary>
    static bool CanStart(string text, int i)
    {
        if (i == 0) return true;
        var c = text[i - 1];
        return !(char.IsLetterOrDigit(c) || c is '\\' or '/' or ':' or '.' or '_' or '-' or '~' or '{' or '}');
    }

    /// <summary>Where <paramref name="root"/> ends if it's spelled at <paramref name="i"/>, else -1. Each separator may be
    /// <c>\</c>, <c>/</c> or <c>\\</c>, and the root has to end at a folder name's end.</summary>
    static int MatchAt(string text, int i, Root root)
    {
        var pos = i;
        var cmp = root.IgnoreCase ? StringComparison.OrdinalIgnoreCase : StringComparison.Ordinal;
        for (var k = 0; k < root.Segments.Length; k++)
        {
            if (k == 0 && root.Unc)
            {
                // two separators (\\ or //), or four back slashes as JSON writes them; one is a different place
                var run = 0;
                while (pos + run < text.Length && text[pos + run] is '\\' or '/') run++;
                if (run == 2 || (run == 4 && text.AsSpan(pos, 4).IndexOf('/') < 0)) pos += run; else return -1;
            }
            else if (k > 0 || root.Absolute)
            {
                if (pos >= text.Length) return -1;
                if (text[pos] == '\\') { pos++; if (k > 0 && pos < text.Length && text[pos] == '\\') pos++; }
                else if (text[pos] == '/') pos++;
                else return -1;
            }
            var seg = root.Segments[k];
            if (pos + seg.Length > text.Length || string.Compare(text, pos, seg, 0, seg.Length, cmp) != 0) return -1;
            pos += seg.Length;
        }
        if (pos < text.Length && IsNameChar(text[pos]))
        {
            // D:\x\Darg-old isn't under D:\x\Darg, but a full stop that ends a sentence isn't part of the name
            var endsSentence = text[pos] == '.' && (pos + 1 >= text.Length || char.IsWhiteSpace(text[pos + 1]) || text[pos + 1] is '"' or '\'' or '`' or ')');
            if (!endsSentence) return -1;
        }
        return pos;
    }

    static bool IsNameChar(char c) => char.IsLetterOrDigit(c) || c is '-' or '_' or '.' or '~' or '+' or '@' or '$' or '#';

    /// <summary>The end of a path inside text: the first space, quote, bracket or list separator.</summary>
    static int TailEnd(string text, int from)
    {
        var j = from;
        while (j < text.Length && !char.IsWhiteSpace(text[j]) && text[j] is not ('"' or '\'' or '`' or ',' or ';' or '|' or '<' or '>' or '(' or ')' or '[' or ']' or '{' or '}'))
            j++;
        return j;
    }

    static string Slashes(string tail) => tail.Replace(@"\\", "/").Replace('\\', '/');

    // ---------------------------------------------------------------- back to paths

    static readonly Regex TokenRx = new(@"\{(darg|instance|home|repo:[^{}\\/\r\n]+)\}", RegexOptions.Compiled | RegexOptions.CultureInvariant);

    /// <summary>Every token in <paramref name="text"/> this machine has a root for, as a path under it.</summary>
    public string Expand(string text)
    {
        if (string.IsNullOrEmpty(text) || text.IndexOf('{') < 0) return text;
        // the whole string is the path (it starts with a token, with a separator or nothing after): the root's own separators
        var first = TokenRx.Match(text);
        if (first.Success && first.Index == 0 && _byToken.TryGetValue(first.Groups[1].Value, out var whole))
        {
            var rest = text[first.Length..];
            if (rest.Length == 0 || rest[0] == '/')
                return whole.Path + (whole.Separator == '/' ? rest : rest.Replace('/', whole.Separator));
        }
        // inside text: forward slashes, which read everywhere; a token with no root here is kept for a machine that has it
        return TokenRx.Replace(text, m => _byToken.TryGetValue(m.Groups[1].Value, out var root) ? root.Path.Replace('\\', '/') : m.Value);
    }

    // ---------------------------------------------------------------- records

    /// <summary>A copy of <paramref name="r"/> to write: its cwd, plan, arguments and pictures as tokens. The record
    /// itself is left alone (it may be one an agent still holds).</summary>
    public AgentRecord Tokenise(AgentRecord r) => Map(r.Clone(), Tokenise);

    /// <summary><paramref name="r"/>, just read, with its tokens turned into this machine's paths, in place.</summary>
    public AgentRecord Expand(AgentRecord r) => Map(r, Expand);

    static AgentRecord Map(AgentRecord r, Func<string, string> f)
    {
        r.Cwd = f(r.Cwd ?? "");
        if (r.Plan is not null) r.Plan = f(r.Plan);
        r.Args = r.Args?.Select(f).ToList() ?? [];
        if (r.Items is null) { r.Items = []; return r; }
        for (var i = 0; i < r.Items.Count; i++)
        {
            var item = r.Items[i];
            if (item is null || !item.HasPictures) continue;
            r.Items[i] = item.MapPictures(f); // items are shared with the agent's own snapshot: never change one in place
        }
        return r;
    }
}
