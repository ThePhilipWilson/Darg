using Darg.Core;

namespace Darg.Core.Tests;

/// <summary>MER-0002: fractional rank keys.</summary>
public class CardRankTests
{
    static int Cmp(string a, string b) => string.CompareOrdinal(a, b);

    [Fact]
    public void Between_sorts_strictly_between_for_random_pairs()
    {
        var rnd = new Random(7);
        var keys = new List<string>(CardRank.Spread(50));
        for (var i = 0; i < 5000; i++)
        {
            var x = rnd.Next(-1, keys.Count);
            var y = rnd.Next(x + 1, keys.Count + 1);
            var a = x < 0 ? null : keys[x];
            var b = y >= keys.Count ? null : keys[y];
            if (a != null && b != null && Cmp(a, b) >= 0) continue;
            var k = CardRank.Between(a, b);
            Assert.True(CardRank.IsValid(k), k);
            if (a != null) Assert.True(Cmp(a, k) < 0, $"{a} < {k}");
            if (b != null) Assert.True(Cmp(k, b) < 0, $"{k} < {b}");
            keys.Add(k);
            keys.Sort(string.CompareOrdinal);
        }
    }

    [Fact]
    public void A_thousand_inserts_at_the_front_or_end_stay_short()
    {
        var first = CardRank.Between(null, null);
        var k = first;
        for (var i = 0; i < 1000; i++) { var n = CardRank.Before(k); Assert.True(Cmp(n, k) < 0); k = n; Assert.True(k.Length < 20, k); }
        k = first;
        for (var i = 0; i < 1000; i++) { var n = CardRank.After(k); Assert.True(Cmp(n, k) > 0); k = n; Assert.True(k.Length < 20, k); }
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public void A_thousand_inserts_between_the_same_two_cards_stay_short(bool nextToLeft)
    {
        string a = "a", b = "b";
        for (var i = 0; i < 1000; i++)
        {
            var n = CardRank.Between(a, b);
            Assert.True(Cmp(a, n) < 0 && Cmp(n, b) < 0, $"{a} {n} {b}");
            Assert.True(n.Length < 20, n);
            if (nextToLeft) b = n; else a = n; // each new card goes right after a, or right before b
        }
    }

    [Fact]
    public void Spread_is_deterministic_sorted_and_valid()
    {
        foreach (var n in new[] { 0, 1, 2, 10, 61, 62, 63, 500, 5000 })
        {
            var s = CardRank.Spread(n);
            Assert.Equal(n, s.Count);
            Assert.Equal(s, CardRank.Spread(n));
            Assert.All(s, k => Assert.True(CardRank.IsValid(k), k));
            for (var i = 1; i < s.Count; i++) Assert.True(Cmp(s[i - 1], s[i]) < 0);
        }
        Assert.All(CardRank.Spread(40), k => Assert.True(k.Length <= 2));
    }

    [Theory]
    [InlineData(null)]
    [InlineData("")]
    [InlineData("a0")]
    [InlineData("a-b")]
    [InlineData("a b")]
    [InlineData("é")]
    public void An_invalid_key_is_no_rank(string? key)
    {
        Assert.False(CardRank.IsValid(key));
        Assert.Null(CardRank.Parse(key));
        Assert.Equal(CardRank.Between(null, "V"), CardRank.Between(key, "V"));
        Assert.Equal(CardRank.After(null), CardRank.After(key));
    }

    [Fact]
    public void A_valid_key_parses_and_the_wrong_order_is_refused()
    {
        Assert.Equal("a0V", CardRank.Parse("a0V"));
        Assert.Throws<ArgumentException>(() => CardRank.Between("b", "a"));
        Assert.Throws<ArgumentException>(() => CardRank.Between("a", "a"));
    }
}
