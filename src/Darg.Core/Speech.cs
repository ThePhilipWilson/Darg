using System.Text.RegularExpressions;

namespace Darg.Core.Platform;

public sealed class SpeechSegmenter
{
    public const int Rate = 16000;
    const int Frame = Rate / 50;
    const int PreRollFrames = 15;
    readonly int endFrames;
    readonly int maxFrames;
    const int MinVoicedFrames = 10;

    readonly List<float> carry = new();
    readonly Queue<float[]> preRoll = new();
    readonly List<float[]> phrase = new();
    double floor = 0.004;
    int voiced, silent;

    public SpeechSegmenter(int pauseMs = 700, int maxSeconds = 25)
    {
        endFrames = Math.Max(1, pauseMs / 20);
        maxFrames = maxSeconds * 50;
    }

    public double Level { get; private set; }
    public bool Hearing => phrase.Count > 0;
    double Threshold => Math.Max(0.012, floor * 4);

    public List<float[]> Feed(ReadOnlySpan<float> samples)
    {
        var done = new List<float[]>();
        foreach (var s in samples) carry.Add(s);
        var at = 0;
        while (carry.Count - at >= Frame)
        {
            var f = carry.GetRange(at, Frame).ToArray();
            at += Frame;
            OnFrame(f, done);
        }
        carry.RemoveRange(0, at);
        return done;
    }

    public float[]? Flush()
    {
        var p = Hearing && voiced >= MinVoicedFrames ? Take() : null;
        Reset();
        return p;
    }

    void Reset() { carry.Clear(); preRoll.Clear(); phrase.Clear(); voiced = silent = 0; }

    void OnFrame(float[] f, List<float[]> done)
    {
        double sum = 0;
        foreach (var x in f) sum += x * x;
        var rms = Math.Sqrt(sum / f.Length);
        Level = rms;
        var loud = rms > Threshold;
        if (!Hearing)
        {
            if (!loud)
            {
                floor = Math.Min(0.02, floor * 0.95 + rms * 0.05);
                preRoll.Enqueue(f);
                while (preRoll.Count > PreRollFrames) preRoll.Dequeue();
                return;
            }
            phrase.AddRange(preRoll);
            preRoll.Clear();
            voiced = 0; silent = 0;
        }
        phrase.Add(f);
        if (loud) { voiced++; silent = 0; } else silent++;
        if (silent >= endFrames || phrase.Count >= maxFrames)
        {
            var p = voiced >= MinVoicedFrames ? Take() : null;
            phrase.Clear(); voiced = silent = 0;
            if (p != null) done.Add(p);
        }
    }

    float[] Take()
    {
        var keep = Math.Max(1, phrase.Count - Math.Max(0, silent - 8));
        var all = new float[keep * Frame];
        for (var i = 0; i < keep; i++) phrase[i].CopyTo(all, i * Frame);
        return all;
    }
}

public static partial class SpeechText
{
    static readonly string[] Phantoms =
    {
        "thank you", "thanks for watching", "thank you for watching", "you", "bye", "subtitles by the amara.org community",
    };

    public static string Clean(string? raw)
    {
        if (string.IsNullOrWhiteSpace(raw)) return "";
        var t = Tags().Replace(raw, " ");
        t = Regex.Replace(t, @"\s+", " ").Trim();
        if (t.Length == 0) return "";
        var bare = Regex.Replace(t.ToLowerInvariant(), @"[^\p{L}\p{N} ']", "").Trim();
        if (Phantoms.Contains(bare)) return "";
        if (Looped(bare)) return "";
        return t;
    }

    static bool Looped(string bare)
    {
        var w = bare.Split(' ', StringSplitOptions.RemoveEmptyEntries);
        if (w.Length < 6) return false;
        return w.Distinct().Count() <= Math.Max(1, w.Length / 6);
    }

    [GeneratedRegex(@"\[[^\]]*\]|\([^)]*\)|\*[^*]*\*|♪[^♪]*♪?")]
    private static partial Regex Tags();
}
