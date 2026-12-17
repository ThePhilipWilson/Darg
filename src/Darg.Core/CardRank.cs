using System.Numerics;
using System.Text;

namespace Darg.Core.Boards;

public static class CardRank
{
    const string Digits = "0123456789ABCDEFGHIJKLMNOPQRSTUVWXYZabcdefghijklmnopqrstuvwxyz";
    const int Base = 62;

    public static bool IsValid(string? key) =>
        !string.IsNullOrEmpty(key) && key[^1] != '0' && key.All(c => Digits.Contains(c));

    public static string? Parse(string? key) => IsValid(key) ? key : null;

    public static string Between(string? a, string? b)
    {
        a = Parse(a);
        b = Parse(b);
        if (a != null && b != null && string.CompareOrdinal(a, b) >= 0)
            throw new ArgumentException($"'{a}' doesn't sort before '{b}'.");
        int la = a?.Length ?? 0, lb = b?.Length ?? 0;
        for (var len = Math.Max(la, lb); ; len++)
        {
            var lo = a == null ? BigInteger.Zero : Scale(a, len);
            var hi = b == null ? BigInteger.Pow(Base, len) : Scale(b, len);
            var room = hi - lo;
            if (room < 2) continue;
            var pick = la == lb ? lo + room / 2 : la > lb ? lo + 1 : hi - 1;
            return Text(pick, len);
        }
    }

    public static string Before(string? a) => Between(null, a);

    public static string After(string? a) => Between(a, null);

    public static IReadOnlyList<string> Spread(int n)
    {
        if (n < 0) throw new ArgumentOutOfRangeException(nameof(n));
        var len = 1;
        while (BigInteger.Pow(Base, len) < 4 * (BigInteger)(n + 1)) len++;
        var total = BigInteger.Pow(Base, len);
        var keys = new List<string>(n);
        for (var i = 1; i <= n; i++) keys.Add(Text(total * i / (n + 1), len));
        return keys;
    }

    static BigInteger Scale(string key, int len)
    {
        BigInteger v = 0;
        for (var i = 0; i < len; i++) v = v * Base + (i < key.Length ? Digits.IndexOf(key[i]) : 0);
        return v;
    }

    static string Text(BigInteger v, int len)
    {
        var chars = new char[len];
        for (var i = len - 1; i >= 0; i--)
        {
            chars[i] = Digits[(int)(v % Base)];
            v /= Base;
        }
        return new string(chars).TrimEnd('0');
    }
}
