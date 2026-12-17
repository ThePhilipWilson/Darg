using System.Diagnostics;
using System.Text;
using System.Text.RegularExpressions;

namespace Darg.Core.Agents;

public static class ChatTitle
{
    static readonly Regex Context = new(@"^\[Philip is looking at:[^\]]*\]\s*", RegexOptions.Singleline);
    static readonly Regex Filler = new(@"^(?:(?:please|pls|can you|could you|would you|will you|i want you to|i'd like you to|hey|hi|ok|okay|so|bench)[,!.]?(?:\s+|$))+", RegexOptions.IgnoreCase);

    public static string Guess(string message)
    {
        var t = Context.Replace(message.Replace("\r\n", "\n"), "").Trim();
        t = t.Split('\n', StringSplitOptions.RemoveEmptyEntries).FirstOrDefault()?.Trim() ?? "";
        t = Filler.Replace(t, "").Trim().TrimEnd('?', '.', '!', ',');
        if (t.Length == 0) return "Chat";
        if (t.Length > 48)
        {
            var cut = t.LastIndexOf(' ', 48);
            t = (cut > 20 ? t[..cut] : t[..48]).TrimEnd(',', ';', ':', '-') + "…";
        }
        return char.ToUpperInvariant(t[0]) + t[1..];
    }

    public static async Task<string> Make(string message, TimeSpan? timeout = null, IAgentLauncher? launcher = null)
    {
        var guess = Guess(message);
        var text = WithoutContext(message);
        if (text.Length > 2000) text = text[..2000];
        var prompt = "Write a title of 3 to 6 words for this request to an assistant, saying what it's about, like a task name. " +
                     "Plain words only: no quotes, no full stop, no emoji. Reply with the title and nothing else.\n\nRequest:\n" + text;
        var output = await Haiku.Ask(prompt, timeout ?? TimeSpan.FromSeconds(45), launcher);
        return output is null ? guess : Clean(output) ?? guess;
    }

    public static string WithoutContext(string message) => Context.Replace(message, "").Trim();

    public static string? Clean(string reply)
    {
        var t = reply.Replace("\r\n", "\n").Split('\n', StringSplitOptions.RemoveEmptyEntries).FirstOrDefault()?.Trim() ?? "";
        t = Regex.Replace(t, @"^(title:\s*)", "", RegexOptions.IgnoreCase).Trim().Trim('"', '\'', '*', '`', '#', ' ', '.');
        if (t.Length < 3 || t.Length > 60 || t.Split(' ').Length > 9) return null;
        return char.ToUpperInvariant(t[0]) + t[1..];
    }
}
