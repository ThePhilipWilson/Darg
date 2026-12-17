using System.Collections.Concurrent;
using System.Security.Cryptography;
using System.Text;

namespace Darg.Core.Agents;

public static partial class ModelProfiles
{
    public static class PickCache
    {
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

        public static void Clear() => Kept.Clear();
    }
}
