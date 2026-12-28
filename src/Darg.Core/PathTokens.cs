using System.Text;
using System.Text.RegularExpressions;

namespace Darg.Core.Platform;

public sealed class PathTokens
{
    sealed record Root(string Token, string Path, string[] Segments, bool Absolute, bool IgnoreCase, char Separator, bool Unc);

    readonly List<Root> _roots;
    readonly Dictionary<string, Root> _byToken = new(StringComparer.Ordinal);

    static readonly bool UncForwardSlashes = OperatingSystem.IsWindows();

    public static readonly PathTokens None = new(null, null, null, []);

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

    public static PathTokens ForStore(string folder, string? home, IFileStore? files = null)
    {
        FileReads.Note("path tokens", folder);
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
        var projects = ProjectData.Projects(instance, files);
        var repos = chats
            ? projects.SelectMany(p => p.Repos)
            : projects.Where(p => string.Equals(p.Id, projectId, StringComparison.OrdinalIgnoreCase)).SelectMany(p => p.Repos);
        var repo = projectId is null ? null : ProjectData.RepoOf(projectId, instance, files);
        return new PathTokens(repo is null ? null : Path.Combine(repo, ProjectData.FolderName), instance, home, repos.ToList());
    }

    static Root? Make(string token, string? path)
    {
        if (string.IsNullOrWhiteSpace(path)) return null;
        var p = path.Trim();
        var absolute = p.StartsWith('/') || p.StartsWith('\\');
        var segments = p.Split(['\\', '/'], StringSplitOptions.RemoveEmptyEntries);
        if (segments.Length == 0 || (segments.Length == 1 && !absolute)) return null;
        var windows = p.Contains('\\') || (p.Length >= 2 && p[1] == ':' && char.IsAsciiLetter(p[0]));
        var sep = p.Contains('\\') ? '\\' : '/';
        var unc = p.Length >= 2 && p[0] is '\\' or '/' && p[1] is '\\' or '/' && (p.Contains('\\') || UncForwardSlashes);
        if (unc) sep = '\\';
        var canonical = (unc ? @"\\" : absolute ? sep.ToString() : "") + string.Join(sep, segments);
        return new Root(token, canonical, segments, absolute, windows || unc, sep, unc);
    }

    static string? Leaf(string path) => path.Split(['\\', '/'], StringSplitOptions.RemoveEmptyEntries).LastOrDefault();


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

    static bool CanStart(string text, int i)
    {
        if (i == 0) return true;
        var c = text[i - 1];
        return !(char.IsLetterOrDigit(c) || c is '\\' or '/' or ':' or '.' or '_' or '-' or '~' or '{' or '}');
    }

    static int MatchAt(string text, int i, Root root)
    {
        var pos = i;
        var cmp = root.IgnoreCase ? StringComparison.OrdinalIgnoreCase : StringComparison.Ordinal;
        for (var k = 0; k < root.Segments.Length; k++)
        {
            if (k == 0 && root.Unc)
            {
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
            var endsSentence = text[pos] == '.' && (pos + 1 >= text.Length || char.IsWhiteSpace(text[pos + 1]) || text[pos + 1] is '"' or '\'' or '`' or ')');
            if (!endsSentence) return -1;
        }
        return pos;
    }

    static bool IsNameChar(char c) => char.IsLetterOrDigit(c) || c is '-' or '_' or '.' or '~' or '+' or '@' or '$' or '#';

    static int TailEnd(string text, int from)
    {
        var j = from;
        while (j < text.Length && !char.IsWhiteSpace(text[j]) && text[j] is not ('"' or '\'' or '`' or ',' or ';' or '|' or '<' or '>' or '(' or ')' or '[' or ']' or '{' or '}'))
            j++;
        return j;
    }

    static string Slashes(string tail) => tail.Replace(@"\\", "/").Replace('\\', '/');


    static readonly Regex TokenRx = new(@"\{(darg|instance|home|repo:[^{}\\/\r\n]+)\}", RegexOptions.Compiled | RegexOptions.CultureInvariant);

    public string Expand(string text)
    {
        if (string.IsNullOrEmpty(text) || text.IndexOf('{') < 0) return text;
        var first = TokenRx.Match(text);
        if (first.Success && first.Index == 0 && _byToken.TryGetValue(first.Groups[1].Value, out var whole))
        {
            var rest = text[first.Length..];
            if (rest.Length == 0 || rest[0] == '/')
                return whole.Path + (whole.Separator == '/' ? rest : rest.Replace('/', whole.Separator));
        }
        return TokenRx.Replace(text, m => _byToken.TryGetValue(m.Groups[1].Value, out var root) ? root.Path.Replace('\\', '/') : m.Value);
    }


    public AgentRecord Tokenise(AgentRecord r) => Map(r.Clone(), Tokenise);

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
            r.Items[i] = item.MapPictures(f);
        }
        return r;
    }
}
