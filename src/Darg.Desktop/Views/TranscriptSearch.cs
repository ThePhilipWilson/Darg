using Darg.Desktop.ViewModels;

namespace Darg.Desktop.Views;

public sealed class TranscriptSearch
{
    public readonly record struct Match(int Index, object Item, int InItem);

    readonly List<Match> _matches = [];
    readonly HashSet<object> _hits = new(ReferenceEqualityComparer.Instance);

    public string Query { get; private set; } = "";
    public IReadOnlyList<Match> Matches => _matches;
    public IReadOnlySet<object> Hits => _hits;
    public int Current { get; private set; } = -1;
    public Match? CurrentMatch => Current >= 0 ? _matches[Current] : null;
    public int Count => _matches.Count;

    public string Text => Query.Length == 0 ? "" : Count == 0 ? "No matches" : $"{Current + 1} of {Count}";

    public void Find(IReadOnlyList<object?> items, string query)
    {
        query ??= "";
        var same = string.Equals(query, Query, StringComparison.OrdinalIgnoreCase) && query.Length > 0;
        var was = same ? CurrentMatch : null;
        Query = query;
        _matches.Clear();
        _hits.Clear();
        Current = -1;
        if (query.Trim().Length == 0) return;
        for (var i = 0; i < items.Count; i++)
        {
            if (items[i] is not { } item) continue;
            var text = TextOf(item);
            var n = 0;
            for (var at = text.IndexOf(query, StringComparison.OrdinalIgnoreCase); at >= 0;
                 at = text.IndexOf(query, at + query.Length, StringComparison.OrdinalIgnoreCase))
                _matches.Add(new Match(i, item, n++));
            if (n > 0) _hits.Add(item);
        }
        if (_matches.Count == 0) return;
        if (was is { } w)
        {
            var k = _matches.FindIndex(m => ReferenceEquals(m.Item, w.Item) && m.InItem == w.InItem);
            if (k < 0) k = _matches.FindIndex(m => m.Index >= w.Index);
            Current = k >= 0 ? k : _matches.Count - 1;
        }
        else Current = _matches.Count - 1;
    }

    public void Next() { if (Count > 0) Current = (Current + 1) % Count; }

    public void Previous() { if (Count > 0) Current = (Current - 1 + Count) % Count; }

    public void Clear()
    {
        Query = "";
        _matches.Clear();
        _hits.Clear();
        Current = -1;
    }

    public static string TextOf(object item) => item switch
    {
        UserItem u => u.Text,
        TextItem t => t.Text,
        NoteItem n => n.Text,
        ToolItem t => Join(t.Name, t.Summary, t.Removed, t.Added, t.Preview, t.Result, t.CopyNote),
        PermissionItem p => Join("Allow " + p.Tool + "?", p.Summary, p.Decision),
        QuestionItem q => Join(q.Questions.SelectMany(g =>
            new[] { g.Header, g.Question, g.Chosen is { } c ? "You picked: " + c : null }
                .Concat(g.Options.SelectMany(o => new[] { o.Label, o.Description }))).ToArray()),
        CardDecisionItem d => Join(new[] { d.Header, d.Question, d.Context, d.Outcome, d.Note }
            .Concat(d.Options.SelectMany(o => new[] { o.Label, o.Description })).ToArray()),
        _ => "",
    };

    static string Join(params string?[] parts) => string.Join("\n", parts.Where(p => !string.IsNullOrEmpty(p)));
}
