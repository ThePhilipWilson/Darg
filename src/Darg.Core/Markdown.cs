using System.Globalization;
using System.Text;
using System.Text.RegularExpressions;

namespace Darg.Core.Platform;

public sealed record Span(string Text, bool Bold = false, bool Italic = false, bool Code = false, string? Link = null);

public abstract record MdBlock;
public sealed record MdHeading(int Level, IReadOnlyList<Span> Spans) : MdBlock;
public sealed record MdParagraph(IReadOnlyList<Span> Spans) : MdBlock;
public sealed record MdList(bool Ordered, int Start, IReadOnlyList<IReadOnlyList<Span>> Items) : MdBlock;
public sealed record MdCode(string Language, string Text) : MdBlock;
public sealed record MdQuote(IReadOnlyList<Span> Spans) : MdBlock;
public sealed record MdTable(IReadOnlyList<IReadOnlyList<IReadOnlyList<Span>>> Rows) : MdBlock;
public sealed record MdRule : MdBlock;
public sealed record MdImage(string Alt, string Src, string? Link = null, int? Width = null);
public sealed record MdImages(IReadOnlyList<MdImage> Images, bool Centred = false) : MdBlock
{
    public bool Equals(MdImages? other) => other is not null && Centred == other.Centred && Images.SequenceEqual(other.Images);
    public override int GetHashCode() => HashCode.Combine(Images.Count, Centred);
}

public static class Markdown
{
    static readonly Regex Bullet = new(@"^\s*[-*+]\s+(.*)$");
    static readonly Regex Numbered = new(@"^\s*(\d+)[.)]\s+(.*)$");
    static readonly Regex Heading = new(@"^(#{1,6})\s+(.*?)\s*#*\s*$");
    const string Target = @"\(\s*<?(?<{0}>[^)\s>]+)>?(?:\s+""[^""]*"")?\s*\)";
    static readonly Regex MdImg = new(
        @"\[!\[(?<alt>[^\]]*)\]" + string.Format(CultureInfo.InvariantCulture, Target, "src") + @"\]" + string.Format(CultureInfo.InvariantCulture, Target, "link")
        + @"|!\[(?<alt>[^\]]*)\]" + string.Format(CultureInfo.InvariantCulture, Target, "src"));
    static readonly Regex HtmlTag = new(@"</?(?:a|img|p|div|br|center|picture|source|span|sub|sup)(?:\s[^>]*)?/?>", RegexOptions.IgnoreCase);
    static readonly Regex Attr = new(@"\b(?<name>src|alt|href|width|align)\s*=\s*(?:""(?<v>[^""]*)""|'(?<v>[^']*)'|(?<v>[^\s>]+))", RegexOptions.IgnoreCase);
    static readonly Regex TableSep = new(@"^\s*\|?\s*:?-{2,}:?\s*(\|\s*:?-{2,}:?\s*)*\|?\s*$");

    public static string StripProperties(string text)
    {
        var t = text.Replace("\r\n", "\n");
        if (!t.StartsWith("---\n", StringComparison.Ordinal)) return t;
        var end = t.IndexOf("\n---", 4, StringComparison.Ordinal);
        return end < 0 ? t : t[(end + 4)..].TrimStart('\n');
    }

    public static List<MdBlock> Parse(string text)
    {
        var lines = StripProperties(text).Split('\n');
        var blocks = new List<MdBlock>();
        var para = new List<string>();
        void Flush()
        {
            if (para.Count > 0) blocks.Add(new MdParagraph(Inline(string.Join("\n", para.Select(l => l.Trim())))));
            para.Clear();
        }

        for (var i = 0; i < lines.Length; i++)
        {
            var line = lines[i];
            if (line.TrimStart().StartsWith("```", StringComparison.Ordinal))
            {
                Flush();
                var lang = line.Trim()[3..].Trim();
                var code = new StringBuilder();
                for (i++; i < lines.Length && !lines[i].TrimStart().StartsWith("```", StringComparison.Ordinal); i++) code.Append(lines[i]).Append('\n');
                blocks.Add(new MdCode(lang, code.ToString().TrimEnd('\n')));
                continue;
            }
            if (string.IsNullOrWhiteSpace(line)) { Flush(); continue; }
            if (Pictures(line, out var centred) is { } pictures)
            {
                Flush();
                var row = new List<MdImage>(pictures);
                while (i + 1 < lines.Length && !string.IsNullOrWhiteSpace(lines[i + 1]) && Pictures(lines[i + 1], out var c) is { } more)
                {
                    row.AddRange(more);
                    centred |= c;
                    i++;
                }
                if (row.Count > 0) blocks.Add(new MdImages(row, centred));
                continue;
            }
            if (Heading.Match(line) is { Success: true } h) { Flush(); blocks.Add(new MdHeading(h.Groups[1].Length, Inline(h.Groups[2].Value))); continue; }
            if (Regex.IsMatch(line, @"^\s*([-*_])(\s*\1){2,}\s*$")) { Flush(); blocks.Add(new MdRule()); continue; }
            if (line.TrimStart().StartsWith('>'))
            {
                Flush();
                var q = new List<string>();
                for (; i < lines.Length && lines[i].TrimStart().StartsWith('>'); i++) q.Add(lines[i].TrimStart()[1..].Trim());
                i--;
                blocks.Add(new MdQuote(Inline(string.Join(" ", q))));
                continue;
            }
            if (line.Contains('|') && i + 1 < lines.Length && TableSep.IsMatch(lines[i + 1]))
            {
                Flush();
                var rows = new List<IReadOnlyList<IReadOnlyList<Span>>> { Cells(line) };
                for (i += 2; i < lines.Length && lines[i].Contains('|') && !string.IsNullOrWhiteSpace(lines[i]); i++) rows.Add(Cells(lines[i]));
                i--;
                blocks.Add(new MdTable(rows));
                continue;
            }
            var bullet = Bullet.Match(line);
            var num = Numbered.Match(line);
            if (bullet.Success || num.Success)
            {
                Flush();
                var ordered = num.Success && !bullet.Success;
                var start = ordered ? int.Parse(num.Groups[1].Value, CultureInfo.InvariantCulture) : 1;
                var items = new List<string>();
                for (; i < lines.Length; i++)
                {
                    var b = Bullet.Match(lines[i]); var n = Numbered.Match(lines[i]);
                    if (ordered ? n.Success : b.Success) items.Add((ordered ? n.Groups[2] : b.Groups[1]).Value);
                    else if (items.Count > 0 && lines[i].Length > 0 && char.IsWhiteSpace(lines[i][0]) && !string.IsNullOrWhiteSpace(lines[i]))
                        items[^1] += " " + lines[i].Trim();
                    else break;
                }
                i--;
                blocks.Add(new MdList(ordered, start, items.Select(Inline).ToList()));
                continue;
            }
            para.Add(line);
        }
        Flush();
        return blocks;
    }

    public static List<MdImage>? Pictures(string line, out bool centred)
    {
        var centre = false;
        centred = false;
        if (!line.Contains('<') && !line.Contains("![", StringComparison.Ordinal)) return null;
        var found = new List<(int At, MdImage Image)>();
        var rest = MdImg.Replace(line, m =>
        {
            found.Add((m.Index, new MdImage(m.Groups["alt"].Value, m.Groups["src"].Value, m.Groups["link"].Success ? m.Groups["link"].Value : null)));
            return new string(' ', m.Length);
        });
        string? href = null;
        rest = HtmlTag.Replace(rest, m =>
        {
            var tag = m.Value;
            if (string.Equals(Get(tag, "align"), "center", StringComparison.OrdinalIgnoreCase) || tag.StartsWith("<center", StringComparison.OrdinalIgnoreCase)) centre = true;
            if (tag.StartsWith("<a ", StringComparison.OrdinalIgnoreCase) && Get(tag, "href") is { } h) href = h;
            else if (tag.StartsWith("</a", StringComparison.OrdinalIgnoreCase)) href = null;
            else if (tag.StartsWith("<img", StringComparison.OrdinalIgnoreCase) && Get(tag, "src") is { } src)
                found.Add((m.Index, new MdImage(Get(tag, "alt") ?? "", src, href,
                    int.TryParse(Get(tag, "width")?.Replace("px", ""), out var w) && w > 0 ? w : null)));
            return new string(' ', m.Length);
        });
        if (rest.Trim().Length > 0) return null;
        centred = centre;
        return found.OrderBy(f => f.At).Select(f => f.Image).ToList();

        static string? Get(string tag, string name) =>
            Attr.Matches(tag).FirstOrDefault(a => a.Groups["name"].Value.Equals(name, StringComparison.OrdinalIgnoreCase))?.Groups["v"].Value;
    }

    static IReadOnlyList<IReadOnlyList<Span>> Cells(string row)
    {
        var t = row.Trim();
        if (t.StartsWith('|')) t = t[1..];
        if (t.EndsWith('|')) t = t[..^1];
        return t.Split('|').Select(c => (IReadOnlyList<Span>)Inline(c.Trim())).ToList();
    }

    public static List<Span> Inline(string s)
    {
        var spans = new List<Span>();
        var buf = new StringBuilder();
        bool bold = false, italic = false;
        void Emit() { if (buf.Length > 0) { spans.Add(new Span(buf.ToString(), bold, italic)); buf.Clear(); } }

        for (var i = 0; i < s.Length; i++)
        {
            var c = s[i];
            if (c == '`')
            {
                var end = s.IndexOf('`', i + 1);
                if (end > i) { Emit(); spans.Add(new Span(s[(i + 1)..end], bold, italic, Code: true)); i = end; continue; }
            }
            if ((c == '!' && i + 1 < s.Length && s[i + 1] == '[') || (c == '[' && i + 1 < s.Length && s[i + 1] == '!'))
            {
                var m = MdImg.Match(s, i);
                if (m.Success && m.Index == i)
                {
                    Emit();
                    var src = m.Groups["src"].Value;
                    var alt = m.Groups["alt"].Value;
                    spans.Add(new Span(alt.Length > 0 ? alt : Path.GetFileName(src), bold, italic, Link: m.Groups["link"].Success ? m.Groups["link"].Value : src));
                    i += m.Length - 1;
                    continue;
                }
            }
            if (c == '[' && i + 1 < s.Length && s[i + 1] == '[')
            {
                var end = s.IndexOf("]]", i + 2, StringComparison.Ordinal);
                if (end > i)
                {
                    Emit();
                    var inner = s[(i + 2)..end];
                    var bar = inner.IndexOf('|');
                    spans.Add(new Span(bar >= 0 ? inner[(bar + 1)..] : inner, bold, italic, Link: "wiki:" + (bar >= 0 ? inner[..bar] : inner)));
                    i = end + 1;
                    continue;
                }
            }
            if (c == '[')
            {
                var close = s.IndexOf("](", i + 1, StringComparison.Ordinal);
                var paren = close < 0 ? -1 : CloseParen(s, close + 2);
                if (close > i && paren > close)
                {
                    Emit();
                    spans.Add(new Span(s[(i + 1)..close], bold, italic, Link: s[(close + 2)..paren]));
                    i = paren;
                    continue;
                }
            }
            if (c == '<' && Url(s, i + 1) is { } inAngles && i + 1 + inAngles < s.Length && s[i + 1 + inAngles] == '>')
            {
                Emit();
                var url = s.Substring(i + 1, inAngles);
                spans.Add(new Span(url, bold, italic, Link: url));
                i += inAngles + 1;
                continue;
            }
            if ((c == 'h' || c == 'H') && (i == 0 || !char.IsLetterOrDigit(s[i - 1])) && Url(s, i) is { } bare)
            {
                var url = s.Substring(i, bare).TrimEnd('.', ',', ';', ':', '!', '?', '\'', '"', '*');
                while (url.EndsWith(')') && url.Count(ch => ch == ')') > url.Count(ch => ch == '(')) url = url[..^1];
                Emit();
                spans.Add(new Span(url, bold, italic, Link: url));
                i += url.Length - 1;
                continue;
            }
            if ((c == '*' || c == '_') && i + 1 < s.Length && s[i + 1] == c && (s.IndexOf(new string(c, 2), i + 2, StringComparison.Ordinal) > 0 || bold))
            {
                Emit(); bold = !bold; i++; continue;
            }
            if ((c == '*' || c == '_') && (italic || (i + 1 < s.Length && !char.IsWhiteSpace(s[i + 1]) && s.IndexOf(c, i + 1) > 0))
                && !(c == '_' && i > 0 && char.IsLetterOrDigit(s[i - 1]) && i + 1 < s.Length && char.IsLetterOrDigit(s[i + 1])))
            {
                Emit(); italic = !italic; continue;
            }
            buf.Append(c);
        }
        Emit();
        return spans;
    }

    static int? Url(string s, int at)
    {
        var rest = s.AsSpan(at);
        var scheme = rest.StartsWith("https://", StringComparison.OrdinalIgnoreCase) ? 8 : rest.StartsWith("http://", StringComparison.OrdinalIgnoreCase) ? 7 : 0;
        if (scheme == 0) return null;
        var n = scheme;
        while (n < rest.Length && !char.IsWhiteSpace(rest[n]) && rest[n] is not ('<' or '>' or '`')) n++;
        return n > scheme ? n : null;
    }

    static int CloseParen(string s, int from)
    {
        if (from < s.Length && s[from] == '<')
        {
            var gt = s.IndexOf('>', from);
            if (gt > 0) return s.IndexOf(')', gt);
        }
        var depth = 0;
        for (var i = from; i < s.Length; i++)
        {
            if (s[i] == '(') depth++;
            else if (s[i] == ')' && depth-- == 0) return i;
        }
        return s.IndexOf(')', from);
    }
}
