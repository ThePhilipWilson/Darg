using System.Text.RegularExpressions;

namespace Darg.Core.Boards;

public static class TicketTitle
{
    static readonly SemaphoreSlim Slots = new(3);

    public static string Prompt(string note)
    {
        note = note.Trim();
        if (note.Length > 2000) note = note[..2000];
        return "Write a short title for a ticket made from this post-it note: at most 60 characters, in the note's own " +
               "words and voice (lower case is fine), saying what is wanted. Use only what the note says. Plain words: no " +
               "quotes, no full stop, no emoji. Reply with the title and nothing else.\n\nNote:\n" + note;
    }

    static readonly Regex Word = new(@"[\p{L}\p{N}']+");

    public static string? Clean(string reply, string note)
    {
        var lines = reply.Replace("\r\n", "\n").Split('\n')
            .Select(l => l.Trim()).Where(l => l.Length > 0 && !l.StartsWith("```", StringComparison.Ordinal)).ToList();
        if (lines.Count != 1) return null;
        var t = Regex.Replace(lines[0], @"^(?:#+\s*)?(?:\*\*)?(?:ticket\s+)?title\s*:\s*", "", RegexOptions.IgnoreCase);
        t = Regex.Replace(t.Trim().Trim('"', '\'', '*', '`', '“', '”', '‘', '’', ' '), @"\s+", " ").TrimEnd('.', ' ');
        if (t.Length < 3 || t.Length > NoteStore.TitleMax || t.Split(' ').Length > 12) return null;
        if (Regex.IsMatch(t, @"^(?:here(?:'s| is)|sure|okay|ok)\b", RegexOptions.IgnoreCase)) return null;
        static string Stem(string w) => w.ToLowerInvariant()[..Math.Min(4, w.Length)];
        var noteStems = Word.Matches(note).Select(m => Stem(m.Value)).ToHashSet();
        var long_ = Word.Matches(t).Select(m => m.Value).Where(w => w.Length >= 4).ToList();
        if (long_.Count > 0 && long_.Count(w => noteStems.Contains(Stem(w))) * 2 <= long_.Count) return null;
        return t;
    }

    public static async Task<string?> Suggest(string note, TimeSpan? timeout = null, IAgentLauncher? launcher = null)
    {
        await Slots.WaitAsync();
        try
        {
            var reply = await Haiku.Ask(Prompt(note), timeout ?? TimeSpan.FromSeconds(60), launcher);
            return reply is null ? null : Clean(reply, note);
        }
        finally { Slots.Release(); }
    }

    public static async Task<Card?> Retitle(IFileStore files, string boardFolder, string cardId, string madeAs, string note, Func<string, Task<string?>>? suggest = null, IAgentLauncher? launcher = null)
    {
        try
        {
            var title = await (suggest ?? (n => Suggest(n, launcher: launcher)))(note);
            if (title is null || title == madeAs) return null;
            var card = BoardStore.ReadCards(files, boardFolder).FirstOrDefault(c => c.Id == cardId);
            if (card is null || card.Title != madeAs) return null;
            var description = madeAs.EndsWith('…') ? null : madeAs + "\n\n" + card.Description.Trim();
            return BoardStore.Update(files, boardFolder, cardId, title: title, description: description);
        }
        catch (Exception) { return null; }
    }
}
