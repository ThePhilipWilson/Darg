using System.Collections.Concurrent;
using System.Security.Cryptography;
using System.Text;

namespace Darg.Core.Agents;

public static partial class ModelProfiles
{
    /// <summary>Haiku's profile replies kept for the app's run (WOR-0321). WOR-0314 found 180 of 223 agent starts ran a
    /// Haiku <c>claude -p</c> (about 8 s and 4,300 tokens) to pick a model, and a card's rework and QA rounds asked again
    /// about the same words. The key is a hash of the profiles.md text (<see cref="ProfileSet.Stamp"/>) and of the whole
    /// question (<see cref="AskPrompt"/>: the card's text, the agent's purpose, role, type, labels and the project's
    /// Favour Sonnet), so a repeat start on an unchanged card reuses the reply, and an edit to the card or profiles.md
    /// asks again. Only a reply that named a profile is kept; it is read again against the set (<see cref="ReadReply"/>).
    /// Held in memory only: a file would be one more small write per start, and a restart asks once more.</summary>
    public static class PickCache
    {
        /// <summary>Past this many entries the oldest half goes.</summary>
        public const int Limit = 512;

        static readonly ConcurrentDictionary<string, (string Reply, long At)> Kept = new();
        static long _clock;

        public static string Hash(string text) =>
            Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(text)));

        static string Key(ProfileSet set, string prompt) => Hash(set.Stamp + "\0" + prompt);

        public static bool Has(ProfileSet set, string prompt) => Kept.ContainsKey(Key(set, prompt));

        public static string? Get(ProfileSet set, string prompt) =>
            Kept.TryGetValue(Key(set, prompt), out var kept) ? kept.Reply : null;

        public static void Put(ProfileSet set, string prompt, string reply)
        {
            Kept[Key(set, prompt)] = (reply, Interlocked.Increment(ref _clock));
            if (Kept.Count <= Limit) return;
            foreach (var old in Kept.OrderBy(k => k.Value.At).Take(Kept.Count - Limit / 2).Select(k => k.Key).ToList())
                Kept.TryRemove(old, out _);
        }

        public static int Count => Kept.Count;

        /// <summary>Forgets every kept reply (tests).</summary>
        public static void Clear() => Kept.Clear();
    }
}
